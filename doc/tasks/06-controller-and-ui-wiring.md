# M6：背景自動化控制器、LiveCoachService 清理與 UI 全面接線

**前置依賴**：M1～M5 全部完成  
**規格依據**：`doc/detailed-design.md` §3.4–3.5

## 子任務清單

- [ ] **T6.1 清理 `src/AgePilot.App/LiveCoachService.cs`**
  - 移除 `_worldAnalyzer` 欄位與 `frame.BgraPixels.ToArray()` 複製。
  - 注入並管理 `GlobalQueueVillagerDetector`（於 `Dispose()` 釋放），傳入 `AdaptiveHudOcrAnalyzer`。
  - `LiveCoachUpdate` 移除 `WorldObservation? World`，新增 `WindowBounds? GameBounds = null` 與 `bool IsGameForeground = false`。

- [ ] **T6.2 重寫 `src/AgePilot.App/AutomationController.cs`**
  - 建構注入 `(AppSettings settings, HumanInputMonitor monitor, IResourceTargetProvider targets, HudProfile profile, LocalJsonLineLogger? logger = null)`。
  - 訂閱 `monitor.HumanInputDetected += nowMs => Arbitrator.NotifyHumanInput(nowMs)`。
  - 啟動獨立背景 `Task` 迴圈（100ms 週期），徹底脫離 WPF UI Thread。
  - 實作 `UpdateLatestSnapshot(LiveCoachUpdate update)`（透過 `Volatile.Write` 更新最新快照；偵測 `GameEnded` 時呼叫 `targets.ClearAll()`）。
  - 實作 5 種動作執行流程：
    - `QueueVillager` / `AdvanceFeudal` / `AdvanceCastle`：呼叫 `TrySendAsync`，成功排村時更新 `_lastVillagerSentMs`。
    - `BuildHouse`：選取前抓一幀 → 送 `.` 等 80ms → 再抓一幀用 `BuildFootprintScanner.HasSelectionChanged` 驗證 → 送 `B,Q` 等 80ms → 逐一掃描 8 個螺旋點（移游標等 60ms 抓幀跑 `IsGreenFootprint`）→ 首個合法點呼叫 `TryClickWithRestoreAsync` 左鍵放下；若 8 點皆無合法點且未遭中斷則送 `Escape` 並退避 `10000ms`。
    - `AssignIdleVillager`：送 `.` 等 70ms → 呼叫 `TryClickWithRestoreAsync(anchor.X, anchor.Y, rightClick: true, ...)` 並節流 `1500ms`。
  - 所有例外皆捕獲記錄至 JSONL，背景迴圈永不崩潰。

- [ ] **T6.3 更新 `src/AgePilot.App/OverlayWindow.xaml` 與 `.xaml.cs`**
  - 移除 `MilitaryStateText` 與 `WorldStateText`。
  - `OnSourceInitialized` 套用 `ApplyExcludeFromCapture`，啟動 `HumanInputMonitor`，註冊 6 組全域熱鍵（Start / Stop / MarkFood / MarkWood / MarkGold / MarkStone）。
  - 建立並串接 `ControlFrameWindow` 與 `StatusPillWindow`（`StatusPillWindow.HardStopRequested` 直接呼叫 `_automation.HardStop(...)`）。
  - `OnToggleAutomation` 關閉自動時直接 `HardStop`，移除 `MessageBox.Show` 確認視窗。
  - 按下 `Alt+1~4` 時取得當前滑鼠螢幕座標並換算為遊戲視窗標準化座標存入 `targets`，於 `StatusPillWindow` 顯示 1.5 秒提示。
  - `OnClosed` 依序 `HardStop`、關閉雙控制視窗、`Dispose` `AutomationController` 與 `HumanInputMonitor`、反註冊 6 組熱鍵。

- [ ] **T6.4 更新 `src/AgePilot.App/DashboardWindow.xaml` 與 `.xaml.cs`**
  - 移除軍事、市場、鐵匠鋪 UI 欄位與設定讀寫。
  - 新增：`EnableMouseEconomicActionsCheck`、`EnableAutoAgeUpCheck`、`KeyboardResumeDelayText`、`MouseResumeDelayText`、`Aoe2InstallPathText`、`ImportHotkeysButton`。
  - 實作 `OnImportHotkeys`：呼叫 `Aoe2InstallationCatalog.Load(...)` 並將對應熱鍵映射填入設定欄，顯示成功或錯誤訊息。

## 完成檢查
- 執行 `dotnet build AgePilot.sln`，必須 **0 Warning、0 Error**。
