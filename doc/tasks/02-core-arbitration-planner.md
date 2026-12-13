# M2：Core 真人優先權仲裁器、資源目標抽象與無狀態經濟規劃器

**前置依賴**：M1  
**規格依據**：`doc/detailed-design.md` §1.4–1.6

## 子任務清單

- [ ] **T2.1 實作 `src/AgePilot.Core/Automation/CoPilotArbitrator.cs`**
  - 定義 `CoPilotMode`（`HardStopped`, `Active`, `Yielded`）與 `CoPilotStatus`。
  - 實作 `CoPilotArbitrator(int keyboardResumeDelayMs = 1500, int mouseResumeDelayMs = 3000)`。
  - 實作執行緒安全 `Arm(long nowMs)`、`HardStop(string reason)`、`NotifyHumanInput(long nowMs)`、`ShouldAbortCurrentAction()`、`CanExecute(bool usesMouse, long nowMs)`、`SetExecuting(bool executing, string label)`、`EvaluateStatus(bool nextActionUsesMouse, long nowMs)`。
  - 嚴格遵守：`HardStopped` 收到 `NotifyHumanInput` 時保持 `HardStopped`；`Active` 收到 `NotifyHumanInput` 時立即轉 `Yielded` 且 `_isExecuting = false`。

- [ ] **T2.2 實作 `src/AgePilot.Core/Automation/ResourceTargets.cs`**
  - 定義 `ResourceKind`（`Food`, `Wood`, `Gold`, `Stone`）、`TargetCoordinateSpace`（`MinimapNormalized`, `ViewportNormalized`）、`ResourceTarget`（含 `IsValid`）。
  - 定義介面 `IResourceTargetProvider`（`GetTarget`, `SetTarget`, `GetAll`, `ClearAll`）。
  - 實作執行緒安全的 `UserAnchoredMinimapTargetProvider`（內部使用 `ConcurrentDictionary<ResourceKind, ResourceTarget>`）。

- [ ] **T2.3 實作 `src/AgePilot.Core/Automation/EconomicCoPilotPlanner.cs`**
  - 定義 `CoPilotActionKind`（`Wait`, `BuildHouse`, `QueueVillager`, `AdvanceFeudal`, `AdvanceCastle`, `AssignIdleVillager`）與 `CoPilotAction`。
  - 實作無狀態 `Decide(GameState? state, AppSettings settings, IResourceTargetProvider targets, long nowMs, long lastVillagerSentMs)`。
  - 嚴格依序判定：
    1. 必備 HUD 欄位可用性檢查
    2. `BuildHouse`（`EnableMouseEconomicActions && cap - pop <= 2 && wood >= 25`）
    3. `QueueVillager`（`pop < cap && food >= 50`，優先看 `IsVillagerQueued == false`，為 `null` 時看 `VillagerQueueFallbackCooldownMs`）
    4. `AdvanceFeudal` / `AdvanceCastle`（僅在 `EnableAutoAgeUp == true` 時）
    5. `AssignIdleVillager`（`EnableMouseEconomicActions && IdleVillagers > 0`，依 `Food < TargetFoodMin` → `Wood < TargetWoodMin` → 封建/城堡 `Gold < TargetGoldMin` → 任一可用錨點）
    6. `Wait`

## 完成檢查
- 確認 `AgePilot.Core` 零外部依賴且編譯 0 Warning：`dotnet build src/AgePilot.Core/AgePilot.Core.csproj`。
