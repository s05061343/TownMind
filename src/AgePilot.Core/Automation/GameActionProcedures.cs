using AgePilot.Core.Observations;

namespace AgePilot.Core.Automation;

public enum ProcedureStepKind
{
    /// <summary>對遊戲送出按鍵序列。</summary>
    GameKey,
    /// <summary>
    /// 點擊已校準的命令面板格位（HUD profile 的 CommandGridRegion）。
    /// Phase 1 沒有任何程序使用——實際鍵位顯示生產村民與升時代都有快捷鍵。
    /// 保留作為後備：若 Phase 2 遇到沒有快捷鍵的指令仍可走這條路徑。
    /// </summary>
    CommandGridClick,
    /// <summary>點擊相對遊戲視窗的固定 normalized 世界位置。</summary>
    WorldClick,
    /// <summary>等待遊戲完成 UI 轉場，例如選取後面板重繪。</summary>
    Delay,
    /// <summary>於小地圖正規化座標執行右鍵點擊（派遣採集）。</summary>
    MinimapRightClick,
}

public sealed record ProcedureStep(
    ProcedureStepKind Kind,
    IReadOnlyList<GameKeyChord>? Keys = null,
    int Row = 0,
    int Column = 0,
    int DelayMs = 0,
    double X = 0,
    double Y = 0,
    string? Label = null)
{
    /// <summary>
    /// 小地圖右鍵。座標是「小地圖內」的正規化值（0..1），由輸入層再依
    /// <c>HudProfile.MinimapRegion</c> 換算成整個視窗的座標。
    /// </summary>
    public static ProcedureStep MinimapRightClick(double minimapNormalizedX, double minimapNormalizedY, string label) =>
        new(ProcedureStepKind.MinimapRightClick, Label: label, X: minimapNormalizedX, Y: minimapNormalizedY);
}

public sealed record GameActionProcedure(
    GameActionKind Kind,
    IReadOnlyList<ProcedureStep> Steps,
    Postcondition Post,
    TimeSpan Timeout,
    string Description,
    IReadOnlyList<ResourceCost> Costs,
    ActionDispatchPolicy DispatchPolicy = ActionDispatchPolicy.ReturnAfterCommandAccepted,
    Postcondition? CompletionPost = null,
    TimeSpan? CompletionTimeout = null);

/// <summary>
/// 具名動作 → 寫死程序的對應表（ADR 0015）。
///
/// 這不是第二個策略來源：註冊表沒有任何自主決策權，只在 LLM 或 Runtime Maintenance 選定
/// <see cref="GameActionKind"/> 後回答「怎麼做」。任何綁定缺失、成本不足或尚未實作的動作
/// 都必須 fail closed，絕不可送出半套序列。
/// </summary>
public static class GameActionRegistry
{
    private const int UiSettleMs = 180;
    private static readonly TimeSpan GatherTimeout = TimeSpan.FromSeconds(4);
    private static readonly TimeSpan AgeUpCompletionTimeout = TimeSpan.FromSeconds(180);

    private static readonly (double X, double Y)[] HousePlacementCandidates =
    [
        (0.58, 0.54), (0.42, 0.54), (0.58, 0.42),
        (0.42, 0.42), (0.50, 0.62), (0.50, 0.38),
    ];

    public static bool TryResolve(
        GameActionKind kind,
        GameHotKeyBindings bindings,
        GameState? state,
        GameAge? currentAge,
        out GameActionProcedure procedure,
        out string blockedReason,
        int housePlacementIndex = 0,
        IReadOnlyList<PendingGameTask>? pendingTasks = null) =>
        TryBuildCore(kind, bindings, state, housePlacementIndex, out procedure, out blockedReason,
            pendingTasks, resourceTargets: null, allowAutoAgeUp: false, overrideBuildPoint: null,
            currentAge: currentAge);

    /// <summary>
    /// ADR 0021 的建構入口：Runtime Maintenance 與 LLM 決策共用同一份程序。
    /// 預設關閉自動升級時代與資源錨點派遣，因此舊呼叫端行為不變。
    /// </summary>
    public static bool TryBuild(
        GameActionKind kind,
        GameState? state,
        GameHotKeyBindings hotKeys,
        out GameActionProcedure procedure,
        out string status,
        IReadOnlyList<PendingGameTask>? pendingTasks = null,
        IResourceTargetProvider? resourceTargets = null,
        bool allowAutoAgeUp = false,
        (double X, double Y)? overrideBuildPoint = null) =>
        TryBuildCore(kind, hotKeys, state, 0, out procedure, out status,
            pendingTasks, resourceTargets, allowAutoAgeUp, overrideBuildPoint, state?.Age);

    private static bool TryBuildCore(
        GameActionKind kind,
        GameHotKeyBindings bindings,
        GameState? state,
        int housePlacementIndex,
        out GameActionProcedure procedure,
        out string blockedReason,
        IReadOnlyList<PendingGameTask>? pendingTasks,
        IResourceTargetProvider? resourceTargets,
        bool allowAutoAgeUp,
        (double X, double Y)? overrideBuildPoint,
        GameAge? currentAge)
    {
        procedure = null!;
        blockedReason = "";

        switch (kind)
        {
            case GameActionKind.Observe:
            case GameActionKind.Wait:
                procedure = new(kind, [], Postcondition.None, TimeSpan.FromSeconds(30),
                    kind == GameActionKind.Observe ? "重新觀察畫面" : "等待", [],
                    ActionDispatchPolicy.WaitForRecheck);
                return true;

            case GameActionKind.QueueVillager:
                if (state?.Population?.IsUsable != true || state.PopulationCap?.IsUsable != true)
                { blockedReason = "OCR 無法可靠讀取人口，不送出生產村民動作"; return false; }
                var remainingPopulation = ProjectedPopulationSpace(state, pendingTasks);
                if (remainingPopulation <= 2)
                { blockedReason = $"人口剩餘空間只有 {remainingPopulation}，必須先建造房屋"; return false; }
                return TryTownCenterKeyboard(kind, bindings, state, "queueVillager",
                    [new(TrackedResource.Food, 50)], "生產村民", out procedure, out blockedReason,
                    PostconditionKind.PopulationIncrease, TimeSpan.FromSeconds(45));

            case GameActionKind.AdvanceAge:
                return TryAdvanceAge(bindings, state, currentAge ?? state?.Age, allowAutoAgeUp,
                    out procedure, out blockedReason);

            case GameActionKind.BuildHouse:
                if (pendingTasks?.Any(task => task.Kind == GameActionKind.BuildHouse &&
                        task.State is PendingTaskState.Issued or PendingTaskState.Accepted) == true)
                { blockedReason = "已有房屋建造工作進行中，不重複派工"; return false; }
                return TryBuildHouse(bindings, state, housePlacementIndex, pendingTasks, overrideBuildPoint,
                    out procedure, out blockedReason);

            case GameActionKind.GatherFood:
                return TryGather(kind, TrackedResource.Food, bindings, resourceTargets, out procedure, out blockedReason);

            case GameActionKind.GatherWood:
                return TryGather(kind, TrackedResource.Wood, bindings, resourceTargets, out procedure, out blockedReason);

            case GameActionKind.GatherGold:
                return TryGather(kind, TrackedResource.Gold, bindings, resourceTargets, out procedure, out blockedReason);

            default:
                blockedReason = $"未知的動作：{kind}";
                return false;
        }
    }

    /// <summary>
    /// 派遣閒置村民到小地圖資源錨點。沒有錨點就 fail closed——亂點小地圖會把村民送到
    /// 未知地形，比不動作更糟。
    /// </summary>
    private static bool TryGather(
        GameActionKind kind,
        TrackedResource resource,
        GameHotKeyBindings bindings,
        IResourceTargetProvider? resourceTargets,
        out GameActionProcedure procedure,
        out string blockedReason)
    {
        procedure = null!;
        if (resourceTargets is null || !resourceTargets.TryGetTarget(resource, out var target))
        {
            blockedReason = $"尚未設定{Label(resource)}小地圖錨點（請按對應 Alt+1~4）";
            return false;
        }

        if (!bindings.TryGetKeys("selectIdleVillager", out var idle, out blockedReason)) return false;

        procedure = new(kind,
            [
                new(ProcedureStepKind.GameKey, Keys: idle),
                new(ProcedureStepKind.Delay, DelayMs: UiSettleMs),
                ProcedureStep.MinimapRightClick(target.MinimapNormalizedX, target.MinimapNormalizedY,
                    $"右鍵小地圖派遣採集{Label(resource)}"),
            ],
            Postcondition.None,
            GatherTimeout,
            $"派遣採集{Label(resource)}",
            []);
        return true;
    }

    /// <summary>自動升級時代：預設停用，只有使用者明確開啟 <c>EnableAutoAgeUp</c> 才放行。</summary>
    private static bool TryAdvanceAge(
        GameHotKeyBindings bindings,
        GameState? state,
        GameAge? currentAge,
        bool allowAutoAgeUp,
        out GameActionProcedure procedure,
        out string blockedReason)
    {
        procedure = null!;
        if (!allowAutoAgeUp)
        { blockedReason = "自動升級時代已停用（EnableAutoAgeUp=false）"; return false; }
        if (currentAge is not { } age || age == GameAge.Imperial)
        { blockedReason = "目前時代無需升級"; return false; }

        var costs = AdvanceAgeCosts(age);
        if (costs.Count == 0) { blockedReason = "目前時代無需升級"; return false; }
        return TryTownCenterKeyboard(GameActionKind.AdvanceAge, bindings, state, "advanceAge",
            costs, $"升級時代（{age}）", out procedure, out blockedReason,
            PostconditionKind.AgeAdvanced, AgeUpCompletionTimeout);
    }

    private static bool TryBuildHouse(
        GameHotKeyBindings bindings,
        GameState? state,
        int placementIndex,
        IReadOnlyList<PendingGameTask>? pendingTasks,
        (double X, double Y)? overrideBuildPoint,
        out GameActionProcedure procedure,
        out string blockedReason)
    {
        procedure = null!;
        if (!bindings.TryGetKeys("selectIdleVillager", out var idle, out blockedReason)) return false;
        if (!bindings.TryGetKeys("openEconomicBuildings", out var economic, out blockedReason)) return false;
        if (!bindings.TryGetKeys("buildHouse", out var house, out blockedReason)) return false;
        if (!HasAffordableResources(state, [new(TrackedResource.Wood, 25)], out blockedReason)) return false;
        if (state?.Population?.IsUsable != true || state.PopulationCap?.IsUsable != true)
        { blockedReason = "OCR 無法可靠讀取人口，不送出建造房屋動作"; return false; }
        var remaining = ProjectedPopulationSpace(state, pendingTasks);
        if (remaining > 2)
        { blockedReason = $"人口空間仍有 {remaining}，暫不建造房屋"; return false; }

        // 動態掃描到的綠框座標優先；沒有掃描結果時才回退到固定候選點。
        var (point, description) = overrideBuildPoint is { } dynamicPoint
            ? (dynamicPoint, "建造房屋（動態綠框）")
            : (HousePlacementCandidates[Math.Abs(placementIndex) % HousePlacementCandidates.Length],
                $"建造房屋（候選 {placementIndex % HousePlacementCandidates.Length + 1}）");

        procedure = new(GameActionKind.BuildHouse,
            [
                new(ProcedureStepKind.GameKey, Keys: idle),
                new(ProcedureStepKind.Delay, DelayMs: UiSettleMs),
                new(ProcedureStepKind.GameKey, Keys: economic),
                new(ProcedureStepKind.Delay, DelayMs: UiSettleMs),
                new(ProcedureStepKind.GameKey, Keys: house),
                new(ProcedureStepKind.Delay, DelayMs: UiSettleMs),
                new(ProcedureStepKind.WorldClick, X: point.X, Y: point.Y),
            ],
            new(PostconditionKind.ResourceSpent, TrackedResource.Wood, 25), TimeSpan.FromSeconds(2),
            description,
            [new(TrackedResource.Wood, 25)],
            ActionDispatchPolicy.ReturnAfterCommandAccepted,
            new(PostconditionKind.PopulationCapIncrease), TimeSpan.FromSeconds(90));
        blockedReason = "";
        return true;
    }

    /// <summary>
    /// 城鎮中心命令：先用快捷鍵選取城鎮中心，等面板重繪後再送出該命令的快捷鍵。
    /// 全程零滑鼠、零座標，也不依賴 CommandGridRegion 校準是否正確。
    ///
    /// 中間的 Delay 不可省略：AOE2 的命令鍵是上下文相關的（Q 在村民選中時是 Economic Buildings，
    /// 在城鎮中心選中時才是 Villager），面板尚未切換就送出命令會落到錯誤的上下文。
    /// </summary>
    private static bool TryTownCenterKeyboard(
        GameActionKind kind,
        GameHotKeyBindings bindings,
        GameState? state,
        string commandKeyName,
        IReadOnlyList<ResourceCost> costs,
        string description,
        out GameActionProcedure procedure,
        out string blockedReason,
        PostconditionKind? completionKind = null,
        TimeSpan? completionTimeout = null)
    {
        procedure = null!;
        if (!bindings.TryGetKeys("selectTownCenter", out var selectKeys, out blockedReason)) return false;
        if (!bindings.TryGetKeys(commandKeyName, out var commandKeys, out blockedReason)) return false;
        if (!HasAffordableResources(state, costs, out blockedReason)) return false;

        procedure = new(kind,
            [
                new(ProcedureStepKind.GameKey, Keys: selectKeys),
                new(ProcedureStepKind.Delay, DelayMs: UiSettleMs),
                new(ProcedureStepKind.GameKey, Keys: commandKeys),
            ],
            new(PostconditionKind.ResourceSpent, costs[0].Resource, costs[0].Amount),
            TimeSpan.FromSeconds(6),
            description,
            costs,
            ActionDispatchPolicy.ReturnAfterCommandAccepted,
            completionKind is { } postKind ? new Postcondition(postKind) : null,
            completionKind is null ? null : completionTimeout);
        blockedReason = "";
        return true;
    }

    public static IReadOnlyList<ResourceCost> AdvanceAgeCosts(GameAge current) => current switch
    {
        GameAge.Dark => [new(TrackedResource.Food, 500)],
        GameAge.Feudal => [new(TrackedResource.Food, 800), new(TrackedResource.Gold, 200)],
        GameAge.Castle => [new(TrackedResource.Food, 1000), new(TrackedResource.Gold, 800)],
        _ => [],
    };

    /// <summary>已接受但尚未出生的村民也占用未來人口空間，避免連續 enqueue 導致卡人口。</summary>
    public static int ProjectedPopulationSpace(GameState state, IReadOnlyList<PendingGameTask>? pendingTasks)
    {
        var current = state.Population?.Value.GetValueOrDefault() ?? 0;
        var cap = state.PopulationCap?.Value.GetValueOrDefault() ?? 0;
        var queuedVillagers = pendingTasks?.Count(task => task.Kind == GameActionKind.QueueVillager &&
            task.State is PendingTaskState.Issued or PendingTaskState.Accepted) ?? 0;
        return cap - current - queuedVillagers;
    }

    /// <summary>
    /// 成本檢查。OCR 讀不到資源時一律 fail closed——寧可不動作，也不要在資訊不足時送出輸入。
    /// </summary>
    private static bool HasAffordableResources(GameState? state, IReadOnlyList<ResourceCost> costs, out string blockedReason)
    {
        foreach (var cost in costs)
        {
            var observed = Select(state, cost.Resource);
            if (observed?.IsUsable != true)
            { blockedReason = $"OCR 無法可靠讀取{Label(cost.Resource)}，不送出動作"; return false; }
            if (observed.Value.GetValueOrDefault() < cost.Amount)
            { blockedReason = $"{Label(cost.Resource)}不足：需要 {cost.Amount}，目前 {observed.Value.GetValueOrDefault()}"; return false; }
        }
        blockedReason = "";
        return true;
    }

    public static ObservedValue<int>? Select(GameState? state, TrackedResource resource) => resource switch
    {
        TrackedResource.Food => state?.Food,
        TrackedResource.Wood => state?.Wood,
        TrackedResource.Gold => state?.Gold,
        TrackedResource.Stone => state?.Stone,
        _ => null,
    };

    public static string Label(TrackedResource resource) => resource switch
    {
        TrackedResource.Food => "食物",
        TrackedResource.Wood => "木材",
        TrackedResource.Gold => "黃金",
        TrackedResource.Stone => "石料",
        _ => resource.ToString(),
    };
}
