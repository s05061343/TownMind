using AgePilot.Core;
using AgePilot.Core.Automation;
using AgePilot.Core.Configuration;
using AgePilot.Core.History;
using AgePilot.Core.Observations;
using AgePilot.Core.Planning;
using AgePilot.Infrastructure.Planning;
using AgePilot.Vision.Geometry;
using AgePilot.Vision.Benchmarking;
using AgePilot.Vision.Observations;
using AgePilot.Vision.Ocr;
using AgePilot.Vision.Profiles;
using AgePilot.Vision.Images;
using AgePilot.Vision.World;
using OpenCvSharp;

var tests = new (string Name, Action Run)[]
{
    ("Population parser repairs OCR separators safely", PopulationParserRepairsSeparatorsSafely),
    ("Ambiguous compact population fails closed", AmbiguousCompactPopulationFailsClosed),
    ("Population OCR uses field-specific refinement", PopulationOcrUsesFieldSpecificRefinement),
    ("Repaired population requires two independent scans", RepairedPopulationRequiresTwoScans),
    ("Failed OCR is retried on the next frame", FailedOcrIsRetried),
    ("Medium confidence population is confirmed as a pair", MediumConfidencePopulationIsConfirmedAsPair),
    ("Conflicting population candidates remain unavailable", ConflictingPopulationRemainsUnavailable),
    ("Population-dependent actions fail closed", PopulationDependentActionsFailClosed),
    ("House pressure blocks villagers and allows houses", HousePressureSelectsHouse),
    ("Planner schema exposes only state-safe actions", PlannerSchemaUsesSafeActions),
    ("Registry separates command acceptance from world completion", RegistrySeparatesAcceptanceFromCompletion),
    ("Pending ledger prevents duplicate work and projects population", PendingLedgerShapesAllowedActions),
    ("Accepted commands trigger continuous replanning with pending context", AcceptedCommandTriggersReplanning),
    ("GamePlan contracts are versioned with scoped budgets", GamePlanContractsAreVersioned),
    ("Compact schema emits only the allowed decision scopes", CompactSchemaFollowsScope),
    ("Compact adapter preserves execution semantics deterministically", CompactAdapterIsDeterministic),
    ("Compact adapter rejects invalid enum and scope combinations", CompactAdapterFailsClosed),
    ("Crossing the house threshold requests Minor replanning", HouseThresholdTriggersMinorReplan),
    ("Live trace setting is removed", LiveTraceSettingIsRemoved),
    ("Legacy live trace setting is removed on load", LegacyLiveTraceSettingIsRemovedOnLoad),
    ("VLM presets are immutable and validated", VlmPresetsAreValidated),
    ("Battlefield ROI maps to the reviewed calibration rectangle", BattlefieldRoiMapsExactly),
    ("Battlefield composition preserves aspect ratio", BattlefieldCompositionPreservesAspectRatio),
    ("Golden ROI content stays perceptually stable", GoldenRoiContentStaysPerceptuallyStable),
    ("Panel hash separates stable attempted and accepted evidence", PanelHashSeparatesEvidence),
    ("Rejected panel request does not consume evidence", RejectedPanelRequestDoesNotConsumeEvidence),
    ("Visual encoding is lazy until planning requests it", VisualEncodingIsLazy),
    ("Visual composition failure keeps planning request pending", VisualCompositionFailureKeepsRequestPending),
    ("Screenshot manifest OCR remains exact", ScreenshotManifestOcrRemainsExact),
    ("Arbitrator yields on human input and resumes after silence", ArbitratorYieldsOnHumanInputAndResumesAfterSilence),
    ("Arbitrator hard stop never auto resumes", ArbitratorHardStopNeverAutoResumes),
    ("Resource target provider persists and converts minimap points", ResourceTargetProviderPersistsAndConvertsMinimapPoints),
    ("Build footprint scanner selects green preview and rejects red", BuildFootprintScannerSelectsGreenAndRejectsRed),
    ("Selection panel diff detects unit selection change", SelectionPanelDiffDetectsSelectionChange),
    ("Runtime maintenance prioritizes house over villager and respects age up flag", RuntimeMaintenancePrioritizesHouseAndRespectsAgeUpFlag),
    ("GameActionRegistry builds gather minimap right click and advance age", GameActionRegistryBuildsGatherAndAdvanceAge),
    ("HudProfile 1080p loads and validates cleanly", HudProfile1080pLoadsAndValidatesCleanly),
};

var failures = 0;
foreach (var test in tests)
{
    try { test.Run(); Console.WriteLine($"PASS {test.Name}"); }
    catch (Exception exception) { failures++; Console.Error.WriteLine($"FAIL {test.Name}: {exception.Message}"); }
}
Console.WriteLine($"{tests.Length - failures}/{tests.Length} tests passed.");
return failures == 0 ? 0 : 1;

static void PopulationParserRepairsSeparatorsSafely()
{
    Equal(new PopulationValue(5, 5), PopulationTextParser.Parse("5/5"));
    Equal(new PopulationValue(5, 75), PopulationTextParser.Parse("5I75"));
    Equal(new PopulationValue(5, 100), PopulationTextParser.Parse("5|100"));
    Equal(new PopulationValue(5, 5), PopulationTextParser.Parse("515"));
    Equal(new PopulationValue(5, 15), PopulationTextParser.Parse("5115"));
    Equal(new PopulationValue(75, 100), PopulationTextParser.Parse("751100"));
    Equal(new PopulationValue(100, 200), PopulationTextParser.Parse("1001200"));
    Equal(new PopulationValue(5, 100), PopulationTextParser.Parse("5100"));
}

static void AmbiguousCompactPopulationFailsClosed()
{
    Equal<PopulationValue?>(null, PopulationTextParser.Parse("2234"));
    Equal<PopulationValue?>(null, PopulationTextParser.Parse("5/5/5"));
    Equal<PopulationValue?>(null, PopulationTextParser.Parse("5/501"));
    Equal<PopulationValue?>(null, PopulationTextParser.Parse("200/100"));
}

static void PopulationOcrUsesFieldSpecificRefinement()
{
    var engine = new RefiningFrameEngine();
    var result = Analyzer(engine).AnalyzeFrame(BlankFrame(), 2560, 1440, DateTimeOffset.UnixEpoch);
    Equal(new PopulationValue(5, 5), result.Population);
    Equal(1, engine.RefinementCount);
    Equal("5/5", result.Fields[HudField.Population].RawText);
}

static void RepairedPopulationRequiresTwoScans()
{
    var analyzer = Analyzer(new FrameSequenceEngine([
        FullFramePopulation(new("515", null, 0.97)),
        [new("515", null, 0.96)],
    ]));
    var estimator = new TemporalGameStateEstimator();
    var pixels = BlankFrame();
    var now = DateTimeOffset.UnixEpoch;
    var first = estimator.Update(analyzer.AnalyzeFrame(pixels, 2560, 1440, now), now);
    Equal(false, first.Population?.IsUsable == true);

    var populationRegion = new PixelRect(608, 15, 70, 36);
    pixels[(populationRegion.Y * 2560 + populationRegion.X) * 4] = 1;
    var secondAt = now.AddMilliseconds(500);
    var second = estimator.Update(analyzer.AnalyzeFrame(pixels, 2560, 1440, secondAt), secondAt);
    Equal(5, second.Population?.Value);
    Equal(5, second.PopulationCap?.Value);
    Equal(true, second.Population?.IsUsable == true && second.PopulationCap?.IsUsable == true);
}

static void FailedOcrIsRetried()
{
    var analyzer = Analyzer(new FrameSequenceEngine([
        FullFramePopulation(new("", null, 0.1)),
        [new("4/5", null, 0.95)],
    ]));
    var pixels = BlankFrame();
    var now = DateTimeOffset.UnixEpoch;
    var first = analyzer.AnalyzeFrame(pixels, 2560, 1440, now);
    Equal<PopulationValue?>(null, first.Population);
    Equal(7, analyzer.LastRecognizedRegionCount);

    var second = analyzer.AnalyzeFrame(pixels, 2560, 1440, now.AddMilliseconds(500));
    Equal(new PopulationValue(4, 5), second.Population);
    Equal(1, analyzer.LastRecognizedRegionCount);
}

static void MediumConfidencePopulationIsConfirmedAsPair()
{
    var analyzer = Analyzer(new FrameSequenceEngine([
        FullFramePopulation(new("4/5", null, 0.672)),
        [new("4/5", null, 0.672)],
    ]));
    var estimator = new TemporalGameStateEstimator();
    var pixels = BlankFrame();
    var now = DateTimeOffset.UnixEpoch;
    var first = estimator.Update(analyzer.AnalyzeFrame(pixels, 2560, 1440, now), now);
    Equal(false, first.Population?.IsUsable == true);
    Equal(false, first.PopulationCap?.IsUsable == true);

    var secondAt = now.AddMilliseconds(500);
    var second = estimator.Update(analyzer.AnalyzeFrame(pixels, 2560, 1440, secondAt), secondAt);
    Equal(4, second.Population?.Value);
    Equal(5, second.PopulationCap?.Value);
    Equal(true, second.Population?.IsUsable == true && second.PopulationCap?.IsUsable == true);

    _ = analyzer.AnalyzeFrame(pixels, 2560, 1440, now.AddMilliseconds(750));
    Equal(0, analyzer.LastRecognizedRegionCount);
}

static void ConflictingPopulationRemainsUnavailable()
{
    var estimator = new TemporalGameStateEstimator();
    var now = DateTimeOffset.UnixEpoch;
    var first = estimator.Update(RawPopulation("4/5", 0.6), now);
    var second = estimator.Update(RawPopulation("5/10", 0.6), now.AddMilliseconds(500));
    Equal(false, first.Population?.IsUsable == true);
    Equal(false, second.Population?.IsUsable == true);
    Equal(false, second.PopulationCap?.IsUsable == true);
}

static void PopulationDependentActionsFailClosed()
{
    var unknown = State(population: null, cap: null);
    Equal(false, GameActionRegistry.TryResolve(GameActionKind.QueueVillager, Bindings(), unknown, GameAge.Dark,
        out _, out var queueReason));
    Equal(true, queueReason.Contains("人口", StringComparison.Ordinal));
    Equal(false, GameActionRegistry.TryResolve(GameActionKind.BuildHouse, Bindings(), unknown, GameAge.Dark,
        out _, out var houseReason));
    Equal(true, houseReason.Contains("人口", StringComparison.Ordinal));
}

static void HousePressureSelectsHouse()
{
    var pressured = State(population: 18, cap: 20);
    Equal(false, GameActionRegistry.TryResolve(GameActionKind.QueueVillager, Bindings(), pressured, GameAge.Dark,
        out _, out _));
    Equal(true, GameActionRegistry.TryResolve(GameActionKind.BuildHouse, Bindings(), pressured, GameAge.Dark,
        out var house, out _));
    Equal(GameActionKind.BuildHouse, house.Kind);

    var safe = State(population: 17, cap: 20);
    Equal(true, GameActionRegistry.TryResolve(GameActionKind.QueueVillager, Bindings(), safe, GameAge.Dark,
        out _, out _));
}

static void PlannerSchemaUsesSafeActions()
{
    EqualSequence([GameActionKind.Observe, GameActionKind.Wait], LlamaServerPlanner.AllowedActions(State(null, null)));
    EqualSequence([GameActionKind.Observe, GameActionKind.Wait, GameActionKind.BuildHouse],
        LlamaServerPlanner.AllowedActions(State(18, 20)));
    EqualSequence([GameActionKind.Observe, GameActionKind.Wait, GameActionKind.QueueVillager],
        LlamaServerPlanner.AllowedActions(State(17, 20)));
}

static void HouseThresholdTriggersMinorReplan()
{
    var planner = new RecordingPlanner(Plan);
    using var engine = new StrategyEngine(planner);
    var history = new GameHistory();
    var now = DateTimeOffset.UnixEpoch;
    var safe = State(17, 20);
    history.Add(safe, now);
    _ = engine.UpdateAsync(safe, history, null, now, CancellationToken.None).Result;
    _ = engine.UpdateAsync(safe, history, null, now.AddMilliseconds(1), CancellationToken.None).Result;

    var pressured = State(18, 20);
    history.Add(pressured, now.AddSeconds(1));
    _ = engine.UpdateAsync(pressured, history, null, now.AddSeconds(1), CancellationToken.None).Result;
    Equal(2, planner.Contexts.Count);
    Equal(PlanUpdateScope.Minor, planner.Contexts[1].AllowedUpdateScope);
    Equal(true, planner.Contexts[1].RecentEvents.Any(item => item.Kind == "population_gate_changed"));
}

static void LiveTraceSettingIsRemoved() =>
    Equal<System.Reflection.PropertyInfo?>(null, typeof(AppSettings).GetProperty("EnableLiveTrace"));

static void LegacyLiveTraceSettingIsRemovedOnLoad()
{
    var directory = Path.Combine(Path.GetTempPath(), $"agepilot-settings-test-{Guid.NewGuid():N}");
    var path = Path.Combine(directory, "settings.json");
    Directory.CreateDirectory(directory);
    try
    {
        File.WriteAllText(path, "{\"EnableLiveTrace\":true,\"ScanIntervalMilliseconds\":500}");
        _ = new JsonSettingsStore(path).Load();
        Equal(false, File.ReadAllText(path).Contains("EnableLiveTrace", StringComparison.Ordinal));
    }
    finally
    {
        if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
    }
}

static void RegistrySeparatesAcceptanceFromCompletion()
{
    Equal(true, GameActionRegistry.TryResolve(GameActionKind.QueueVillager, Bindings(), State(10, 20), GameAge.Dark,
        out var villager, out _));
    Equal(ActionDispatchPolicy.ReturnAfterCommandAccepted, villager.DispatchPolicy);
    Equal(PostconditionKind.ResourceSpent, villager.Post.Kind);
    Equal(PostconditionKind.PopulationIncrease, villager.CompletionPost?.Kind);

    Equal(true, GameActionRegistry.TryResolve(GameActionKind.BuildHouse, Bindings(), State(18, 20), GameAge.Dark,
        out var house, out _));
    Equal(ActionDispatchPolicy.ReturnAfterCommandAccepted, house.DispatchPolicy);
    Equal(PostconditionKind.ResourceSpent, house.Post.Kind);
    Equal(PostconditionKind.PopulationCapIncrease, house.CompletionPost?.Kind);
}

static void PendingLedgerShapesAllowedActions()
{
    var now = DateTimeOffset.UnixEpoch;
    var queued = new PendingGameTask("villager-1", GameActionKind.QueueVillager, PendingTaskState.Accepted,
        now, now.AddSeconds(45), "生產村民", "新村民出生");
    EqualSequence([GameActionKind.Observe, GameActionKind.Wait, GameActionKind.BuildHouse],
        LlamaServerPlanner.AllowedActions(State(17, 20), [queued]));

    var house = new PendingGameTask("house-1", GameActionKind.BuildHouse, PendingTaskState.Accepted,
        now, now.AddSeconds(90), "建造房屋", "人口上限增加");
    EqualSequence([GameActionKind.Observe, GameActionKind.Wait],
        LlamaServerPlanner.AllowedActions(State(17, 20), [queued, house]));
    Equal(false, GameActionRegistry.TryResolve(GameActionKind.BuildHouse, Bindings(), State(17, 20), GameAge.Dark,
        out _, out var reason, pendingTasks: [queued, house]));
    Equal(true, reason.Contains("進行中", StringComparison.Ordinal));
}

static void AcceptedCommandTriggersReplanning()
{
    var planner = new RecordingPlanner(Plan);
    using var engine = new StrategyEngine(planner);
    var history = new GameHistory();
    var now = DateTimeOffset.UnixEpoch;
    var state = State(10, 20);
    history.Add(state, now);
    _ = engine.UpdateAsync(state, history, null, now, CancellationToken.None).Result;
    _ = engine.UpdateAsync(state, history, null, now.AddMilliseconds(1), CancellationToken.None).Result;

    var task = new PendingGameTask("villager-1", GameActionKind.QueueVillager, PendingTaskState.Accepted,
        now.AddSeconds(1), now.AddSeconds(46), "生產村民", "新村民出生");
    engine.ReportExecutionEvent(new PlanningEvent("visual_action_accepted", "生產村民命令已接受",
        now.AddSeconds(1), PlanUpdateScope.Minor, Task: task));
    _ = engine.UpdateAsync(state, history, null, now.AddSeconds(1), CancellationToken.None).Result;

    Equal(2, planner.Contexts.Count);
    Equal(PlanUpdateScope.Minor, planner.Contexts[1].AllowedUpdateScope);
    Equal("villager-1", planner.Contexts[1].PendingTasks?.Single().TaskId);
    Equal(true, planner.Contexts[1].RecentEvents.Any(item => item.Kind == "visual_action_accepted"));
}

static void GamePlanContractsAreVersioned()
{
    Equal("legacy-v1", GamePlanContractCatalog.Legacy.Id);
    Equal("compact-v2", GamePlanContractCatalog.CompactV2.Id);
    Equal(64, GamePlanContractCatalog.CompactV2.CompletionBudgets[PlanUpdateScope.Minor].TargetMedian);
    Equal(96, GamePlanContractCatalog.CompactV2.CompletionBudgets[PlanUpdateScope.Major].TargetMedian);
    Equal(200, GamePlanContractCatalog.CompactV2.CompletionBudgets[PlanUpdateScope.Major].PromotionCeiling);
    Equal(256, GamePlanContractCatalog.CompactV2.CompletionBudgets[PlanUpdateScope.Major].HardCap);
}

static void CompactSchemaFollowsScope()
{
    var minor = System.Text.Json.JsonSerializer.Serialize(LlamaServerPlanner.BuildCompactResponseFormat(
        PlanUpdateScope.Minor, [GameActionKind.Observe]));
    Equal(true, minor.Contains("\"minor\"", StringComparison.Ordinal));
    Equal(false, minor.Contains("\"medium\":", StringComparison.Ordinal));
    Equal(false, minor.Contains("\"major\":", StringComparison.Ordinal));
    Equal(false, minor.Contains("assessment", StringComparison.Ordinal));
    Equal(false, minor.Contains("expectedResult", StringComparison.Ordinal));

    var major = System.Text.Json.JsonSerializer.Serialize(LlamaServerPlanner.BuildCompactResponseFormat(
        PlanUpdateScope.Major, [GameActionKind.BuildHouse]));
    Equal(true, major.Contains("\"medium\":", StringComparison.Ordinal));
    Equal(true, major.Contains("\"major\":", StringComparison.Ordinal));
    Equal(false, major.Contains("quantity", StringComparison.Ordinal));
}

static void CompactAdapterIsDeterministic()
{
    var now = DateTimeOffset.UnixEpoch.AddSeconds(10);
    var state = State(18, 20);
    var context = new SituationContext(state,
        GameHistorySummarizer.Summarize(new GameHistory(), TimeSpan.FromSeconds(1), now), null, null, [], now,
        Directive: new StrategyDirective("test", GameAge.Castle), AllowedUpdateScope: PlanUpdateScope.Major);
    var response = new CompactGamePlanResponse(GameActionKind.BuildHouse, .91, 1500,
        PlanReasonCode.PopulationCap, PlanScopeEscalation.None, MinorPlanIntent.PreventPopulationBlock,
        MediumPlanIntent.GrowEconomy, MajorPlanIntent.AdvanceAge);
    var first = CompactGamePlanAdapter.Adapt(response, context, PlanUpdateScope.Major, now);
    var second = CompactGamePlanAdapter.Adapt(response, context, PlanUpdateScope.Major, now.AddMilliseconds(1));
    Equal(true, first.Success);
    Equal(GameActionKind.BuildHouse, first.Plan!.VisualDecision!.Action.Kind);
    Equal(1, first.Plan.VisualDecision.Action.Quantity);
    Equal(first.Plan.MajorDecision!.NodeId, second.Plan!.MajorDecision!.NodeId);
    Equal(first.Plan.MediumDecision!.NodeId, second.Plan.MediumDecision!.NodeId);
    Equal(first.Plan.MinorDecision!.NodeId, second.Plan.MinorDecision!.NodeId);
    Equal(true, first.Plan.MinorDecision.Evidence.Contains("18/20", StringComparison.Ordinal));
}

static void CompactAdapterFailsClosed()
{
    var now = DateTimeOffset.UnixEpoch.AddSeconds(10);
    var previous = Plan(now);
    var context = new SituationContext(State(17, 20),
        GameHistorySummarizer.Summarize(new GameHistory(), TimeSpan.FromSeconds(1), now), null, previous, [], now,
        Directive: new StrategyDirective("test", GameAge.Castle), AllowedUpdateScope: PlanUpdateScope.Minor);
    var unknown = new CompactGamePlanResponse(GameActionKind.QueueVillager, .9, 1000,
        (PlanReasonCode)999, PlanScopeEscalation.None, MinorPlanIntent.MaintainVillagerProduction);
    Equal(false, CompactGamePlanAdapter.Adapt(unknown, context, PlanUpdateScope.Minor, now).Success);
    var wrongScope = new CompactGamePlanResponse(GameActionKind.QueueVillager, .9, 1000,
        PlanReasonCode.EconomyGrowth, PlanScopeEscalation.None, MinorPlanIntent.MaintainVillagerProduction,
        MediumPlanIntent.GrowEconomy);
    Equal(false, CompactGamePlanAdapter.Adapt(wrongScope, context, PlanUpdateScope.Minor, now).Success);
    var nonRaising = wrongScope with { Medium = null, Raise = PlanScopeEscalation.Medium };
    Equal(true, CompactGamePlanAdapter.Adapt(nonRaising, context, PlanUpdateScope.Minor, now).Success);
    var contradiction = nonRaising with { Raise = PlanScopeEscalation.None, Minor = MinorPlanIntent.RecoverObservation };
    Equal(false, CompactGamePlanAdapter.Adapt(contradiction, context, PlanUpdateScope.Minor, now).Success);
    var waitForHouse = new CompactGamePlanResponse(GameActionKind.BuildHouse, .9, 1000,
        PlanReasonCode.PopulationCap, PlanScopeEscalation.None, MinorPlanIntent.WaitForOutcome);
    var houseContext = context with { State = State(18, 20) };
    Equal(true, CompactGamePlanAdapter.Adapt(waitForHouse, houseContext, PlanUpdateScope.Minor, now).Success);
}

static void VlmPresetsAreValidated()
{
    Equal("legacy-3-1024-v1", VlmPipelinePresetCatalog.Legacy.Id);
    Equal(640, VlmPipelinePresetCatalog.Get("event-panel-640-v1").ImageMaxTokens);
    var failed = false;
    try { _ = VlmPipelinePresetCatalog.Get("event-panel-custom"); }
    catch (InvalidDataException) { failed = true; }
    Equal(true, failed);
}

static void BattlefieldRoiMapsExactly()
{
    var profile = HudProfileLoader.Load(Path.Combine(RepositoryRoot(), "config", "hud", "aoe2de-zh-tw-2560x1440-50.json"));
    Equal(new PixelRect(0, 64, 2560, 887), profile.BattlefieldRegion!.Value.ToPixels(2560, 1440));
    Equal(new PixelRect(0, 950, 1204, 490), profile.CommandPanelRegion!.Value.ToPixels(2560, 1440));
    Equal(new PixelRect(2062, 971, 482, 457), profile.MinimapRegion!.Value.ToPixels(2560, 1440));
}

static void BattlefieldCompositionPreservesAspectRatio()
{
    var root = RepositoryRoot();
    var profile = HudProfileLoader.Load(Path.Combine(root, "config", "hud", "aoe2de-zh-tw-2560x1440-50.json"));
    var source = BgraImageLoader.Load(Path.Combine(root, "doc", "Snipaste_2026-08-09_16-29-15.jpg"));
    var result = VisualPromptImageEncoder.Compose(source.Pixels, source.Width, source.Height,
        VlmPipelinePresetCatalog.Get("event-panel-edge1280-v1"), profile.BattlefieldRegion!.Value,
        profile.CommandPanelRegion!.Value, profile.MinimapRegion!.Value, includePanel: false, []);
    EqualSequence(["battlefield", "minimap"], result.Images.Select(image => image.Name).ToArray());
    Equal(1280, result.Images[0].Width);
    Equal(444, result.Images[0].Height);
    Equal(482, result.Images[1].Width);
    Equal(457, result.Images[1].Height);
}

static void GoldenRoiContentStaysPerceptuallyStable()
{
    var root = RepositoryRoot();
    var profile = HudProfileLoader.Load(Path.Combine(root, "config", "hud", "aoe2de-zh-tw-2560x1440-50.json"));
    var source = BgraImageLoader.Load(Path.Combine(root, "doc", "Snipaste_2026-08-09_16-29-15.jpg"));
    var result = VisualPromptImageEncoder.Compose(source.Pixels, source.Width, source.Height,
        VlmPipelinePresetCatalog.Get("battlefield-3-1024-v1"), profile.BattlefieldRegion!.Value,
        profile.CommandPanelRegion!.Value, profile.MinimapRegion!.Value, includePanel: true, ["golden"]);
    var expected = new Dictionary<string, ulong>
    {
        ["battlefield"] = 0x41A6BCF9C3DB0E24,
        ["command_panel"] = 0x74ECCAA73CA4C25A,
        ["minimap"] = 0x53B8A842FF472C3A,
    };
    foreach (var image in result.Images)
    {
        using var decoded = Cv2.ImDecode(image.Data, ImreadModes.Color);
        var actual = PanelHashTracker.ComputePerceptualHash(decoded);
        var distance = PanelHashTracker.HammingDistance(expected[image.Name], actual);
        if (distance > 2) throw new InvalidOperationException($"{image.Name} golden pHash distance {distance} exceeds 2.");
    }
}

static void PanelHashSeparatesEvidence()
{
    var tracker = new PanelHashTracker(10, 2, TimeSpan.FromMilliseconds(750), 2);
    var start = DateTimeOffset.UnixEpoch;
    tracker.ObserveHash(0, start);
    tracker.ObserveHash(0, start.AddMilliseconds(800));
    Equal(true, tracker.Snapshot.PanelDirty);
    tracker.MarkAttempted(0, start.AddMilliseconds(810));
    Equal(true, tracker.Snapshot.PanelDirty);
    tracker.MarkAccepted(0, start.AddMilliseconds(900));
    Equal(false, tracker.Snapshot.PanelDirty);

    tracker.ObserveHash(0x3ff, start.AddMilliseconds(1000));
    tracker.ObserveHash(0x3ff, start.AddMilliseconds(1800));
    Equal(true, tracker.Snapshot.PanelDirty);
    tracker.MarkAccepted(0, start.AddMilliseconds(1900));
    Equal(true, tracker.Snapshot.PanelDirty);
}

static void RejectedPanelRequestDoesNotConsumeEvidence()
{
    var root = RepositoryRoot();
    var profile = HudProfileLoader.Load(Path.Combine(root, "config", "hud", "aoe2de-zh-tw-2560x1440-50.json"));
    var preset = VlmPipelinePresetCatalog.Get("event-panel-640-v1");
    var now = DateTimeOffset.UnixEpoch.AddSeconds(1);
    var composer = new VisualPromptComposer(preset, profile, () => now);
    composer.ObservePanelHash(0, DateTimeOffset.UnixEpoch);
    composer.ObservePanelHash(0, DateTimeOffset.UnixEpoch.AddMilliseconds(800));
    var pixels = BlankFrame();
    var first = composer.Compose(pixels, 2560, 1440,
        new VisualRequestContext(PlanUpdateScope.Major, [], now), "test", null, null);
    Equal(true, first.Observation.Images.Any(image => image.Name == "command_panel"));
    first.Complete(false);
    Equal<ulong?>(null, composer.PanelState.LastAcceptedPanelHash);

    now = now.AddMilliseconds(100);
    var retry = composer.Compose(pixels, 2560, 1440,
        new VisualRequestContext(PlanUpdateScope.Minor, [], now), "test", null, null);
    EqualSequence(["bootstrap", "dirty"], retry.Observation.Telemetry!.PanelInclusionReasons);
    retry.Complete(true);
    Equal<ulong?>(0, composer.PanelState.LastAcceptedPanelHash);
}

static void VisualEncodingIsLazy()
{
    var planner = new RecordingPlanner(Plan);
    using var engine = new StrategyEngine(planner);
    var now = DateTimeOffset.UnixEpoch;
    var state = State(17, 20);
    var history = new GameHistory();
    history.Add(state, now);
    var calls = 0;
    var lease = new TrackingVisualLease();
    _ = engine.UpdateAsync(state, history, null, now, CancellationToken.None,
        visualFactory: _ => { calls++; return lease; }).Result;
    Equal(1, calls);
    _ = engine.UpdateAsync(state, history, null, now.AddMilliseconds(1), CancellationToken.None,
        visualFactory: _ => { calls++; return new TrackingVisualLease(); }).Result;
    Equal(1, calls);
    Equal(true, lease.Accepted);
}

static void VisualCompositionFailureKeepsRequestPending()
{
    var planner = new RecordingPlanner(Plan);
    using var engine = new StrategyEngine(planner);
    var now = DateTimeOffset.UnixEpoch;
    var state = State(17, 20);
    var history = new GameHistory();
    history.Add(state, now);
    var failed = false;
    try
    {
        _ = engine.UpdateAsync(state, history, null, now, CancellationToken.None,
            visualFactory: _ => throw new InvalidDataException("encode failed")).Result;
    }
    catch (InvalidDataException) { failed = true; }
    Equal(true, failed);
    _ = engine.UpdateAsync(state, history, null, now.AddMilliseconds(1), CancellationToken.None,
        visualFactory: _ => new TrackingVisualLease()).Result;
    Equal(1, planner.Contexts.Count);
}

static void ScreenshotManifestOcrRemainsExact()
{
    var report = VisionBenchmarkRunner.Run(Path.Combine(RepositoryRoot(), "testdata", "screenshots", "manifest.json"));
    Equal(true, report.Samples.All(sample => sample.FrameExact));
}

/// <summary>
/// M1：仲裁器必須在實體輸入後立即讓出，並在各自的靜默期（鍵盤 1500ms／滑鼠 3000ms）
/// 結束後才接手；先滑鼠後鍵盤時取較晚的截止時間，不得被後來的短倒數縮短。
/// </summary>
static void ArbitratorYieldsOnHumanInputAndResumesAfterSilence()
{
    var time = new FakeTimeProvider(DateTimeOffset.UnixEpoch);
    var arbitrator = new CoPilotArbitrator(
        new CoPilotArbitratorOptions(KeyboardResumeDelayMs: 1500, MouseResumeDelayMs: 3000, MouseInterruptDeadzonePx: 15),
        time);
    var aborts = 0;
    arbitrator.AbortRequested += _ => aborts++;

    arbitrator.Arm("test");
    Equal(CoPilotState.ArmedIdle, arbitrator.State);
    Equal(CoPilotState.Active, arbitrator.Refresh(true).State);

    // 鍵盤：立即讓出並觸發中止。
    arbitrator.NotifyHumanInput(HumanInputKind.Keyboard);
    Equal(CoPilotState.Yielded, arbitrator.State);
    Equal(1, aborts);

    time.Advance(TimeSpan.FromMilliseconds(1499));
    Equal(CoPilotState.Yielded, arbitrator.Refresh(true).State);
    time.Advance(TimeSpan.FromMilliseconds(1));
    Equal(CoPilotState.Active, arbitrator.Refresh(true).State);

    // 滑鼠：先建立基準點；14px 在死區內不觸發，15px 才觸發。
    arbitrator.NotifyHumanInput(HumanInputKind.MouseMove, 100, 100);
    Equal(CoPilotState.Active, arbitrator.State);
    arbitrator.NotifyHumanInput(HumanInputKind.MouseMove, 114, 100);
    Equal(CoPilotState.Active, arbitrator.State);
    arbitrator.NotifyHumanInput(HumanInputKind.MouseMove, 115, 100);
    Equal(CoPilotState.Yielded, arbitrator.State);
    Equal(2, aborts);

    time.Advance(TimeSpan.FromMilliseconds(2999));
    Equal(CoPilotState.Yielded, arbitrator.Refresh(true).State);
    time.Advance(TimeSpan.FromMilliseconds(1));
    Equal(CoPilotState.Active, arbitrator.Refresh(true).State);

    // Max-Deadline：滑鼠（3000ms）後又按鍵盤（1500ms），截止時間不得提前。
    arbitrator.NotifyHumanInput(HumanInputKind.MouseMove, 200, 100);
    Equal(CoPilotState.Yielded, arbitrator.State);
    time.Advance(TimeSpan.FromMilliseconds(1000));
    arbitrator.NotifyHumanInput(HumanInputKind.Keyboard);
    var snapshot = arbitrator.Refresh(true);
    Equal(CoPilotState.Yielded, snapshot.State);
    Equal(true, Math.Abs((snapshot.ResumeRemaining?.TotalMilliseconds ?? 0) - 2000) < 1);

    time.Advance(TimeSpan.FromMilliseconds(1500));
    Equal(CoPilotState.Yielded, arbitrator.Refresh(true).State);
    time.Advance(TimeSpan.FromMilliseconds(500));
    Equal(CoPilotState.Active, arbitrator.Refresh(true).State);
}

/// <summary>M1：HardStopped 永不自動恢復，只有 <c>Arm()</c> 能解除。</summary>
static void ArbitratorHardStopNeverAutoResumes()
{
    var time = new FakeTimeProvider(DateTimeOffset.UnixEpoch);
    var arbitrator = new CoPilotArbitrator(new CoPilotArbitratorOptions(), time);

    arbitrator.Arm("test");
    Equal(CoPilotState.Active, arbitrator.Refresh(true).State);
    arbitrator.HardStop("使用者按下停止");
    Equal(CoPilotState.HardStopped, arbitrator.State);

    time.Advance(TimeSpan.FromSeconds(60));
    Equal(CoPilotState.HardStopped, arbitrator.Refresh(true).State);
    Equal(CoPilotState.HardStopped, arbitrator.Refresh(false).State);

    // 讓出狀態下硬停止也一樣不會自動恢復。
    arbitrator.Arm("test");
    Equal(CoPilotState.Active, arbitrator.Refresh(true).State);
    arbitrator.NotifyHumanInput(HumanInputKind.Keyboard);
    Equal(CoPilotState.Yielded, arbitrator.State);
    arbitrator.HardStop("使用者按下停止");
    time.Advance(TimeSpan.FromSeconds(60));
    Equal(CoPilotState.HardStopped, arbitrator.Refresh(true).State);

    // 只有 Arm() 可以解除。
    arbitrator.Arm("使用者重新啟動");
    Equal(CoPilotState.ArmedIdle, arbitrator.State);
    Equal(CoPilotState.Active, arbitrator.Refresh(true).State);
}

/// <summary>M2：資源錨點可落地存檔並讀回，且小地圖內外的螢幕點換算正確。</summary>
static void ResourceTargetProviderPersistsAndConvertsMinimapPoints()
{
    var directory = Path.Combine(Path.GetTempPath(), "agepilot-tests-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(directory);
    var path = Path.Combine(directory, "resource-anchors.json");
    try
    {
        var provider = new UserAnchoredMinimapTargetProvider(path);
        var now = DateTimeOffset.UnixEpoch;
        provider.SetUserAnchor(TrackedResource.Food, 0.30, 0.40, now);
        provider.SetUserAnchor(TrackedResource.Wood, 0.50, 0.60, now);
        provider.SetUserAnchor(TrackedResource.Gold, 0.70, 0.80, now);

        var reloaded = new UserAnchoredMinimapTargetProvider(path);
        Equal(true, reloaded.TryGetTarget(TrackedResource.Food, out var food));
        Equal(true, Math.Abs(food.MinimapNormalizedX - 0.30) < 1e-6);
        Equal(true, Math.Abs(food.MinimapNormalizedY - 0.40) < 1e-6);
        Equal(true, reloaded.TryGetTarget(TrackedResource.Wood, out var wood));
        Equal(true, Math.Abs(wood.MinimapNormalizedY - 0.60) < 1e-6);
        Equal(true, reloaded.TryGetTarget(TrackedResource.Gold, out var gold));
        Equal(true, Math.Abs(gold.MinimapNormalizedX - 0.70) < 1e-6);
        Equal(false, reloaded.TryGetTarget(TrackedResource.Stone, out _));

        // 小地圖內的螢幕點可換算成「小地圖內」的正規化座標。
        var inside = UserAnchoredMinimapTargetProvider.TryConvertScreenPointToMinimapNormalized(
            2200, 1100, 0, 0, 2560, 1440, 0.8, 0.67, 0.2, 0.33, out var normalizedX, out var normalizedY);
        Equal(true, inside);
        Equal(true, Math.Abs(normalizedX - 0.296875) < 1e-6);
        Equal(true, Math.Abs(normalizedY - (135.2 / 475.2)) < 1e-6);

        // 小地圖外的點必須被拒絕。
        Equal(false, UserAnchoredMinimapTargetProvider.TryConvertScreenPointToMinimapNormalized(
            100, 100, 0, 0, 2560, 1440, 0.8, 0.67, 0.2, 0.33, out _, out _));
    }
    finally
    {
        if (Directory.Exists(directory)) Directory.Delete(directory, true);
    }
}

/// <summary>M2：綠框可建、紅框與灰階不可建。</summary>
static void BuildFootprintScannerSelectsGreenAndRejectsRed()
{
    const int width = 400;
    const int height = 300;
    var pixels = new byte[width * height * 4];
    for (var index = 0; index < pixels.Length; index += 4)
    {
        pixels[index] = 100;
        pixels[index + 1] = 100;
        pixels[index + 2] = 100;
        pixels[index + 3] = 255;
    }

    // 綠框區（0.25, 0.25 中心）與紅色阻擋區（0.75, 0.75 中心）。
    FillRect(pixels, width, height, 68, 51, 64, 48, blue: 40, green: 200, red: 40);
    FillRect(pixels, width, height, 268, 201, 64, 48, blue: 40, green: 40, red: 200);

    var green = BuildFootprintScanner.EvaluatePoint(pixels, width, height, 0.25, 0.25);
    Equal(true, green.IsValid);
    Equal(true, green.GreenRatio >= 0.08);
    Equal(true, green.RedRatio <= 0.025);

    var red = BuildFootprintScanner.EvaluatePoint(pixels, width, height, 0.75, 0.75);
    Equal(false, red.IsValid);
    Equal(true, red.RedRatio > 0.5);

    var gray = BuildFootprintScanner.EvaluatePoint(pixels, width, height, 0.50, 0.05);
    Equal(false, gray.IsValid);
    Equal(0.0, gray.GreenRatio);
}

/// <summary>M2：選取面板沒變時不得進入後續命令；變了才繼續。</summary>
static void SelectionPanelDiffDetectsSelectionChange()
{
    const int width = 200;
    const int height = 100;
    var before = new byte[width * height * 4];
    var after = new byte[before.Length];
    var panel = new PixelRect(0, 0, 100, 50);

    Equal(0.0, SelectionPanelDiff.ComputeMeanAbsoluteDiff(before, after, width, height, panel));
    Equal(false, SelectionPanelDiff.HasSelectionChanged(before, after, width, height, panel));

    // 模擬「選取閒置村民」後命令面板變成淺色。
    for (var y = 0; y < panel.Height; y++)
    for (var x = 0; x < panel.Width; x++)
    {
        var offset = (y * width + x) * 4;
        after[offset] = 255;
        after[offset + 1] = 255;
        after[offset + 2] = 255;
        after[offset + 3] = 255;
    }

    var diff = SelectionPanelDiff.ComputeMeanAbsoluteDiff(before, after, width, height, panel);
    Equal(true, diff >= SelectionPanelDiff.DefaultChangeThreshold);
    Equal(true, SelectionPanelDiff.HasSelectionChanged(before, after, width, height, panel));
}

/// <summary>
/// M3：人口吃緊時先建屋、空間足夠時生產村民；自動升時代必須由使用者明確開啟；
/// 採集派遣只在使用者標記過錨點時才會發生。
/// </summary>
static void RuntimeMaintenancePrioritizesHouseAndRespectsAgeUpFlag()
{
    var planner = new RuntimeMaintenancePlanner();
    var now = DateTimeOffset.UnixEpoch;
    var settings = new AppSettings { EnableAutoAgeUp = false, TargetAge = GameAge.Castle };

    // 1) 人口剩餘空間 <= 2：先建房屋，否則畫面會卡在人口已滿。
    var pressure = planner.SelectNext(MaintenanceState(8, 10, 200), [], settings, null, now);
    Equal(GameActionKind.BuildHouse, pressure!.Kind);

    // 2) 空間足夠：維持城鎮中心生產。
    var roomy = planner.SelectNext(MaintenanceState(5, 20, 200), [], settings, null, now);
    Equal(GameActionKind.QueueVillager, roomy!.Kind);

    // 兩個村民在途時，生產規則讓路，避免規則順序吃掉升時代判斷。
    var busy = new[]
    {
        PendingTask("villager-1", GameActionKind.QueueVillager),
        PendingTask("villager-2", GameActionKind.QueueVillager),
    };

    // 3) EnableAutoAgeUp = false：不得產出 AdvanceAge，也沒有錨點時不得產出 Gather*。
    var withoutAgeUp = planner.SelectNext(MaintenanceState(5, 20, 600), busy, settings, null, now);
    Equal<MaintenanceDecision?>(null, withoutAgeUp);

    // 4) EnableAutoAgeUp = true 且食物足夠：產出 AdvanceAge。
    var ageUpSettings = new AppSettings { EnableAutoAgeUp = true, TargetAge = GameAge.Castle };
    var ageUp = planner.SelectNext(MaintenanceState(5, 20, 600), busy, ageUpSettings, null, now);
    Equal(GameActionKind.AdvanceAge, ageUp!.Kind);

    // 5) 有錨點時依缺口產出採集動作。
    var provider = new UserAnchoredMinimapTargetProvider();
    provider.SetUserAnchor(TrackedResource.Food, 0.30, 0.30, now);
    provider.SetUserAnchor(TrackedResource.Wood, 0.60, 0.30, now);
    provider.SetUserAnchor(TrackedResource.Gold, 0.80, 0.60, now);

    var gatherFood = planner.SelectNext(MaintenanceState(5, 20, 100, wood: 500, gold: 500), busy, settings, provider, now);
    Equal(GameActionKind.GatherFood, gatherFood!.Kind);

    var gatherWood = planner.SelectNext(MaintenanceState(5, 20, 600, wood: 50, gold: 500), busy, settings, provider, now);
    Equal(GameActionKind.GatherWood, gatherWood!.Kind);

    var gatherGold = planner.SelectNext(
        MaintenanceState(5, 20, 600, wood: 500, gold: 50, age: GameAge.Feudal), busy, settings, provider, now);
    Equal(GameActionKind.GatherGold, gatherGold!.Kind);
}

/// <summary>M3：採集程序為「選閒置村民 → 等待 → 小地圖右鍵」，升時代受開關管制。</summary>
static void GameActionRegistryBuildsGatherAndAdvanceAge()
{
    var bindings = new GameHotKeyBindings
    {
        Id = "test",
        Verified = true,
        Keys = new()
        {
            ["selectTownCenter"] = "H", ["queueVillager"] = "Q", ["selectIdleVillager"] = ".",
            ["openEconomicBuildings"] = "Q", ["buildHouse"] = "Q", ["advanceAge"] = "E",
        },
    };
    var now = DateTimeOffset.UnixEpoch;
    var provider = new UserAnchoredMinimapTargetProvider();
    provider.SetUserAnchor(TrackedResource.Food, 0.40, 0.60, now);

    var built = GameActionRegistry.TryBuild(GameActionKind.GatherFood, null, bindings,
        out var gather, out _, null, provider, allowAutoAgeUp: false);
    Equal(true, built);
    Equal(3, gather.Steps.Count);
    Equal(ProcedureStepKind.GameKey, gather.Steps[0].Kind);
    Equal(ProcedureStepKind.Delay, gather.Steps[1].Kind);
    Equal(180, gather.Steps[1].DelayMs);
    Equal(ProcedureStepKind.MinimapRightClick, gather.Steps[2].Kind);
    Equal(0.40, gather.Steps[2].X);
    Equal(0.60, gather.Steps[2].Y);

    // 沒有錨點就 fail closed：亂點小地圖比不動作更糟。
    var blocked = GameActionRegistry.TryBuild(GameActionKind.GatherFood, null, bindings,
        out _, out var blockedReason, null, new UserAnchoredMinimapTargetProvider(), allowAutoAgeUp: false);
    Equal(false, blocked);
    Equal(true, blockedReason.Contains("錨點"));

    // 升時代：allowAutoAgeUp = false 直接阻擋。
    var state = MaintenanceState(5, 20, 600);
    var disabled = GameActionRegistry.TryBuild(GameActionKind.AdvanceAge, state, bindings,
        out _, out var disabledReason, null, null, allowAutoAgeUp: false);
    Equal(false, disabled);
    Equal(true, disabledReason.Contains("自動升級時代已停用"));

    var enabled = GameActionRegistry.TryBuild(GameActionKind.AdvanceAge, state, bindings,
        out var ageUp, out _, null, null, allowAutoAgeUp: true);
    Equal(true, enabled);
    Equal(GameActionKind.AdvanceAge, ageUp.Kind);
}

/// <summary>M6：1920×1080 設定檔可載入、驗證通過，且與 1440p 校準值等比例一致。</summary>
static void HudProfile1080pLoadsAndValidatesCleanly()
{
    var root = RepositoryRoot();
    var profile = HudProfileLoader.Load(Path.Combine(root, "config", "hud", "aoe2de-zh-tw-1920x1080-50.json"));
    profile.Validate();

    Equal("aoe2de-zh-tw-1920x1080-50", profile.Id);
    Equal(1920, profile.CalibrationWidth);
    Equal(1080, profile.CalibrationHeight);
    Equal(50, profile.HudScalePercent);
    Equal(3, profile.CommandGridRows);
    Equal(5, profile.CommandGridColumns);
    Equal(true, profile.Name?.Contains("1920x1080") == true);
    Equal(true, profile.AgeRegion is not null);
    Equal(true, profile.PauseMenuRegion is not null);
    Equal(true, profile.MinimapRegion is not null);
    Equal(true, profile.CommandPanelRegion is not null);
    Equal(true, profile.BattlefieldRegion is not null);
    Equal(true, profile.CommandGridRegion is not null);
    Equal(true, profile.IdleVillagerRegion is null);
    Equal(true, profile.GlobalQueueRegion is null);

    var reference = HudProfileLoader.Load(Path.Combine(root, "config", "hud", "aoe2de-zh-tw-2560x1440-50.json"));
    Equal(reference.BattlefieldRegion!.Value.X, profile.BattlefieldRegion!.Value.X);
    Equal(reference.BattlefieldRegion!.Value.Y, profile.BattlefieldRegion!.Value.Y);
    Equal(reference.MinimapRegion!.Value.Width, profile.MinimapRegion!.Value.Width);
    Equal(reference.CommandPanelRegion!.Value.Height, profile.CommandPanelRegion!.Value.Height);
}

static void FillRect(byte[] pixels, int width, int height, int left, int top, int rectWidth, int rectHeight,
    byte blue, byte green, byte red)
{
    for (var y = top; y < top + rectHeight && y < height; y++)
    for (var x = left; x < left + rectWidth && x < width; x++)
    {
        var offset = (y * width + x) * 4;
        pixels[offset] = blue;
        pixels[offset + 1] = green;
        pixels[offset + 2] = red;
        pixels[offset + 3] = 255;
    }
}

static GameState MaintenanceState(int population, int cap, int food, int wood = 200, int gold = 100,
    GameAge age = GameAge.Dark) => new()
{
    Age = age,
    Food = Confirmed(food), Wood = Confirmed(wood), Gold = Confirmed(gold), Stone = Confirmed(200),
    Population = Confirmed(population), PopulationCap = Confirmed(cap),
};

static PendingGameTask PendingTask(string id, GameActionKind kind) => new(
    id, kind, PendingTaskState.Issued, DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch.AddSeconds(30),
    "test", "test");

static AdaptiveHudOcrAnalyzer Analyzer(IFrameOcrEngine engine) => new(engine,
    HudProfileLoader.Load(Path.Combine(RepositoryRoot(), "config", "hud", "aoe2de-zh-tw-2560x1440-50.json")));

static byte[] BlankFrame() => new byte[2560 * 1440 * 4];

static OcrResult[] FullFramePopulation(OcrResult population) =>
[
    new("200", 200, 0.99), new("200", 200, 0.99), new("100", 100, 0.99), new("200", 200, 0.99),
    population, new("黑暗時代", null, 0.99), new("", null, 0),
];

static HudOcrResult RawPopulation(string text, double confidence)
{
    var parsed = PopulationTextParser.Parse(text);
    var fields = new Dictionary<HudField, OcrResult>
    {
        [HudField.Wood] = new("200", 200, 0.99), [HudField.Food] = new("200", 200, 0.99),
        [HudField.Gold] = new("100", 100, 0.99), [HudField.Stone] = new("200", 200, 0.99),
        [HudField.Population] = new(text, null, confidence),
    };
    return new(fields, parsed);
}

static GameState State(int? population, int? cap) => new()
{
    Age = GameAge.Dark,
    Food = Confirmed(200), Wood = Confirmed(200), Gold = Confirmed(100), Stone = Confirmed(200),
    Population = population is { } current ? Confirmed(current) : ObservedValue<int>.Unavailable(DateTimeOffset.UnixEpoch),
    PopulationCap = cap is { } maximum ? Confirmed(maximum) : ObservedValue<int>.Unavailable(DateTimeOffset.UnixEpoch),
};

static ObservedValue<int> Confirmed(int value) =>
    new(value, 0.99, DateTimeOffset.UnixEpoch, ObservationStatus.Confirmed);

static GameHotKeyBindings Bindings() => new()
{
    Id = "test", Verified = true,
    Keys = new()
    {
        ["selectTownCenter"] = "H", ["queueVillager"] = "Q", ["selectIdleVillager"] = ".",
        ["openEconomicBuildings"] = "Q", ["buildHouse"] = "Q",
    },
};

static string RepositoryRoot()
{
    var directory = new DirectoryInfo(AppContext.BaseDirectory);
    while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "AgePilot.sln"))) directory = directory.Parent;
    return directory?.FullName ?? throw new InvalidOperationException("Repository root not found.");
}

static GamePlan Plan(DateTimeOffset now) => new(
    Guid.NewGuid().ToString("N"), now, now.AddMinutes(1), "test", "test", "test", 0.9,
    VisualDecision: new VisualPlayerDecision("test", "test", "test", new GameAction(GameActionKind.Wait), "none", 500, 0.9),
    MajorDecision: new DecisionNode("major", DecisionLevel.Major, "test", "test", "test", "test", "test", DecisionStatus.Active),
    MediumDecision: new DecisionNode("medium", DecisionLevel.Medium, "test", "test", "test", "test", "test", DecisionStatus.Active),
    MinorDecision: new DecisionNode(Guid.NewGuid().ToString("N"), DecisionLevel.Minor, "test", "test", "test", "test", "test", DecisionStatus.Active));

static void Equal<T>(T expected, T actual)
{
    if (!EqualityComparer<T>.Default.Equals(expected, actual))
        throw new InvalidOperationException($"Expected '{expected}', got '{actual}'.");
}

static void EqualSequence<T>(IReadOnlyList<T> expected, IReadOnlyList<T> actual)
{
    if (!expected.SequenceEqual(actual))
        throw new InvalidOperationException($"Expected [{string.Join(",", expected)}], got [{string.Join(",", actual)}].");
}

sealed class FrameSequenceEngine(IEnumerable<IReadOnlyList<OcrResult>> frames) : IFrameOcrEngine
{
    private readonly Queue<IReadOnlyList<OcrResult>> _frames = new(frames);
    public IReadOnlyList<OcrResult> RecognizeFrame(ReadOnlyMemory<byte> bgraPixels, int frameWidth, int frameHeight,
        IReadOnlyList<PixelRect> regions)
    {
        var result = _frames.Dequeue();
        if (result.Count != regions.Count) throw new InvalidOperationException($"Fake OCR expected {result.Count} regions, got {regions.Count}.");
        return result;
    }
}

sealed class RefiningFrameEngine : IFrameOcrEngine, IPopulationOcrEngine
{
    public int RefinementCount { get; private set; }

    public IReadOnlyList<OcrResult> RecognizeFrame(ReadOnlyMemory<byte> bgraPixels, int frameWidth, int frameHeight,
        IReadOnlyList<PixelRect> regions) => FullFramePopulation(new("515", null, 0.97));

    public OcrResult RefinePopulation(ReadOnlyMemory<byte> bgraPixels, int frameWidth, int frameHeight,
        PixelRect region, OcrResult baseline)
    {
        RefinementCount++;
        return new("5/5", null, 0.8);
    }

    private static OcrResult[] FullFramePopulation(OcrResult population) =>
    [
        new("200", 200, 0.99), new("200", 200, 0.99), new("100", 100, 0.99), new("200", 200, 0.99),
        population, new("Dark Age", null, 0.99), new("", null, 0),
    ];
}

sealed class RecordingPlanner(Func<DateTimeOffset, GamePlan> planFactory) : IStrategicPlanner
{
    public List<SituationContext> Contexts { get; } = [];
    public Task<PlanningResult> PlanAsync(SituationContext context, CancellationToken cancellationToken)
    {
        Contexts.Add(context);
        return Task.FromResult(new PlanningResult(planFactory(context.CapturedAt), null));
    }
}

sealed class TrackingVisualLease : IVisualRequestLease
{
    public VisualObservation Observation { get; } = new(2560, 1440, [], "test", null, null);
    public bool? Accepted { get; private set; }
    public void Complete(bool accepted) => Accepted = accepted;
}

/// <summary>
/// 可手動推進的假時鐘。仲裁器的靜默倒數完全依賴 <see cref="TimeProvider"/>，
/// 用真實等待會讓測試變慢且不穩定；這裡直接控制時間推進。
/// </summary>
sealed class FakeTimeProvider(DateTimeOffset start) : TimeProvider
{
    private DateTimeOffset _now = start;

    public override DateTimeOffset GetUtcNow() => _now;

    public override long GetTimestamp() => _now.UtcTicks;

    public override long TimestampFrequency => TimeSpan.TicksPerSecond;

    public void Advance(TimeSpan delta) => _now += delta;
}
