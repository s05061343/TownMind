using AgePilot.Core;
using AgePilot.Core.History;
using AgePilot.Core.Recommendations;
using AgePilot.Core.Rules;
using AgePilot.Core.Persistence;
using AgePilot.Vision.Capture;
using AgePilot.Vision.Observations;
using AgePilot.Vision.Ocr;
using AgePilot.Vision.Profiles;
using AgePilot.Infrastructure.Diagnostics;
using AgePilot.Core.Configuration;
using AgePilot.Core.Planning;
using AgePilot.Infrastructure.Planning;
using AgePilot.Vision.Images;
using AgePilot.Vision.Geometry;
using AgePilot.Vision.World;

namespace AgePilot.App;

public sealed class LiveCoachService(
    string profilePath,
    AppSettings settings,
    int scanIntervalMilliseconds = 500,
    ISessionRepository? sessionRepository = null,
    LocalJsonLineLogger? logger = null,
    LlamaServerPlanner? sharedPlanner = null) : IDisposable
{
    private readonly WindowsGameWindowLocator _locator = new();
    private readonly WindowsGdiFrameCapture _capture = new();
    private readonly PaddleNumericOcrEngine _ocr = new();
    private readonly TemporalGameStateEstimator _estimator = new();
    private readonly GameHistory _history = new();
    private readonly StrategyEngine _strategy = new(sharedPlanner ?? new LlamaServerPlanner(settings, logger),
        new StrategyDirective("穩定發展經濟並升至玩家指定時代", settings.TargetAge), ownsPlanner: sharedPlanner is null);
    private readonly RecommendationCoordinator _recommendationCoordinator = new();
    private readonly GameLifecycleTracker _lifecycle = new();
    private readonly MinimapAnalyzer _minimapAnalyzer = new();
    private readonly HudProfile _profile = HudProfileLoader.Load(profilePath);
    private readonly ISessionRepository? _sessions = sessionRepository;
    private readonly HashSet<string> _activeRecommendationIds = [];
    private AdaptiveHudOcrAnalyzer? _adaptiveOcr;
    private VisualPromptComposer? _visualComposer;
    private long? _sessionId;
    private DateTimeOffset _lastSnapshotAt = DateTimeOffset.MinValue;
    private GameLifecycleState? _lastLoggedLifecycle;
    private string _lastLoggedRecommendations = string.Empty;
    private string? _previousVisualAction;
    private string? _previousVisualResult;
    private string? _lastPopulationDiagnostic;

    public async Task RunAsync(
        Func<LiveCoachUpdate, Task> onUpdate,
        CancellationToken cancellationToken)
    {
        if (_sessions is not null)
        {
            await _sessions.InitializeAsync(cancellationToken);
        }
        _adaptiveOcr ??= new AdaptiveHudOcrAnalyzer(_ocr, _profile);
        _visualComposer ??= new VisualPromptComposer(
            VlmPipelinePresetCatalog.Get(settings.VlmPipelinePresetId), _profile);

        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                var cycleStartedAt = DateTimeOffset.UtcNow;
                try
                {
                    var window = _locator.Find();
                    if (window is null)
                    {
                        await EndSessionAsync(CancellationToken.None);
                        var lifecycle = _lifecycle.ObserveWindow(false);
                        LogLifecycle(lifecycle);
                        await onUpdate(LiveCoachUpdate.Disconnected(
                            lifecycle,
                            lifecycle == GameLifecycleState.GameEnded ? "對局已結束，等待下一局…" : "等待 AOE2 DE 遊戲視窗…"));
                    }
                    else
                    {
                        _ = _lifecycle.ObserveWindow(true);
                        await EnsureSessionAsync(cycleStartedAt, cancellationToken);
                        var frame = await _capture.CaptureAsync(window, cancellationToken);
                        _visualComposer.ObserveFrame(frame.BgraPixels.Span, frame.Width, frame.Height, frame.CapturedAt);
                        var raw = _adaptiveOcr.AnalyzeFrame(
                            frame.BgraPixels, frame.Width, frame.Height, frame.CapturedAt);
                        if (raw.IsPauseMenuVisible)
                        {
                            var paused = _lifecycle.ObserveFrame(true, 0);
                            LogLifecycle(paused);
                            await onUpdate(new LiveCoachUpdate(
                                true, "遊戲已暫停 · 建議暫停", paused, null, [], 0, 6,
                                DateTimeOffset.UtcNow - cycleStartedAt));
                            await Task.Delay(TimeSpan.FromMilliseconds(scanIntervalMilliseconds), cancellationToken);
                            continue;
                        }
                        var state = _estimator.Update(raw, frame.CapturedAt);
                        LogPopulationOcr(raw, state);
                        var map = _minimapAnalyzer.Analyze(frame.BgraPixels.Span, frame.Width, frame.Height, _profile.MinimapRegion, frame.CapturedAt);
                        _history.Add(state, frame.CapturedAt);
                        var health = CalculateVisionHealth(state);
                        var lifecycle = _lifecycle.ObserveFrame(false, 6 - health.UnavailableFields);
                        var planning = lifecycle == GameLifecycleState.GameActive
                            ? await _strategy.UpdateAsync(state, _history, map, frame.CapturedAt, cancellationToken,
                                visualFactory: request => _visualComposer.Compose(
                                    frame.BgraPixels.Span, frame.Width, frame.Height, request,
                                    $"battlefield=純世界視野；minimap=右下小地圖；command_panel 只在 inclusion reason 存在時提供；資源與時代由 OCR 文字提供；CommandGrid={_profile.CommandGridRows}x{_profile.CommandGridColumns}",
                                    _previousVisualAction, _previousVisualResult))
                            : _strategy.Pause(frame.CapturedAt, "等待可靠的 Active 遊戲狀態");
                        var activeRecommendations = GamePlanRecommendationAdapter.Convert(planning.Plan);
                        var visibleRecommendations = _recommendationCoordinator.Apply(activeRecommendations);
                        await PersistCycleAsync(frame.CapturedAt, state, activeRecommendations, cancellationToken);
                        LogLifecycle(lifecycle);
                        LogRecommendations(visibleRecommendations);
                        var status = lifecycle == GameLifecycleState.GameLoading
                            ? "遊戲載入中 · 等待可靠 HUD"
                            : $"監測中 · {FormatAge(state.Age)}";
                        await onUpdate(new LiveCoachUpdate(true, status, lifecycle, state,
                            lifecycle == GameLifecycleState.GameActive ? visibleRecommendations : [],
                            health.Confidence, health.UnavailableFields, DateTimeOffset.UtcNow - cycleStartedAt,
                            map, planning.Plan, planning.Status, _strategy.RuntimeStatus, frame));
                    }
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception exception)
                {
                    logger?.Write("vision.failure", new { type = exception.GetType().Name, exception.Message });
                    await onUpdate(LiveCoachUpdate.Disconnected(
                        _lifecycle.ObserveFailure(), $"遊戲暫時無法讀取：{exception.Message}"));
                }

                var remaining = TimeSpan.FromMilliseconds(scanIntervalMilliseconds) - (DateTimeOffset.UtcNow - cycleStartedAt);
                if (remaining > TimeSpan.Zero)
                {
                    await Task.Delay(remaining, cancellationToken);
                }
            }
        }
        finally
        {
            await EndSessionAsync(CancellationToken.None);
        }
    }

    private async Task EnsureSessionAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (_sessions is null || _sessionId is not null) return;
        _sessionId = await _sessions.StartSessionAsync(_profile.Id, now, cancellationToken);
        _lastSnapshotAt = DateTimeOffset.MinValue;
        _activeRecommendationIds.Clear();
    }

    private async Task PersistCycleAsync(
        DateTimeOffset capturedAt,
        GameState state,
        IReadOnlyList<Recommendation> recommendations,
        CancellationToken cancellationToken)
    {
        if (_sessions is null || _sessionId is not { } sessionId) return;
        if (capturedAt - _lastSnapshotAt >= TimeSpan.FromSeconds(5))
        {
            await _sessions.AddSnapshotAsync(sessionId, capturedAt, state, cancellationToken);
            _lastSnapshotAt = capturedAt;
        }

        var currentIds = recommendations.Select(item => item.Id).ToHashSet();
        foreach (var recommendation in recommendations.Where(item => !_activeRecommendationIds.Contains(item.Id)))
        {
            await _sessions.AddRecommendationAsync(sessionId, capturedAt, recommendation, cancellationToken);
        }
        _activeRecommendationIds.Clear();
        _activeRecommendationIds.UnionWith(currentIds);
    }

    private async Task EndSessionAsync(CancellationToken cancellationToken)
    {
        if (_sessions is null || _sessionId is not { } sessionId) return;
        _sessionId = null;
        _activeRecommendationIds.Clear();
        await _sessions.EndSessionAsync(sessionId, DateTimeOffset.UtcNow, cancellationToken);
    }

    private void LogLifecycle(GameLifecycleState lifecycle)
    {
        if (_lastLoggedLifecycle == lifecycle) return;
        _lastLoggedLifecycle = lifecycle;
        logger?.Write("game.lifecycle", new { state = lifecycle.ToString() });
    }

    private void LogRecommendations(IReadOnlyList<Recommendation> recommendations)
    {
        var ids = string.Join(",", recommendations.Select(item => item.Id));
        if (ids == _lastLoggedRecommendations) return;
        _lastLoggedRecommendations = ids;
        logger?.Write("recommendations.changed", new { ids = recommendations.Select(item => item.Id).ToArray() });
    }

    private void LogPopulationOcr(HudOcrResult raw, GameState state)
    {
        var observation = raw.Fields[HudField.Population];
        var parse = PopulationTextParser.ParseDetailed(observation.RawText);
        var outcome = _adaptiveOcr?.LastCacheOutcomes.FirstOrDefault(item => item.Key == HudField.Population.ToString());
        var usable = state.Population?.IsUsable == true && state.PopulationCap?.IsUsable == true;
        var signature = $"{observation.RawText}|{observation.Confidence:F3}|{raw.Population}|{usable}|{outcome?.Reason}";
        if (signature == _lastPopulationDiagnostic) return;
        _lastPopulationDiagnostic = signature;
        logger?.Write(usable ? "ocr.population.confirmed" : "ocr.population.unavailable", new
        {
            rawText = observation.RawText,
            observation.Confidence,
            parsedCurrent = raw.Population?.Current,
            parsedCap = raw.Population?.Cap,
            parseKind = parse?.Kind.ToString(),
            cacheReason = outcome?.Reason ?? "cached-observation",
            consistentCount = outcome?.ConsistentCount ?? 0,
        });
    }

    private static string FormatAge(GameAge? age) => age switch
    {
        GameAge.Dark => "黑暗時代",
        GameAge.Feudal => "封建時代",
        GameAge.Castle => "城堡時代",
        GameAge.Imperial => "帝王時代",
        _ => "時代確認中",
    };

    private static (double Confidence, int UnavailableFields) CalculateVisionHealth(GameState state)
    {
        var fields = new[] { state.Food, state.Wood, state.Gold, state.Stone, state.Population, state.PopulationCap };
        var usable = fields.Where(field => field?.IsUsable == true).ToArray();
        return (usable.Length == 0 ? 0 : usable.Average(field => field!.Confidence), fields.Length - usable.Length);
    }

    /// <summary>
    /// 供控制器在建屋掃描時擷取即時畫面（ADR 0021）。監測迴圈與動態掃描可能並行呼叫；
    /// <see cref="WindowsGdiFrameCapture"/> 會以鎖保護重用的 GDI 物件，並為每幀配置獨立的
    /// 像素緩衝區，因此兩條路徑不會互相踩到畫面。找不到遊戲視窗時回傳 <c>null</c>，
    /// 呼叫端必須 fail closed。
    /// </summary>
    public async ValueTask<CapturedFrame?> CaptureFrameAsync(CancellationToken cancellationToken)
    {
        var window = _locator.Find();
        if (window is null) return null;
        return await _capture.CaptureAsync(window, cancellationToken);
    }

    public void Dispose()
    {
        _ocr.Dispose();
        _strategy.Dispose();
        _capture.Dispose();
    }

    public void DismissRecommendation(string recommendationId) =>
        _recommendationCoordinator.Dismiss(recommendationId);

    public void ReportExecutionEvent(PlanningEvent executionEvent)
    {
        if (executionEvent.Kind == "visual_action_issued")
        {
            _previousVisualAction = executionEvent.Detail;
            _previousVisualResult = null;
        }
        else if (executionEvent.Kind == "visual_action_accepted")
        {
            _previousVisualAction = null;
            _previousVisualResult = $"命令已接受：{executionEvent.Detail}";
        }
        else if (executionEvent.Kind is "visual_action_completed" or "visual_action_failed" or "visual_action_blocked")
        {
            // 動作已由 ActionOutcomeVerifier 結案。必須清除：不清除的話之後每一輪 prompt 都會夾帶
            // 同一個 previousAction，讓模型對早已結束的動作反覆表態。
            _previousVisualAction = null;
            _previousVisualResult = executionEvent.Kind == "visual_action_completed"
                ? $"已完成：{executionEvent.Detail}"
                : $"已阻擋：{executionEvent.Detail}";
        }
        _strategy.ReportExecutionEvent(executionEvent);
    }
}

public sealed record LiveCoachUpdate(
    bool IsConnected,
    string Status,
    GameLifecycleState Lifecycle,
    GameState? State,
    IReadOnlyList<Recommendation> Recommendations,
    double VisionConfidence,
    int UnavailableFields,
    TimeSpan AnalysisLatency,
    MapContext? Map = null,
    GamePlan? Plan = null,
    string? PlanningStatus = null,
    PlannerRuntimeStatus? LlmStatus = null,
    CapturedFrame? Frame = null)
{
    public static LiveCoachUpdate Disconnected(GameLifecycleState lifecycle, string status) =>
        new(false, status, lifecycle, null, [], 0, 6, TimeSpan.Zero);
}
