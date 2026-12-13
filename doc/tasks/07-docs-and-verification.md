# M7：架構文件同步、完整自動化測試與最終驗收

**前置依賴**：M6  
**規格依據**：`doc/detailed-design.md` §4、`AGENTS.md`

## 子任務清單

- [ ] **T7.1 同步專案文件與 ADR（遵守 `AGENTS.md` 規則）**
  - 更新 `doc/decisions/0004-user-controlled-input-automation.md`：記錄只讀被動真人輸入活動監聽（`ExtraInfo` Magic Tag 過濾、不記錄字元、不攔截）、三態仲裁（`HardStopped` / `Active` / `Yielded`）與 `ControlFrameWindow` / `StatusPillWindow` + `WDA_EXCLUDEFROMCAPTURE`。
  - 更新 `doc/decisions/0005-generic-economic-agent.md`：記錄已移除 RGB `GenericWorldAnalyzer`，改為無狀態經濟規劃器、`IResourceTargetProvider` 小地圖錨點與合法綠框地基掃描。
  - 更新 `doc/INDEX.md`：將 `doc/proposal.md`、`doc/high-level-design.md`、`doc/detailed-design.md` 與 `doc/tasks/progress.md` 加入索引（不留孤立文件）。

- [ ] **T7.2 更新 `tests/AgePilot.Tests/Program.cs`**
  - 移除過時測試：`GenericWorldAnalyzerFindsCandidates`、舊 `AutomationPolicy` / `GenericEconomicPlanner` / `EnableMilitaryAutomation` 斷言。
  - 新增並註冊 6 個必要單元測試：
    1. `CoPilotArbitratorTransitionsCorrectly`
    2. `EconomicCoPilotPlannerPriorityOrder`
    3. `UserAnchoredMinimapTargetProviderLifecycle`
    4. `BuildFootprintScannerDetectsGreenAndRejectsRed`
    5. `HudProfileLoads1440pAnd1080pWithOptionalRegions`
    6. `AppSettingsValidatesNewCoPilotFieldsAndHotKeyConflicts`

- [ ] **T7.3 全方案建置與測試驗收**
  - 執行：
    ```powershell
    dotnet build AgePilot.sln
    dotnet run --project tests/AgePilot.Tests
    ```
  - 確認結果：
    - `dotnet build`：0 Warning、0 Error。
    - `AgePilot.Tests`：全部通過（包含既有 24/24 截圖回歸與新增 6 項測試）。
  - 將 `doc/tasks/progress.md` 與各模組任務檔勾選更新為 `[x]`。

## 最終回報要求
回報清單須包含：
1. 新增／修改／刪除的完整檔案清單。
2. `dotnet build AgePilot.sln` 結果。
3. `dotnet run --project tests/AgePilot.Tests` 通過數與輸出摘要。
