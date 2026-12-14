# M4：控制器與 ADR 0020 / 0021 整合（`04-controller-ledger-integration.md`）

- **目標專案**：`AgePilot.App`
- **前置依賴**：M1、M2、M3
- **對應規格**：`doc/detailed-design.md` §4

## 子任務清單

- [x] **T4.1 改造 `AutomationController` 整合 `CoPilotArbitrator`**
  - 修改：`src/AgePilot.App/AutomationController.cs`
  - 注入 `CoPilotArbitrator`、`IResourceTargetProvider`、擷取回呼 `captureFrameAsync` 與點擊預覽回呼 `previewClickAsync`。
  - 訂閱 `CoPilotArbitrator.AbortRequested`：立即取消 `_executionCancellation`。
  - 區分 `Yielded` 與 `HardStopped`：
    - `Yielded`：保留 `_pendingTasks` 繼續背景對帳，取消進行中 `_executionTask` 並記錄 `copilot.yielded_mid_action`（不記為程式失敗）。
    - `HardStopped`：中止輸入與新派工，不自動恢復。

- [x] **T4.2 落地 ADR 0021 決策權層級與獨立經濟維護**
  - 修改：`src/AgePilot.App/AutomationController.cs`
  - 在 `TryRunFromUpdate` 中：
    1. 非 `HardStopped` 時先執行 `ReconcilePendingTasks` 與 `_awaitingAcceptance` 檢查。
    2. 呼叫 `_arbitrator.Refresh(gameReady, ...)`；僅 `CoPilotState.Active` 才允許派發新動作。
    3. 優先序：有效 LLM `VisualDecision`（當 `EnableLocalPlanning == true`）> `RuntimeMaintenancePlanner.SelectNext`（當 `EnableRuntimeMaintenance == true`，即使 LLM 離線或 `EnableLocalPlanning == false` 仍正常執行）。

- [x] **T4.3 實作 `BuildHouse` 選取驗證與動態綠框掃描流程**
  - 修改：`src/AgePilot.App/AutomationController.cs`
  - 執行 `BuildHouse` 前比對 `SelectionPanelDiff`（重用 `HudProfile.CommandPanelRegion`），未選到閒置村民時安全放棄。
  - 進入蓋房模式後逐點移動游標測試最多 6 個 `BuildFootprintScanner.GenerateSpiralCandidates` 點位（每點 `90ms` 可中斷等待），命中第一個 `IsValid == true` 即點擊建造；若全數無效則送出 `Escape` 取消，不盲點。

- [x] **T4.4 接線 `LiveCoachService` / `Program.cs`**
  - 確認 `LiveCoachService` 在 `EnableLocalPlanning == false` 時仍穩定輸出 `LiveCoachUpdate`（含 `State`、`Frame`、`Lifecycle`）供 `AutomationController` 驅動經濟維護。
  - 將 `HumanInputMonitor`、`UserAnchoredMinimapTargetProvider`、`CoPilotArbitrator` 正確組裝並於應用程式關閉時完整 `Dispose()`。

## 模組驗收
- [x] `dotnet build AgePilot.sln` 通過（0 Error, 0 Warning）
- [x] `dotnet run --project tests/AgePilot.Tests/AgePilot.Tests.csproj` 原有 29 項全數 PASS
