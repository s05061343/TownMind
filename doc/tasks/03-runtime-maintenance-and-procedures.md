# M3：ADR 0021 Runtime Maintenance 與經濟動作補齊（`03-runtime-maintenance-and-procedures.md`）

- **目標專案**：`AgePilot.Core`
- **前置依賴**：M2（`IResourceTargetProvider`）
- **對應規格**：`doc/detailed-design.md` §3.1、§3.2
- **狀態**：`[x]` 完成（2026-12-13）

## 子任務清單

- [x] **T3.1 擴充 `ProcedureStepKind` 與 `GameActionRegistry`**
  - 修改：`src/AgePilot.Core/Automation/GameActionProcedures.cs`
  - `ProcedureStepKind` 新增 `MinimapRightClick`，`ProcedureStep` 新增 `MinimapRightClick(x, y, label)` 工廠方法。
  - `GameActionRegistry.TryBuild` 新增可選參數 `IResourceTargetProvider? resourceTargets = null`、`bool allowAutoAgeUp = false`、`(double X, double Y)? overrideBuildPoint = null`（確保現有 29 項測試的呼叫端零修改編譯）。
  - 實作 `GatherFood`、`GatherWood`、`GatherGold`：讀取對應資源錨點，建構 `[GameKey(selectIdleVillager), Delay(180), MinimapRightClick(x, y)]`；缺錨點時安全回傳 `false`。
  - 實作 `AdvanceAge`：僅當 `allowAutoAgeUp == true` 且時代與資源條件符合時放行，建構 `[GameKey(selectTownCenter), Delay(180), GameKey(advanceAge)]`，`Postcondition` 為 `ResourceSpent(Food, requiredFood)`，`CompletionPost` 為 `AgeAdvanced`。
  - 擴充 `TryBuildHouse`：若傳入 `overrideBuildPoint` 則優先使用，否則維持原有 6 點候選回退。

- [x] **T3.2 實作 `RuntimeMaintenancePlanner`**
  - 新增：`src/AgePilot.Core/Automation/RuntimeMaintenancePlanner.cs`
  - 實作確定性優先序：`BuildHouse`（人口空間 <= 2、Wood >= 25、無進行中建屋、冷卻 8s）> `QueueVillager`（人口空間 > 2、Food >= 50、進行中排程 < 2、冷卻 3s）> `AdvanceAge`（僅 `EnableAutoAgeUp == true`、資源足夠、冷卻 15s）> `GatherFood/Wood/Gold`（有錨點、冷卻 5s、依缺口選擇）。
  - 人口讀值不可用時嚴格 fail-closed 返回 `null`。

## 模組驗收
- [x] `dotnet build AgePilot.sln` 通過（0 Error, 0 Warning）
- [x] `dotnet run --project tests/AgePilot.Tests/AgePilot.Tests.csproj` 原有 29 項全數 PASS

## 完成紀錄

- 建置：`dotnet build AgePilot.sln -t:Rebuild` → 0 Error / 0 Warning。
- 測試：`29/29 tests passed`（`TryResolve` 舊簽章與既有訊息文字完全保留）。
- 一次性行為驗證（暫存程式，未進 repo）：23 項檢查全過——採集三步驟序列與錨點座標、
  缺錨點封鎖訊息、`AdvanceAge` 預設停用／開啟後放行與 `ResourceSpent(Food, 500)`／
  `AgeAdvanced`、動態綠框座標進 `WorldClick`、規劃器人口 fail-closed、建屋優先、
  建屋冷卻與在途去重、自動升級開關、食物缺口選 `GatherFood`、無錨點不產出、
  三個採集動作共用冷卻。

### 與設計文件的落地細節
1. **新增 `TryBuild` 而非改造 `TryResolve`**：設計 §3.1 要求 `TryBuild` 這個名稱與參數順序，
   而既有 29 項測試以 `TryResolve(... pendingTasks: ...)` 呼叫。因此保留 `TryResolve` 原簽章
   並改為委派到共用的 `TryBuildCore`，`TryBuild` 則完全依設計簽章曝露。
2. **`ProcedureStep` 新增尾端可選屬性 `Label`**：設計的 `ProcedureStep.MinimapRightClick(x, y, label)`
   需要這個欄位；加在參數最後且預設 `null`，不影響任何既有建構式呼叫。
3. **`AdvanceAge` 完成視窗採 180 秒**：設計只規定 `CompletionPost = AgeAdvanced` 未給時長，
   以正常速度升時代所需時間反推，避免升級尚未完成就被判定失敗。
4. **`Gather*` 的 `Post` 為 `None`**：依設計「立即受理」，重複派遣由規劃器的 5 秒共用冷卻防連點。
