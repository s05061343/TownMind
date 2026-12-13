using AgePilot.Core;
using AgePilot.Core.Configuration;
using AgePilot.Core.Automation;
using AgePilot.Core.Planning;
using AgePilot.Infrastructure.Diagnostics;
using AgePilot.Vision.Profiles;

namespace AgePilot.App;

/// <summary>
/// 消費 LLM 選定的具名動作，交由 <see cref="GameActionRegistry"/> 的程序執行，
/// 並以 <see cref="ActionOutcomeVerifier"/> 依 OCR 判定結果（ADR 0015）。
///
/// 舊版讓 VLM 自行回報前一動作是否成功，2026-08-13 三場實機 session 共 18 次決策中
/// 沒有任何一次回傳 Confirmed，導致每個動作都累積失敗、三次後自動停用。確認權因此移交本層。
/// </summary>
internal sealed class AutomationController
{
    private readonly AppSettings _settings;
    private readonly MouseCapabilitySession _mouseCapability;
    private readonly LocalJsonLineLogger? _logger;
    private readonly WindowsInputSender _input = new();
    private readonly HudProfile _profile;
    private readonly GameHotKeyBindings _bindings;
    private readonly string? _bindingsError;
    private readonly HashSet<string> _sentPlans = [];
    private readonly Queue<DateTimeOffset> _recentActions = [];
    private AwaitingAcceptance? _awaitingAcceptance;
    private readonly List<TrackedTask> _pendingTasks = [];
    private readonly Queue<PlanningEvent> _planningEvents = [];
    private int _consecutiveFailures;
    private DateTimeOffset _lastActionAt = DateTimeOffset.MinValue;
    private string? _lastFailedPlanId;
    private string? _lastLoggedPlanId;
    private int _housePlacementIndex;
    private Task<(bool Sent, string Status)>? _executionTask;
    private ExecutionAttempt? _executionAttempt;
    private CancellationTokenSource _executionCancellation = new();
    private int? _lastReliablePopulation;

    public AutomationController(AppSettings settings, MouseCapabilitySession mouseCapability,
        LocalJsonLineLogger? logger = null)
    {
        _settings = settings;
        _mouseCapability = mouseCapability;
        _logger = logger;
        _profile = HudProfileLoader.Load(settings.HudProfilePath);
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
    }

    public bool IsEnabled { get; private set; }
    public bool HasPendingAction => _awaitingAcceptance is not null || _pendingTasks.Count > 0;
    public string LastStatus { get; private set; } = "預演模式，不送出輸入";

    public bool Enable(bool requireDashboardPermission = true)
    {
        if (_executionTask?.IsCompleted == false)
            return RefuseEnable("前一個輸入程序仍在停止中", "execution_stopping");
        _executionTask = null;
        _executionAttempt = null;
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
        LastStatus = "已啟用，等待 LLM 選擇動作";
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

    public void Handle(LiveCoachUpdate update, DateTimeOffset now)
    {
        var plan = update.Plan;
        var decision = plan?.VisualDecision;
        if (!IsEnabled) { LastStatus = decision is null ? "預演：等待 LLM 決策" : $"預演：{Describe(decision.Action)}"; return; }
        if (!update.IsConnected || update.Lifecycle == GameLifecycleState.GameEnded)
        { Disable("遊戲已離線或結束，已自動停止"); return; }
        if (update.Lifecycle != GameLifecycleState.GameActive)
        { LastStatus = "已啟用；等待穩定的 Active 遊戲畫面"; return; }

        // 已接受工作的最終結果在背景核對，不再占用 dispatch slot。
        var populationIncrease = ObservePopulationIncrease(update.State);
        ReconcilePendingTasks(update, now, populationIncrease);

        if (_executionTask is not null) { HandleExecutionCompletion(update, now); return; }

        // 只在短期「命令是否被遊戲接受」窗口內序列化輸入；Accepted 後立即釋放。
        if (_awaitingAcceptance is not null) { HandleAcceptance(update, now); return; }

        if (decision is null || plan is null)
        { LastStatus = update.LlmStatus?.Phase == PlannerRuntimePhase.Planning ? "已啟用；LLM 規劃中" : "已啟用；等待 LLM 決策"; return; }

        if (_lastLoggedPlanId != plan.PlanId)
        {
            _lastLoggedPlanId = plan.PlanId;
            _logger?.Write("automation.decision", new { plan.PlanId, decision.Confidence,
                kind = decision.Action.Kind.ToString(), decision.Action.Quantity, decision.ExpectedResult });
        }

        if (plan.ExpiresAt <= now || decision.Confidence < 0.8)
        { FailOnce(plan.PlanId, "LLM 決策過期或信心不足", now, plan.MinorDecision?.NodeId); return; }
        if (_sentPlans.Contains(plan.PlanId) || now - _lastActionAt < TimeSpan.FromMilliseconds(500)) return;
        while (_recentActions.TryPeek(out var at) && now - at > TimeSpan.FromMinutes(1)) _recentActions.Dequeue();
        if (_recentActions.Count >= 30)
        { FailOnce(plan.PlanId, "每分鐘原子操作上限已達", now, plan.MinorDecision?.NodeId); return; }

        if (decision.Action.Kind is GameActionKind.Observe or GameActionKind.Wait)
        {
            _sentPlans.Add(plan.PlanId);
            LastStatus = decision.Action.Kind == GameActionKind.Wait
                ? $"LLM 決定等待：{decision.Reason}" : $"LLM 決定重新觀察：{decision.Reason}";
            _logger?.Write("automation.waiting", new { plan.PlanId, kind = decision.Action.Kind.ToString(),
                decision.Reason, decision.Assessment });
            var waitDelay = TimeSpan.FromMilliseconds(Math.Clamp(decision.RecheckAfterMs, 250, 30000));
            _awaitingAcceptance = new(Describe(decision.Action), plan.PlanId, null, null,
                now + waitDelay, now + waitDelay, plan.MinorDecision?.NodeId, null, null);
            return;
        }

        if (!GameActionRegistry.TryResolve(decision.Action.Kind, _bindings, update.State, update.State?.Age,
                out var procedure, out var blockedReason, _housePlacementIndex, PendingSnapshots()))
        { FailOnce(plan.PlanId, blockedReason, now, plan.MinorDecision?.NodeId); return; }

        if (procedure.Steps.Any(step => step.Kind == ProcedureStepKind.GameKey) && !KeyboardReady(out var keyboardReason))
        { FailOnce(plan.PlanId, keyboardReason, now, plan.MinorDecision?.NodeId); return; }

        var actionId = Guid.NewGuid().ToString("N");
        _executionAttempt = new(procedure, plan.PlanId, actionId, update.State ?? new GameState(),
            decision.ExpectedResult, plan.MinorDecision?.NodeId, now);
        _executionTask = Task.Run(() =>
        {
            var sent = _input.TryExecuteProcedure(procedure, _profile.MinimapRegion!.Value, _profile.CommandGridRegion!.Value,
                _profile.CommandGridRows, _profile.CommandGridColumns, out var status, _executionCancellation.Token);
            return (sent, status);
        });
        LastStatus = $"正在執行：{procedure.Description}";
    }

    private void HandleExecutionCompletion(LiveCoachUpdate update, DateTimeOffset now)
    {
        if (_executionTask?.IsCompleted != true) { LastStatus = $"正在執行：{_executionAttempt?.Procedure.Description}"; return; }
        var task = _executionTask;
        var attempt = _executionAttempt!;
        _executionTask = null;
        _executionAttempt = null;
        (bool sent, string inputStatus) result;
        try { result = task.GetAwaiter().GetResult(); }
        catch (Exception exception) { result = (false, $"輸入程序例外：{exception.Message}"); }
        if (!result.sent) { FailOnce(attempt.PlanId, result.inputStatus, now, attempt.NodeId); return; }

        _sentPlans.Add(attempt.PlanId); _recentActions.Enqueue(now); _lastActionAt = now; _consecutiveFailures = 0;
        var acceptanceDeadline = now + attempt.Procedure.Timeout;
        var completionWindow = attempt.Procedure.CompletionTimeout ?? attempt.Procedure.Timeout;
        var queuePosition = attempt.Procedure.Kind == GameActionKind.QueueVillager
            ? _pendingTasks.Count(task => task.Snapshot.Kind == GameActionKind.QueueVillager) + 1
            : 1;
        var completionDeadline = now + TimeSpan.FromTicks(completionWindow.Ticks * queuePosition);
        var baseline = new ActionOutcomeBaseline(attempt.Procedure.Kind, attempt.Procedure.Post, attempt.Baseline,
            now, acceptanceDeadline);
        var taskSnapshot = new PendingGameTask(attempt.ActionId, attempt.Procedure.Kind, PendingTaskState.Issued,
            now, completionDeadline, attempt.Procedure.Description, CompletionDescription(attempt.Procedure.Kind),
            ActorDescription(attempt.Procedure.Kind));
        _awaitingAcceptance = new(attempt.Procedure.Description, attempt.PlanId, attempt.ActionId, baseline,
            now, acceptanceDeadline, attempt.NodeId, taskSnapshot, attempt.Procedure);
        LastStatus = $"已送出：{attempt.Procedure.Description}；確認遊戲是否接受";
        EnqueueEvent(new("visual_action_issued", $"{attempt.Procedure.Description}；預期：{attempt.ExpectedResult}", now,
            PlanUpdateScope.Minor, attempt.NodeId, PreviousActionResult.NotApplicable, taskSnapshot));
        _logger?.Write("automation.sent", new { attempt.PlanId, kind = attempt.Procedure.Kind.ToString(),
            attempt.Procedure.Description, inputStatus = result.inputStatus,
            dispatchPolicy = attempt.Procedure.DispatchPolicy.ToString(),
            acceptancePostcondition = attempt.Procedure.Post.Kind.ToString(),
            completionPostcondition = attempt.Procedure.CompletionPost?.Kind.ToString(),
            resource = attempt.Procedure.Post.Resource?.ToString(), attempt.Procedure.Post.Amount, attempt.ExpectedResult });
    }

    private void HandleAcceptance(LiveCoachUpdate update, DateTimeOffset now)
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

        var result = ActionOutcomeVerifier.Evaluate(pending.Baseline, update.State, history: null, now, out var status);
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
    private void ReconcilePendingTasks(LiveCoachUpdate update, DateTimeOffset now, int populationIncrease)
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

            var result = ActionOutcomeVerifier.Evaluate(tracked.CompletionBaseline, update.State, history: null,
                now, out var status);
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

    private void EnqueueEvent(PlanningEvent planningEvent) => _planningEvents.Enqueue(planningEvent);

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

    private sealed record ExecutionAttempt(GameActionProcedure Procedure, string PlanId, string ActionId,
        GameState Baseline, string ExpectedResult, string? NodeId, DateTimeOffset StartedAt);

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
