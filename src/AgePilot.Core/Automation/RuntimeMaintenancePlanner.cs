using AgePilot.Core.Configuration;

namespace AgePilot.Core.Automation;

public sealed record MaintenanceDecision(
    GameActionKind Kind,
    string Reason,
    string DeduplicationKey);

/// <summary>
/// ADR 0021 的 Runtime Maintenance：不依賴 LLM 的確定性經濟維護層。
///
/// 這裡只回答「下一個最該做的經濟動作是什麼」，優先序固定且可稽核：先防卡人口、
/// 再維持城鎮中心不停產、最後才派遣採集。任何讀值不可用（fail-closed 原則）就整體放棄，
/// 不以猜測值送出輸入。
/// </summary>
public sealed class RuntimeMaintenancePlanner
{
    private static readonly TimeSpan HouseCooldown = TimeSpan.FromMilliseconds(8000);
    private static readonly TimeSpan VillagerCooldown = TimeSpan.FromMilliseconds(3000);
    private static readonly TimeSpan AgeUpCooldown = TimeSpan.FromMilliseconds(15000);
    private static readonly TimeSpan GatherCooldown = TimeSpan.FromMilliseconds(5000);

    private const int HouseTriggerSpace = 2;
    private const int VillagerFoodCost = 50;
    private const int MaxPendingVillagers = 2;
    private const int PopulationCapCeiling = 200;
    private const int FoodDeficit = 150;
    private const int WoodDeficit = 100;
    private const int GoldDeficit = 200;

    public MaintenanceDecision? SelectNext(
        GameState? state,
        IReadOnlyList<PendingGameTask> pendingTasks,
        AppSettings settings,
        IResourceTargetProvider? resourceTargets,
        DateTimeOffset now,
        IReadOnlyDictionary<GameActionKind, DateTimeOffset>? lastDispatchedAt = null)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (state is null) return null;
        if (state.Population?.IsUsable != true || state.PopulationCap?.IsUsable != true) return null;

        var populationSpace = GameActionRegistry.ProjectedPopulationSpace(state, pendingTasks);

        // 規則 1：人口即將不足時建屋優先，任何其他動作都會讓畫面卡在「人口已滿」。
        if (populationSpace <= HouseTriggerSpace &&
            state.PopulationCap!.Value.GetValueOrDefault() < PopulationCapCeiling &&
            state.Wood?.IsUsable == true &&
            state.Wood.Value.GetValueOrDefault() >= 25 &&
            !HasPending(pendingTasks, GameActionKind.BuildHouse) &&
            CooldownElapsed(lastDispatchedAt, GameActionKind.BuildHouse, HouseCooldown, now))
        {
            return new(GameActionKind.BuildHouse,
                $"人口空間僅剩 {populationSpace}，優先建造房屋",
                "runtime.build_house");
        }

        // 規則 2：維持城鎮中心生產，但最多兩個在途村民，避免吃光升級食物。
        if (populationSpace > HouseTriggerSpace &&
            state.Food?.IsUsable == true &&
            state.Food.Value.GetValueOrDefault() >= VillagerFoodCost &&
            CountPending(pendingTasks, GameActionKind.QueueVillager) < MaxPendingVillagers &&
            CooldownElapsed(lastDispatchedAt, GameActionKind.QueueVillager, VillagerCooldown, now))
        {
            return new(GameActionKind.QueueVillager,
                "城鎮中心可生產且食物充足，補一名村民",
                "runtime.queue_villager");
        }

        // 規則 3：只有在使用者明確開啟才會自動升級時代。
        if (settings.EnableAutoAgeUp &&
            TrySelectAgeUp(state, settings, pendingTasks, lastDispatchedAt, now, out var ageUp))
        {
            return ageUp;
        }

        // 規則 4：以小地圖錨點派遣採集，補足缺口最大的資源。
        return SelectGather(state, resourceTargets, lastDispatchedAt, now);
    }

    private static bool TrySelectAgeUp(
        GameState state,
        AppSettings settings,
        IReadOnlyList<PendingGameTask> pendingTasks,
        IReadOnlyDictionary<GameActionKind, DateTimeOffset>? lastDispatchedAt,
        DateTimeOffset now,
        out MaintenanceDecision? decision)
    {
        decision = null;
        if (state.Age is not { } age) return false;
        if (age is not (GameAge.Dark or GameAge.Feudal or GameAge.Castle)) return false;
        if (age >= settings.TargetAge) return false;

        var costs = GameActionRegistry.AdvanceAgeCosts(age);
        if (costs.Count == 0) return false;
        foreach (var cost in costs)
        {
            var observed = GameActionRegistry.Select(state, cost.Resource);
            if (observed?.IsUsable != true || observed.Value.GetValueOrDefault() < cost.Amount) return false;
        }

        if (HasPending(pendingTasks, GameActionKind.AdvanceAge)) return false;
        if (!CooldownElapsed(lastDispatchedAt, GameActionKind.AdvanceAge, AgeUpCooldown, now)) return false;

        decision = new(GameActionKind.AdvanceAge,
            $"{GameActionRegistry.Label(TrackedResource.Food)}與黃金充足，升級 {(GameAge)((int)age + 1)} 時代",
            "runtime.advance_age");
        return true;
    }

    private static MaintenanceDecision? SelectGather(
        GameState state,
        IResourceTargetProvider? resourceTargets,
        IReadOnlyDictionary<GameActionKind, DateTimeOffset>? lastDispatchedAt,
        DateTimeOffset now)
    {
        if (resourceTargets is null) return null;
        if (resourceTargets.GetAllTargets().Count == 0) return null;
        if (!GatherCooldownElapsed(lastDispatchedAt, now)) return null;

        if (HasAnchor(resourceTargets, TrackedResource.Food) &&
            Deficit(state, TrackedResource.Food, FoodDeficit) is { } food)
            return Gather(TrackedResource.Food, food, FoodDeficit);

        if (HasAnchor(resourceTargets, TrackedResource.Wood) &&
            Deficit(state, TrackedResource.Wood, WoodDeficit) is { } wood)
            return Gather(TrackedResource.Wood, wood, WoodDeficit);

        if (state.Age >= GameAge.Feudal &&
            HasAnchor(resourceTargets, TrackedResource.Gold) &&
            Deficit(state, TrackedResource.Gold, GoldDeficit) is { } gold)
            return Gather(TrackedResource.Gold, gold, GoldDeficit);

        // 沒有明確缺口時，改派到已設定錨點中存量最低的資源。
        TrackedResource? lowestResource = null;
        var lowestValue = int.MaxValue;
        foreach (var resource in new[] { TrackedResource.Food, TrackedResource.Wood, TrackedResource.Gold })
        {
            if (!HasAnchor(resourceTargets, resource)) continue;
            var observed = GameActionRegistry.Select(state, resource);
            if (observed?.IsUsable != true) continue;
            var value = observed.Value.GetValueOrDefault();
            if (value >= lowestValue) continue;
            lowestValue = value;
            lowestResource = resource;
        }

        return lowestResource is { } choice ? Gather(choice, lowestValue, requested: null) : null;
    }

    private static MaintenanceDecision Gather(TrackedResource resource, int current, int? requested)
    {
        var reason = requested is { } threshold
            ? $"{GameActionRegistry.Label(resource)}存量 {current} 低於 {threshold}，派遣採集"
            : $"{GameActionRegistry.Label(resource)}存量最低（{current}），派遣採集";
        return new(resource switch
        {
            TrackedResource.Food => GameActionKind.GatherFood,
            TrackedResource.Wood => GameActionKind.GatherWood,
            _ => GameActionKind.GatherGold,
        }, reason, $"runtime.gather_{resource.ToString().ToLowerInvariant()}");
    }

    private static bool HasAnchor(IResourceTargetProvider resourceTargets, TrackedResource resource) =>
        resourceTargets.TryGetTarget(resource, out _);

    /// <summary>資源存量低於門檻時回傳現值；讀值不可用時回傳 <c>null</c>（fail closed）。</summary>
    private static int? Deficit(GameState state, TrackedResource resource, int threshold)
    {
        var observed = GameActionRegistry.Select(state, resource);
        if (observed?.IsUsable != true) return null;
        var value = observed.Value.GetValueOrDefault();
        return value < threshold ? value : null;
    }

    private static bool HasPending(IReadOnlyList<PendingGameTask> pendingTasks, GameActionKind kind) =>
        pendingTasks.Any(task => task.Kind == kind &&
            (task.State is PendingTaskState.Issued or PendingTaskState.Accepted));

    private static int CountPending(IReadOnlyList<PendingGameTask> pendingTasks, GameActionKind kind) =>
        pendingTasks.Count(task => task.Kind == kind &&
            (task.State is PendingTaskState.Issued or PendingTaskState.Accepted));

    private static bool CooldownElapsed(
        IReadOnlyDictionary<GameActionKind, DateTimeOffset>? lastDispatchedAt,
        GameActionKind kind,
        TimeSpan cooldown,
        DateTimeOffset now) =>
        lastDispatchedAt is null ||
        !lastDispatchedAt.TryGetValue(kind, out var dispatchedAt) ||
        now - dispatchedAt >= cooldown;

    /// <summary>三個採集動作共用一個冷卻，避免每幀輪流派遣不同資源把村民叫來叫去。</summary>
    private static bool GatherCooldownElapsed(
        IReadOnlyDictionary<GameActionKind, DateTimeOffset>? lastDispatchedAt,
        DateTimeOffset now)
    {
        if (lastDispatchedAt is null) return true;
        foreach (var kind in new[] { GameActionKind.GatherFood, GameActionKind.GatherWood, GameActionKind.GatherGold })
        {
            if (lastDispatchedAt.TryGetValue(kind, out var dispatchedAt) && now - dispatchedAt < GatherCooldown)
                return false;
        }

        return true;
    }
}
