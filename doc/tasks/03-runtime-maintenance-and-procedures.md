# M3：ADR 0021 Runtime Maintenance 與經濟動作補齊（`03-runtime-maintenance-and-procedures.md`）

- **目標專案**：`AgePilot.Core`
- **前置依賴**：M2（`IResourceTargetProvider`）
- **對應規格**：`doc/detailed-design.md` §3.1、§3.2

## 子任務清單

- [ ] **T3.1 擴充 `ProcedureStepKind` 與 `GameActionRegistry`**
  - 修改：`src/AgePilot.Core/Automation/GameActionProcedures.cs`
  - `ProcedureStepKind` 新增 `MinimapRightClick`，`ProcedureStep` 新增 `MinimapRightClick(x, y, label)` 工廠方法。
  - `GameActionRegistry.TryBuild` 新增可選參數 `IResourceTargetProvider? resourceTargets = null`、`bool allowAutoAgeUp = false`、`(double X, double Y)? overrideBuildPoint = null`（確保現有 29 項測試的呼叫端零修改編譯）。
  - 實作 `GatherFood`、`GatherWood`、`GatherGold`：讀取對應資源錨點，建構 `[GameKey(selectIdleVillager), Delay(180), MinimapRightClick(x, y)]`；缺錨點時安全回傳 `false`。
  - 實作 `AdvanceAge`：僅當 `allowAutoAgeUp == true` 且時代與資源條件符合時放行，建構 `[GameKey(selectTownCenter), Delay(180), GameKey(advanceAge)]`，`Postcondition` 為 `ResourceSpent(Food, requiredFood)`，`CompletionPost` 為 `AgeAdvanced`。
  - 擴充 `TryBuildHouse`：若傳入 `overrideBuildPoint` 則優先使用，否則維持原有 6 點候選回退。

- [ ] **T3.2 實作 `RuntimeMaintenancePlanner`**
  - 新增：`src/AgePilot.Core/Automation/RuntimeMaintenancePlanner.cs`
  - 實作確定性優先序：`BuildHouse`（人口空間 <= 2、Wood >= 25、無進行中建屋、冷卻 8s）> `QueueVillager`（人口空間 > 2、Food >= 50、進行中排程 < 2、冷卻 3s）> `AdvanceAge`（僅 `EnableAutoAgeUp == true`、資源足夠、冷卻 15s）> `GatherFood/Wood/Gold`（有錨點、冷卻 5s、依缺口選擇）。
  - 人口讀值不可用時嚴格 fail-closed 返回 `null`。

## 模組驗收
- [ ] `dotnet build AgePilot.sln` 通過（0 Error, 0 Warning）
- [ ] `dotnet run --project tests/AgePilot.Tests/AgePilot.Tests.csproj` 原有 29 項全數 PASS
