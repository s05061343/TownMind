using AgePilot.Core;
using AgePilot.Core.Automation;
using AgePilot.Core.Configuration;
using AgePilot.Core.History;
using AgePilot.Core.Planning;
using AgePilot.Infrastructure.Diagnostics;
using AgePilot.Vision.Capture;
using AgePilot.Vision.Geometry;
using AgePilot.Vision.Images;
using AgePilot.Vision.Profiles;
using AgePilot.Vision.World;

namespace AgePilot.App;

/// <summary>
/// 消費 LLM 選定的具名動作，交由 <see cref="GameActionRegistry"/> 的程序執行，
/// 並以 <see cref="ActionOutcomeVerifier"/> 依 OCR 判定結果（ADR 0015）。
///
/// ADR 0021 的兩層決策權：LLM（層級 1）離線時，Runtime Maintenance（層級 2）
/// 仍以確定性規則維持經濟；但兩者都必須先取得 <see cref="CoPilotArbitrator"/> 的
/// <see cref="CoPilotState.Active"/> 授權才能送出任何輸入。
///
/// 舊版讓 VLM 自行回報前一動作是否成功，2026-08-13 三場實機 session 共 18 次決策中
/// 沒有任何一次回傳 Confirmed，導致每個動作都累積失敗、三次後自動停用。確認權因此移交本層。
/// </summary>
internal sealed class AutomationController
{
    private const int SelectionSettleMs = 180;
    private const int FootprintSettleMs = 90;
    private const int MaxFootprintCandidates = 6;
    private const int MaintenanceActionGapMs = 500;
    private const int MaxActionsPerMinute = 30;
    private static readonly GameKeyChord EscapeChord = new([], "Escape");

    private readonly AppSettings _settings;
    private readonly MouseCapabilitySession _mouseCapability;
    private readonly CoPilotArbitrator _arbitrator;
    private readonly IResourceTargetProvider _resourceTargets;
    private readonly Func<CancellationToken, ValueTask<CapturedFrame?>>? _captureFrameAsync;
    private readonly Func<int, int, CancellationToken, ValueTask>? _previewClickAsync;
    private readonly LocalJsonLineLogger? _logger;
    private readonly WindowsInputSender _input = new();
    private readonly RuntimeMaintenancePlanner _maintenancePlanner = new();
    private readonly HudProfile _profile;
    private readonly GameHotKeyBindings _bindings;
    private readonly string? _bindingsError;
    private readonly HashSet<string> _sentPlans = [];
    private readonly Queue<DateTimeOffset> _recentActions = [];
    private readonly Dictionary<GameActionKind, DateTimeOffset> _lastDispatchedAt = [];
    private readonly List<TrackedTask> _pendingTasks = [];
    private readonly Queue<PlanningEvent> _planningEvents = [];
    private AwaitingAcceptance? _awaitingAcceptance;
    private Action<PlanningEvent>? _externalReport;
    private int _consecutiveFailures;
    private DateTimeOffset _lastActionAt = DateTimeOffset.MinValue;
    private string? _lastFailedPlanId;
    private string? _lastLoggedPlanId;
    private int _housePlacementIndex;
    private Task<ExecutionResult>? _executionTask;
    private ExecutionAttempt? _executionAttempt;
    private CoPilotState? _executionAbortState;
    private int _pendingAbortState = -1;
    private CancellationTokenSource _executionCancellation = new();
    private int? _lastReliablePopulation;

    public AutomationController(
        AppSettings settings,
        MouseCapabilitySession mouseCapability,
        CoPilotArbitrator arbitrator,
        IResourceTargetProvider resourceTargets,
        Func<CancellationToken, ValueTask<CapturedFrame?>>? captureFrameAsync = null,
        Func<int, int, CancellationToken, ValueTask>? previewClickAsync = null,
        LocalJsonLineLogger? logger = null)
    {
        _settings = settings;
        _mouseCapability = mouseCapability;
        _arbitrator = arbitrator ?? throw new ArgumentNullException(nameof(arbitrator));
        _resourceTargets = resourceTargets ?? throw new ArgumentNullException(nameof(resourceTargets));
        _captureFrameAsync = captureFrameAsync;
        _previewClickAsync = previewClickAsync;
        _logger = logger;
        _profile = HudProfileLoader.Load(settings.HudProfilePath);
        logger?.Write("automation.profile_loaded", new
        {
            profile = _profile.Id,
            name = _profile.Name,
            calibration = $"{_profile.CalibrationWidth}x{_profile.CalibrationHeight}",
            hudScale = _profile.HudScalePercent,
        });
        try
        {
            _bindings = GameHotKeyBindingsLoader.Load(settings.GameHotKeyProfilePath);
            _bindingsError = null;
        }
        catch (Exception exception)
        {
            // 綁定載入失敗不可讓整個 App 起不來；改為讓所有需要按鍵的動作 fail closed。
            _bindings = GameHotKeyBindings.Empty();
            _bindingsError = exception.Message;
            logger?.Write("automation.bindings_unavailable", new { path = settings.GameHotKeyProfilePath, error = exception.Message });
        }

        // 合成游標移動後同步死區基準點，否則下一個小幅度人類移動會被誤判為自家輸入。
        _input.OnSyntheticCursorMoved = _arbitrator.SyncCursorBaseline;
        if (previewClickAsync is not null) _input.BeforeMouseClickAsync = previewClickAsync;
        _arbitrator.AbortRequested += OnArbitratorAbortRequested;
    }

    public bool IsEnabled { get; private set; }
    public bool HasPendingAction => _awaitingAcceptance is not null || _pendingTasks.Count > 0;
    public string LastStatus { get; private set; } = "預演模式，不送出輸入";

    /// <summary>小地圖區域，供 Overlay 的資源錨點熱鍵換算螢幕座標。</summary>
    public NormalizedRect? MinimapRegion => _profile.MinimapRegion;

    public bool Enable(bool requireDashboardPermission = true)
    {
        if (_executionTask?.IsCompleted == false)
            return RefuseEnable("前一個輸入程序仍在停止中", "execution_stopping");
        _executionTask = null;
        _executionAttempt = null;
        _executionAbortState = null;
        _pendingAbortState = -1;
        if (requireDashboardPermission && !_settings.EnableAutomationInput)
            return RefuseEnable("Dashboard 尚未授權全域啟用", "dashboard_permission");
        if (!_mouseCapability.IsValidFor(_input.CurrentGameWindowHandle))
        {
            LastStatus = "正在驗證滑鼠控制能力";
            var probe = _mouseCapability.Run(_input);
            if (!probe.Success) return RefuseEnable(probe.Status, "mouse_probe");
        }
        if (_profile.MinimapRegion is null || _profile.CommandGridRegion is null)
            return RefuseEnable("HUD profile 缺少小地圖或命令面板格位校準", "hud_profile");
        if (!KeyboardReady(out var keyboardReason))
            return RefuseEnable(keyboardReason, "game_keyboard");
        _executionCancellation.Dispose();
        _executionCancellation = new CancellationTokenSource();
        IsEnabled = true; _consecutiveFailures = 0; _awaitingAcceptance = null; _pendingTasks.Clear();
        _lastReliablePopulation = null;
        _lastDispatchedAt.Clear();
        _arbitrator.Arm("使用者啟用經濟助手");
        LastStatus = "已啟用，等待 LLM 或經濟維護決策";
        _logger?.Write("automation.enabled", new { source = "Qwen3-VL", bindings = _bindings.Id });
        return true;
    }

    /// <summary>
    /// 啟用被拒絕時必須留下日誌。只更新 LastStatus 的話，使用者看到的是「按了沒反應」，
    /// 而日誌裡一片空白——沒有任何線索可以判斷是哪一道閘門擋下的。
    /// </summary>
    private bool RefuseEnable(string reason, string gate)
    {
        LastStatus = reason;
        _logger?.Write("automation.enable_refused", new
        {
            gate,
            reason,
            _settings.EnableAutomationInput,
            bindings = _bindings.Id,
            bindingsVerified = _bindings.Verified,
            bindingsError = _bindingsError,
        });
        return false;
    }

    public void Disable(string reason = "自動操作已停止")
    {
        _executionCancellation.Cancel();
        var now = DateTimeOffset.UtcNow;
        if (_awaitingAcceptance?.Task is { } issued)
            EnqueueEvent(new("visual_action_failed", $"自動操作停止：{issued.Description}", now,
                PlanUpdateScope.Minor, _awaitingAcceptance.NodeId, PreviousActionResult.Failed,
                issued with { State = PendingTaskState.Failed }));
        foreach (var tracked in _pendingTasks)
            EnqueueEvent(new("visual_action_failed", $"停止追蹤：{tracked.Snapshot.Description}", now,
                PlanUpdateScope.Minor, tracked.NodeId, PreviousActionResult.Failed,
                tracked.Snapshot with { State = PendingTaskState.Failed }));
        IsEnabled = false; _awaitingAcceptance = null; _pendingTasks.Clear(); LastStatus = reason;
        _logger?.Write("automation.disabled", new { reason });
        _arbitrator.HardStop(reason);
    }

    public void Toggle(bool requireDashboardPermission = true)
    { if (IsEnabled) Disable(); else Enable(requireDashboardPermission); }

    /// <summary>
    /// 遊戲按鍵的授權檢查。依 ADR 0015，使用者必須明確開啟設定，且快捷鍵設定檔必須已由使用者確認過
    /// （verified=true）。未確認的預設綁定不得用來送出輸入。
    /// </summary>
    private bool KeyboardReady(out string reason)
    {
        if (_bindingsError is not null)
        { reason = $"遊戲快捷鍵設定無法載入：{_bindingsError}"; return false; }
        if (!_bindings.Verified)
        { reason = $"快捷鍵設定 {_bindings.Id} 尚未經使用者確認（verified=false）"; return false; }
        reason = "";
        return true;
    }

    /// <summary>既有呼叫端（Overlay）的入口；事件留在 <see cref="ConsumePlanningEvent"/> 佇列。</summary>
    public void Handle(LiveCoachUpdate update, DateTimeOffset now) =>
        TryRunFromUpdateCore(update, history: null, reportEvent: null, now);

    /// <summary>
    /// ADR 0021 的主執行序：先對帳、再刷新仲裁器，僅 Active 才依決策權層級派工。
    /// </summary>
    public void TryRunFromUpdate(LiveCoachUpdate update, GameHistory? history, Action<PlanningEvent> reportEvent) =>
        TryRunFromUpdateCore(update, history, reportEvent, DateTimeOffset.UtcNow);

    private void TryRunFromUpdateCore(LiveCoachUpdate update, GameHistory? history,
        Action<PlanningEvent>? reportEvent, DateTimeOffset now)
    {
        _externalReport = reportEvent;
        try
        {
            var wasEnabled = IsEnabled;
            ApplyPendingAbort(now);
            // HardStopped 已在 ApplyPendingAbort 留下停止原因，不可被下面的預演狀態覆寫。
            if (wasEnabled && !IsEnabled) return;

            var plan = update.Plan;
            var decision = plan?.VisualDecision;
            if (!IsEnabled)
            {
                LastStatus = decision is null ? "預演：等待 LLM 決策" : $"預演：{Describe(decision.Action)}";
                return;
            }
            if (!update.IsConnected || update.Lifecycle == GameLifecycleState.GameEnded)
            { Disable("遊戲已離線或結束，已自動停止"); return; }

            var gameReady = update.Lifecycle == GameLifecycleState.GameActive && update.State is not null;
            var populationIncrease = ObservePopulationIncrease(update.State);

            // Step 2：非 HardStopped 一律持續對帳——Yielded 期間 pending 仍會完成或逾期。
            if (_arbitrator.State != CoPilotState.HardStopped)
            {
                ReconcilePendingTasks(update, history, now, populationIncrease);
                if (_awaitingAcceptance is not null && _executionTask is null)
                    HandleAcceptance(update, history, now);
            }

            // Step 3：只有 Active 才允許新派工；Yielded／ArmedIdle 只更新狀態。
            var arbitration = _arbitrator.Refresh(gameReady, NotReadyReason(update));
            if (arbitration.State != CoPilotState.Active)
            {
                LastStatus = DescribeArbitration(arbitration);
                return;
            }

            if (_executionTask is not null) { HandleExecutionCompletion(update, now); return; }
            if (_awaitingAcceptance is not null)
            { LastStatus = $"等待命令接受：{_awaitingAcceptance.Description}"; return; }
            if (!gameReady || update.State is null)
            { LastStatus = "已啟用；等待穩定的 Active 遊戲畫面"; return; }

            TryDispatch(update, plan, decision, now);
        }
        finally
        {
            _externalReport = null;
        }
    }

    /// <summary>
    /// 依 ADR 0021 的決策權層級挑選下一個動作：
    /// 有效的 LLM <see cref="VisualDecision"/> 優先；否則由 <see cref="RuntimeMaintenancePlanner"/> 接手。
    /// </summary>
    private void TryDispatch(LiveCoachUpdate update, GamePlan? plan, VisualPlayerDecision? decision, DateTimeOffset now)
    {
        if (update.State is null) return;
        PruneRecentActions(now);

        var hasLlmWait = _settings.EnableLocalPlanning && plan is not null && decision is not null &&
                         decision.Action.Kind is GameActionKind.Observe or GameActionKind.Wait;

        // 層級 1：有效的 LLM 具名動作。
        if (_settings.EnableLocalPlanning && plan is not null && decision is not null && !hasLlmWait)
        {
            if (_lastLoggedPlanId != plan.PlanId)
            {
                _lastLoggedPlanId = plan.PlanId;
                _logger?.Write("automation.decision", new { plan.PlanId, decision.Confidence,
                    kind = decision.Action.Kind.ToString(), decision.Action.Quantity, decision.ExpectedResult });
            }

            if (plan.ExpiresAt <= now || decision.Confidence < 0.8)
            { FailOnce(plan.PlanId, "LLM 決策過期或信心不足", now, plan.MinorDecision?.NodeId); return; }
            if (_sentPlans.Contains(plan.PlanId) || now - _lastActionAt < TimeSpan.FromMilliseconds(MaintenanceActionGapMs))
                return;
            if (_recentActions.Count >= MaxActionsPerMinute)
            { FailOnce(plan.PlanId, "每分鐘原子操作上限已達", now, plan.MinorDecision?.NodeId); return; }

            Dispatch(update.State, decision.Action.Kind, plan.PlanId, plan.PlanId, decision.ExpectedResult,
                plan.MinorDecision?.NodeId, now);
            return;
        }

        // 層級 2：獨立經濟維護，即使 LLM 離線或本機規劃停用仍運作。
        if (_settings.EnableRuntimeMaintenance)
        {
            if (now - _lastActionAt < TimeSpan.FromMilliseconds(MaintenanceActionGapMs)) return;
            if (_recentActions.Count >= MaxActionsPerMinute)
            { LastStatus = "已啟用；每分鐘原子操作上限已達，暫停派工"; return; }

            var maintenance = _maintenancePlanner.SelectNext(update.State, PendingSnapshots(), _settings,
                _resourceTargets, now, _lastDispatchedAt);
            if (maintenance is not null)
            {
                _logger?.Write("automation.maintenance", new { kind = maintenance.Kind.ToString(),
                    maintenance.Reason, maintenance.DeduplicationKey });
                Dispatch(update.State, maintenance.Kind, planId: null, maintenance.DeduplicationKey,
                    maintenance.Reason, nodeId: null, now);
                return;
            }
        }

        if (hasLlmWait)
        {
            HandleLlmWait(plan!, decision!, now);
            return;
        }

        LastStatus = _settings.EnableRuntimeMaintenance
            ? "已啟用；經濟狀態穩定，監控中"
            : "已啟用；等待 LLM 決策";
    }

    private void HandleLlmWait(GamePlan plan, VisualPlayerDecision decision, DateTimeOffset now)
    {
        if (_sentPlans.Contains(plan.PlanId)) return;
        _sentPlans.Add(plan.PlanId);
        LastStatus = decision.Action.Kind == GameActionKind.Wait
            ? $"LLM 決定等待：{decision.Reason}" : $"LLM 決定重新觀察：{decision.Reason}";
        _logger?.Write("automation.waiting", new { plan.PlanId, kind = decision.Action.Kind.ToString(),
            decision.Reason, decision.Assessment });
        var waitDelay = TimeSpan.FromMilliseconds(Math.Clamp(decision.RecheckAfterMs, 250, 30000));
        _awaitingAcceptance = new(Describe(decision.Action), plan.PlanId, null, null,
            now + waitDelay, now + waitDelay, plan.MinorDecision?.NodeId, null, null);
    }

    private void Dispatch(GameState state, GameActionKind kind, string? planId, string decisionKey,
        string expectedResult, string? nodeId, DateTimeOffset now)
    {
        if (kind == GameActionKind.BuildHouse && _captureFrameAsync is null)
        {
            FailOnce(decisionKey, "缺少畫面擷取回呼，無法驗證綠框，已停用動態建屋", now, nodeId);
            return;
        }

        if (!GameActionRegistry.TryBuild(kind, state, _bindings, out var procedure, out var status,
                PendingSnapshots(), _resourceTargets, _settings.EnableAutoAgeUp))
        { FailOnce(decisionKey, status, now, nodeId); return; }

        if (procedure.Steps.Any(step => step.Kind == ProcedureStepKind.GameKey) && !KeyboardReady(out var keyboardReason))
        { FailOnce(decisionKey, keyboardReason, now, nodeId); return; }

        StartExecution(procedure, planId, decisionKey, expectedResult, nodeId, state, now,
            dynamicBuildHouse: kind == GameActionKind.BuildHouse);
    }

    private void StartExecution(GameActionProcedure procedure, string? planId, string decisionKey,
        string expectedResult, string? nodeId, GameState baseline, DateTimeOffset now, bool dynamicBuildHouse)
    {
        if (_executionCancellation.IsCancellationRequested)
        {
            _executionCancellation.Dispose();
            _executionCancellation = new CancellationTokenSource();
        }

        var actionId = Guid.NewGuid().ToString("N");
        _executionAttempt = new(procedure, planId, decisionKey, actionId, baseline, expectedResult, nodeId, now);
        _executionAbortState = null;
        var token = _executionCancellation.Token;
        var pending = PendingSnapshots();
        _executionTask = dynamicBuildHouse
            ? Task.Run(() => ExecuteBuildHouseAsync(baseline, pending, token), token)
            : Task.Run(() => RunProcedure(procedure, token), token);
        LastStatus = $"正在執行：{procedure.Description}";
    }

    private ExecutionResult RunProcedure(GameActionProcedure procedure, CancellationToken cancellationToken)
    {
        var sent = _input.TryExecuteProcedure(procedure, _profile.MinimapRegion!.Value,
            _profile.CommandGridRegion!.Value, _profile.CommandGridRows, _profile.CommandGridColumns,
            out var status, cancellationToken);
        return new ExecutionResult(sent, status, procedure, SafeAbort: false);
    }

    /// <summary>
    /// ADR 0021 的動態建屋：先用選取面板差異確認真的選到閒置村民，再進入放置模式逐點
    /// 掃描綠框。任何一步取消都立刻停止；六個候選點都沒有綠框時送 Escape 退出放置模式，
    /// 絕不盲點（盲點會扣木材卻蓋不成房子）。
    /// </summary>
    private async Task<ExecutionResult> ExecuteBuildHouseAsync(GameState baseline,
        IReadOnlyList<PendingGameTask> pending, CancellationToken cancellationToken)
    {
        if (_profile.CommandPanelRegion is not { } commandPanel ||
            _profile.BattlefieldRegion is not { } battlefield)
            return new ExecutionResult(false, "HUD profile 缺少選取面板或戰場區域，無法驗證建屋綠框", null, false);

        if (!_bindings.TryGetKeys("selectIdleVillager", out var idle, out var reason)) return Failed(reason);
        if (!_bindings.TryGetKeys("openEconomicBuildings", out var economic, out reason)) return Failed(reason);
        if (!_bindings.TryGetKeys("buildHouse", out var house, out reason)) return Failed(reason);

        // 1) 選取驗證：沒有閒置村民時 `.` 不會改變命令面板，後續 Q > Q 會落到錯誤物件。
        var before = await CaptureAsync(cancellationToken);
        if (before is null) return Failed("無法擷取建造前畫面，已安全放棄");
        if (!_input.TrySendKeys(idle, cancellationToken, out var status)) return new(false, status, null, false);
        if (!WaitInterruptible(SelectionSettleMs, cancellationToken)) return Cancelled();

        var after = await CaptureAsync(cancellationToken);
        if (after is null) return Failed("無法擷取選取後畫面，已安全放棄");
        if (before.Width != after.Width || before.Height != after.Height)
            return Failed("選取前後畫面尺寸不一致，已安全放棄");

        var panel = commandPanel.ToPixels(before.Width, before.Height);
        var diff = SelectionPanelDiff.ComputeMeanAbsoluteDiff(before.BgraPixels.Span, after.BgraPixels.Span,
            before.Width, before.Height, panel);
        if (diff < SelectionPanelDiff.DefaultChangeThreshold)
        {
            _logger?.Write("build_house.no_idle_villager_selected", new
            {
                difference = diff,
                threshold = SelectionPanelDiff.DefaultChangeThreshold,
            });
            return new ExecutionResult(false, "未選到閒置村民，已安全放棄建造房屋", null, SafeAbort: true);
        }

        // 2) 進入放置模式。Q > Q 的上下文相關延遲不可省略。
        if (!_input.TrySendKeys(economic, cancellationToken, out status)) return new(false, status, null, false);
        if (!WaitInterruptible(SelectionSettleMs, cancellationToken)) return Cancelled();
        if (!_input.TrySendKeys(house, cancellationToken, out status)) return new(false, status, null, false);
        if (!WaitInterruptible(SelectionSettleMs, cancellationToken)) return Cancelled();

        // 3) 逐點掃描綠框；每一步移動、等待與擷取前都檢查取消。
        var candidates = BuildFootprintScanner.GenerateSpiralCandidates(battlefield);
        var tested = 0;
        for (var index = 0; index < candidates.Count && tested < MaxFootprintCandidates; index++, tested++)
        {
            if (cancellationToken.IsCancellationRequested) return Cancelled();
            var point = candidates[index];
            if (!_input.TryMoveCursorTo(point.X, point.Y, cancellationToken, out status))
            {
                ExitPlacementMode();
                return new ExecutionResult(false, status, null, false);
            }
            if (!WaitInterruptible(FootprintSettleMs, cancellationToken)) return Cancelled();
            if (cancellationToken.IsCancellationRequested) return Cancelled();

            var frame = await CaptureAsync(cancellationToken);
            if (frame is null)
            {
                if (!cancellationToken.IsCancellationRequested) ExitPlacementMode();
                return Failed("無法擷取綠框預覽畫面，已安全放棄");
            }

            var evaluation = BuildFootprintScanner.EvaluatePoint(frame.BgraPixels.Span, frame.Width, frame.Height,
                point.X, point.Y);
            if (!evaluation.IsValid) continue;

            // 先建構最終程序（再驗一次人口與木材），確定可以登記 acceptance 才點擊。
            if (!GameActionRegistry.TryBuild(GameActionKind.BuildHouse, baseline, _bindings, out var procedure,
                    out var buildStatus, pending, _resourceTargets, _settings.EnableAutoAgeUp,
                    overrideBuildPoint: point))
            {
                ExitPlacementMode();
                return new ExecutionResult(false, buildStatus, null, false);
            }

            _logger?.Write("build_house.footprint_found", new
            {
                candidate = index,
                point.X,
                point.Y,
                evaluation.GreenRatio,
                evaluation.RedRatio,
            });

            // 沒有 ControlFrameWindow 時仍保留 120ms 的預覽等待，維持「先預覽再點擊」節奏。
            if (_previewClickAsync is null &&
                !WaitInterruptible(Math.Clamp(_settings.TargetPreviewDurationMs, 0, 1000), cancellationToken))
                return Cancelled();

            if (!_input.TryClickAt(point.X, point.Y, rightClick: false, cancellationToken, out status))
                return new ExecutionResult(false, status, null, false);

            return new ExecutionResult(true, status, procedure, SafeAbort: false);
        }

        // 4) 六個點都沒有有效綠框：務必退出放置模式，不留下半套狀態。
        ExitPlacementMode();
        _logger?.Write("build_house.no_valid_footprint", new
        {
            tested,
            candidates = candidates.Count,
            battlefield = new { battlefield.X, battlefield.Y, battlefield.Width, battlefield.Height },
        });
        return new ExecutionResult(false, $"測試 {tested} 個候選點皆無有效綠框，已按 Escape 退出放置模式",
            null, SafeAbort: true);

        ExecutionResult Failed(string detail) => new(false, detail, null, SafeAbort: false);

        ExecutionResult Cancelled() => new(false, "程序已由使用者停止", null, SafeAbort: false);
    }

    private async ValueTask<CapturedFrame?> CaptureAsync(CancellationToken cancellationToken)
    {
        if (_captureFrameAsync is null) return null;
        try
        {
            return await _captureFrameAsync(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        catch (Exception exception)
        {
            _logger?.WriteException("build_house.capture_failed", exception);
            return null;
        }
    }

    private void ExitPlacementMode()
    {
        var sent = _input.TrySendKeys([EscapeChord], CancellationToken.None, out var status);
        _logger?.Write("build_house.escape_sent", new { sent, status });
    }

    private static bool WaitInterruptible(int milliseconds, CancellationToken cancellationToken) =>
        milliseconds <= 0
            ? !cancellationToken.IsCancellationRequested
            : !cancellationToken.WaitHandle.WaitOne(milliseconds);

    private void HandleExecutionCompletion(LiveCoachUpdate update, DateTimeOffset now)
    {
        if (_executionTask?.IsCompleted != true) { LastStatus = $"正在執行：{_executionAttempt?.Procedure.Description}"; return; }
        var task = _executionTask;
        var attempt = _executionAttempt!;
        _executionTask = null;
        _executionAttempt = null;
        ExecutionResult result;
        try { result = task.GetAwaiter().GetResult(); }
        catch (OperationCanceledException) { result = new(false, "程序已取消", null, false); }
        catch (Exception exception) { result = new(false, $"輸入程序例外：{exception.Message}", null, false); }

        if (!result.Sent)
        {
            // 使用者介入（Yielded／ArmedIdle）中止的輸入不是程式失敗，pending 仍保留對帳。
            if (_executionAbortState is { } abortState)
            {
                _executionAbortState = null;
                LastStatus = abortState == CoPilotState.Yielded
                    ? "使用者接手，已中止本次輸入"
                    : $"輸入已中止：{result.Status}";
                return;
            }

            // 安全放棄（未選到村民／沒有綠框）只冷卻，不累積失敗次數。
            if (result.SafeAbort)
            {
                _lastDispatchedAt[attempt.Procedure.Kind] = now;
                LastStatus = result.Status;
                EnqueueEvent(new("visual_action_blocked", result.Status, now, PlanUpdateScope.Minor, attempt.NodeId));
                return;
            }

            FailOnce(attempt.DecisionKey, result.Status, now, attempt.NodeId);
            return;
        }

        var procedure = result.Procedure ?? attempt.Procedure;
        _executionAbortState = null;
        if (attempt.PlanId is { } planId) _sentPlans.Add(planId);
        _recentActions.Enqueue(now); _lastActionAt = now; _consecutiveFailures = 0; _lastFailedPlanId = null;
        _lastDispatchedAt[procedure.Kind] = now;

        var acceptanceDeadline = now + procedure.Timeout;
        var completionWindow = procedure.CompletionTimeout ?? procedure.Timeout;
        var queuePosition = procedure.Kind == GameActionKind.QueueVillager
            ? _pendingTasks.Count(task => task.Snapshot.Kind == GameActionKind.QueueVillager) + 1
            : 1;
        var completionDeadline = now + TimeSpan.FromTicks(completionWindow.Ticks * queuePosition);
        var baseline = new ActionOutcomeBaseline(procedure.Kind, procedure.Post, attempt.Baseline,
            now, acceptanceDeadline);
        var taskSnapshot = new PendingGameTask(attempt.ActionId, procedure.Kind, PendingTaskState.Issued,
            now, completionDeadline, procedure.Description, CompletionDescription(procedure.Kind),
            ActorDescription(procedure.Kind));
        _awaitingAcceptance = new(procedure.Description, attempt.DecisionKey, attempt.ActionId, baseline,
            now, acceptanceDeadline, attempt.NodeId, taskSnapshot, procedure);
        LastStatus = $"已送出：{procedure.Description}；確認遊戲是否接受";
        EnqueueEvent(new("visual_action_issued", $"{procedure.Description}；預期：{attempt.ExpectedResult}", now,
            PlanUpdateScope.Minor, attempt.NodeId, PreviousActionResult.NotApplicable, taskSnapshot));
        _logger?.Write("automation.sent", new { planId = attempt.PlanId, decisionKey = attempt.DecisionKey,
            kind = procedure.Kind.ToString(), procedure.Description, inputStatus = result.Status,
            dispatchPolicy = procedure.DispatchPolicy.ToString(),
            acceptancePostcondition = procedure.Post.Kind.ToString(),
            completionPostcondition = procedure.CompletionPost?.Kind.ToString(),
            resource = procedure.Post.Resource?.ToString(), procedure.Post.Amount, attempt.ExpectedResult });
    }

    private void HandleAcceptance(LiveCoachUpdate update, GameHistory? history, DateTimeOffset now)
    {
        var pending = _awaitingAcceptance!;

        // Observe／Wait 沒有遊戲側後果，等待時間到就重新觀察。
        if (pending.Baseline is null)
        {
            if (now < pending.NotBefore) { LastStatus = $"等待中：{pending.Description}"; return; }
            EnqueueEvent(new("visual_wait_elapsed", $"重新觀察：{pending.Description}", now,
                PlanUpdateScope.Minor, pending.NodeId));
            LastStatus = $"等待完成，重新觀察：{pending.Description}";
            _awaitingAcceptance = null;
            return;
        }

        var result = ActionOutcomeVerifier.Evaluate(pending.Baseline, update.State, history, now, out var status);
        switch (result)
        {
            case PreviousActionResult.Confirmed:
                var accepted = pending.Task! with { State = PendingTaskState.Accepted };
                if (pending.Procedure?.CompletionPost is { } completionPost)
                {
                    var completionBaseline = new ActionOutcomeBaseline(pending.Baseline.Kind, completionPost,
                        pending.Baseline.State, now, accepted.Deadline);
                    _pendingTasks.Add(new(accepted, completionBaseline, pending.PlanId, pending.NodeId));
                }
                EnqueueEvent(new("visual_action_accepted", $"{pending.Description}：{status}", now,
                    PlanUpdateScope.Minor, pending.NodeId, PreviousActionResult.Confirmed, accepted));
                _logger?.Write("automation.accepted", new { planId = pending.PlanId, pending.Description, status,
                    taskId = accepted.TaskId, accepted.Deadline });
                LastStatus = $"命令已接受：{pending.Description}；scheduler 已釋放";
                _awaitingAcceptance = null;
                _consecutiveFailures = 0;
                return;

            case PreviousActionResult.Failed:
                if (pending.Baseline.Kind == GameActionKind.BuildHouse) _housePlacementIndex++;
                var failed = pending.Task! with { State = PendingTaskState.Failed };
                _awaitingAcceptance = null;
                FailOnce(pending.PlanId, $"{pending.Description}：{status}", now, pending.NodeId, failed);
                return;

            default:
                LastStatus = $"等待命令接受：{pending.Description}（{status}）";
                return;
        }
    }

    /// <summary>
    /// Accepted 工作只在這裡背景推進到 ObservedCompleted／Failed；本方法不占用 dispatch slot。
    /// 多筆 QueueVillager 以人口增量依序結案，避免同一次出生錯誤完成整條 queue。
    /// </summary>
    private void ReconcilePendingTasks(LiveCoachUpdate update, GameHistory? history, DateTimeOffset now,
        int populationIncrease)
    {
        var remainingBirths = populationIncrease;
        foreach (var tracked in _pendingTasks.OrderBy(task => task.Snapshot.IssuedAt).ToArray())
        {
            if (tracked.Snapshot.Kind == GameActionKind.QueueVillager)
            {
                if (remainingBirths > 0)
                {
                    remainingBirths--;
                    CompleteTask(tracked, now, "觀察到新村民出生");
                }
                else if (now >= tracked.Snapshot.Deadline)
                {
                    FailTask(tracked, now, "期限內未觀察到村民出生");
                }
                continue;
            }

            var result = ActionOutcomeVerifier.Evaluate(tracked.CompletionBaseline, update.State, history, now,
                out var status);
            if (result == PreviousActionResult.Confirmed) CompleteTask(tracked, now, status);
            else if (result == PreviousActionResult.Failed) FailTask(tracked, now, status);
        }
    }

    private void CompleteTask(TrackedTask tracked, DateTimeOffset now, string status)
    {
        _pendingTasks.Remove(tracked);
        var completed = tracked.Snapshot with { State = PendingTaskState.ObservedCompleted };
        EnqueueEvent(new("visual_action_completed", $"{tracked.Snapshot.Description}：{status}", now,
            PlanUpdateScope.Minor, tracked.NodeId, PreviousActionResult.Confirmed, completed));
        _logger?.Write("automation.completed", new { tracked.PlanId, taskId = completed.TaskId,
            kind = completed.Kind.ToString(), status });
    }

    private void FailTask(TrackedTask tracked, DateTimeOffset now, string status)
    {
        _pendingTasks.Remove(tracked);
        if (tracked.Snapshot.Kind == GameActionKind.BuildHouse) _housePlacementIndex++;
        var failed = tracked.Snapshot with { State = PendingTaskState.Failed };
        EnqueueEvent(new("visual_action_failed", $"{tracked.Snapshot.Description}：{status}", now,
            PlanUpdateScope.Minor, tracked.NodeId, PreviousActionResult.Failed, failed));
        _logger?.Write("automation.task_failed", new { tracked.PlanId, taskId = failed.TaskId,
            kind = failed.Kind.ToString(), status });
    }

    private int ObservePopulationIncrease(GameState? state)
    {
        if (state?.Population?.IsUsable != true) return 0;
        var current = state.Population.Value.GetValueOrDefault();
        var increase = _lastReliablePopulation is { } previous ? Math.Max(0, current - previous) : 0;
        _lastReliablePopulation = current;
        return increase;
    }

    private PendingGameTask[] PendingSnapshots()
    {
        var tasks = _pendingTasks.Select(task => task.Snapshot).ToList();
        if (_awaitingAcceptance?.Task is { } issued) tasks.Add(issued);
        return tasks.ToArray();
    }

    private void PruneRecentActions(DateTimeOffset now)
    {
        while (_recentActions.TryPeek(out var at) && now - at > TimeSpan.FromMinutes(1)) _recentActions.Dequeue();
    }

    private void OnArbitratorAbortRequested(string reason)
    {
        // 事件可能來自低階 Hook 執行緒：這裡只做可安全跨執行緒的取消與狀態記錄，
        // pending 的結案一律留到下一次主迴圈（Yielded 絕不把既有工作標成 Failed）。
        try { _executionCancellation.Cancel(); }
        catch (ObjectDisposedException) { /* Enable 正在換新 CTS，交給下一次 Refresh 處理。 */ }
        Volatile.Write(ref _pendingAbortState, (int)_arbitrator.State);
    }

    private void ApplyPendingAbort(DateTimeOffset now)
    {
        var encoded = Volatile.Read(ref _pendingAbortState);
        if (encoded < 0) return;
        if (Interlocked.CompareExchange(ref _pendingAbortState, -1, encoded) != encoded) return;
        var state = (CoPilotState)encoded;
        if (!IsEnabled) return;

        if (state == CoPilotState.HardStopped)
        {
            var tasks = new List<PendingGameTask>();
            if (_awaitingAcceptance?.Task is { } issued) tasks.Add(issued);
            tasks.AddRange(_pendingTasks.Select(task => task.Snapshot));
            foreach (var task in tasks)
                EnqueueEvent(new("visual_action_failed", $"助手硬停止：{task.Description}", now,
                    PlanUpdateScope.Minor, null, PreviousActionResult.Failed,
                    task with { State = PendingTaskState.Failed }));

            _awaitingAcceptance = null;
            _pendingTasks.Clear();
            IsEnabled = false;
            LastStatus = "助手已硬停止，需使用者重新啟動";
            _logger?.Write("copilot.hard_stopped", new
            {
                reason = _arbitrator.Snapshot.Reason,
                tasks = tasks.Count,
            });
            return;
        }

        // Yielded／ArmedIdle：只中止進行中的輸入程序；pending 持續背景對帳。
        // 即使任務剛好在這裡之前完成，也必須記下中止狀態——它的 Token 是我們取消的，
        // 絕不能在 HandleExecutionCompletion 被誤判為程式失敗。
        var logKey = state == CoPilotState.Yielded ? "copilot.yielded_mid_action" : "copilot.input_aborted";
        if (_executionTask is not null)
        {
            _executionAbortState = state;
            _logger?.Write(logKey, new
            {
                state = state.ToString(),
                action = _executionAttempt?.Procedure.Description,
            });
        }

        if (_awaitingAcceptance is not null)
        {
            _logger?.Write(logKey, new
            {
                state = state.ToString(),
                action = _awaitingAcceptance.Description,
            });
            _awaitingAcceptance = null;
        }
    }

    private static string NotReadyReason(LiveCoachUpdate update) => update.Lifecycle switch
    {
        GameLifecycleState.GamePaused => "遊戲已暫停，助手待命",
        GameLifecycleState.GameLoading => "等待可靠 HUD，助手待命",
        GameLifecycleState.GameDetected => "遊戲視窗已偵測，等待進入對局",
        GameLifecycleState.GameUnavailable => "遊戲畫面暫時無法讀取，助手待命",
        GameLifecycleState.GameEnded => "對局已結束",
        _ => "等待遊戲就緒",
    };

    private static string DescribeArbitration(CoPilotArbitrationSnapshot snapshot) => snapshot.State switch
    {
        CoPilotState.Yielded => snapshot.ResumeRemaining is { } remaining
            ? $"使用者操作中，{remaining.TotalSeconds:0.0}s 後接手"
            : "使用者操作中，助手讓出",
        CoPilotState.ArmedIdle => $"助手待命：{snapshot.Reason}",
        CoPilotState.HardStopped => $"已停止：{snapshot.Reason}",
        _ => snapshot.Reason,
    };

    private void EnqueueEvent(PlanningEvent planningEvent)
    {
        _planningEvents.Enqueue(planningEvent);
        _externalReport?.Invoke(planningEvent);
    }

    private static string CompletionDescription(GameActionKind kind) => kind switch
    {
        GameActionKind.QueueVillager => "新村民出生",
        GameActionKind.BuildHouse => "房屋完成且人口上限增加",
        GameActionKind.AdvanceAge => "時代推進完成",
        _ => "註冊表 completion postcondition 成立",
    };

    private static string? ActorDescription(GameActionKind kind) => kind switch
    {
        GameActionKind.QueueVillager or GameActionKind.AdvanceAge => "TownCenter（由已驗證快捷鍵選取，無穩定 entity id）",
        GameActionKind.BuildHouse => "IdleVillager（由已驗證快捷鍵選取，無穩定 entity id）",
        _ => null,
    };

    public PlanningEvent? ConsumePlanningEvent()
        => _planningEvents.TryDequeue(out var result) ? result : null;

    private void FailOnce(string planId, string reason, DateTimeOffset now, string? nodeId,
        PendingGameTask? task = null)
    {
        if (_lastFailedPlanId == planId) return;
        _lastFailedPlanId = planId; _consecutiveFailures++;
        LastStatus = $"已阻擋：{reason}（{_consecutiveFailures}/3）";
        EnqueueEvent(new("visual_action_blocked", reason, now, PlanUpdateScope.Minor, nodeId,
            PreviousActionResult.Failed, task));
        _logger?.Write("automation.blocked", new { planId, reason, consecutiveFailures = _consecutiveFailures });
        if (_consecutiveFailures >= 3) Disable($"連續三次無法安全操作：{reason}");
    }

    public static string Describe(GameAction action) => action.Kind switch
    {
        GameActionKind.Observe => "重新觀察畫面",
        GameActionKind.Wait => "等待",
        GameActionKind.QueueVillager => action.Quantity > 1 ? $"生產村民 ×{action.Quantity}" : "生產村民",
        GameActionKind.AdvanceAge => "升時代",
        GameActionKind.GatherFood => "指派村民採集食物",
        GameActionKind.GatherWood => "指派村民採集木材",
        GameActionKind.GatherGold => "指派村民採集黃金",
        GameActionKind.BuildHouse => "建造房屋",
        _ => action.Kind.ToString(),
    };

    private sealed record AwaitingAcceptance(
        string Description,
        string PlanId,
        string? ActionId,
        ActionOutcomeBaseline? Baseline,
        DateTimeOffset NotBefore,
        DateTimeOffset Deadline,
        string? NodeId,
        PendingGameTask? Task,
        GameActionProcedure? Procedure);

    private sealed record TrackedTask(PendingGameTask Snapshot, ActionOutcomeBaseline CompletionBaseline,
        string PlanId, string? NodeId);

    private sealed record ExecutionAttempt(GameActionProcedure Procedure, string? PlanId, string DecisionKey,
        string ActionId, GameState Baseline, string ExpectedResult, string? NodeId, DateTimeOffset StartedAt);

    private sealed record ExecutionResult(bool Sent, string Status, GameActionProcedure? Procedure, bool SafeAbort);

    private static object? Snapshot(GameState? state) => state is null ? null : new
    {
        age = state.Age?.ToString(),
        food = state.Food?.IsUsable == true ? state.Food.Value : null,
        wood = state.Wood?.IsUsable == true ? state.Wood.Value : null,
        gold = state.Gold?.IsUsable == true ? state.Gold.Value : null,
        stone = state.Stone?.IsUsable == true ? state.Stone.Value : null,
        population = state.Population?.IsUsable == true ? state.Population.Value : null,
        populationCap = state.PopulationCap?.IsUsable == true ? state.PopulationCap.Value : null,
    };
}
