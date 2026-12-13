# M1：輸入仲裁與合成輸入保護（`01-arbitration-and-input-guard.md`）

- **目標專案**：`AgePilot.Core`、`AgePilot.App`
- **前置依賴**：無
- **對應規格**：`doc/detailed-design.md` §0、§1.1、§1.2、§1.3
- **狀態**：`[x]` 完成（2026-12-13）

## 子任務清單

- [x] **T1.1 擴充 `AppSettings.cs`**
  - 檔案：`src/AgePilot.Core/Configuration/AppSettings.cs`
  - 新增 `EnableRuntimeMaintenance` (`true`)、`EnableAutoAgeUp` (`false`)、`KeyboardResumeDelayMs` (`1500`)、`MouseResumeDelayMs` (`3000`)、`MouseInterruptDeadzonePx` (`15`)、`TargetPreviewDurationMs` (`120`)、`EnableControlFrameOverlay` (`true`)、`EnableStatusPillOverlay` (`true`)、`ResourceAnchorsPath` (`"config/resource-anchors.json"`)、`AnchorFoodHotKey` (`"Alt+1"`)、`AnchorWoodHotKey` (`"Alt+2"`)、`AnchorGoldHotKey` (`"Alt+3"`)、`AnchorStoneHotKey` (`"Alt+4"`)。
  - 確認不修改或移除任何 `llm` 既有設定屬性。

- [x] **T1.2 實作 `CoPilotArbitrator`**
  - 新增：`src/AgePilot.Core/Automation/CoPilotArbitrator.cs`
  - 實作 `CoPilotState`、`HumanInputKind`、`CoPilotArbitratorOptions`、`CoPilotArbitrationSnapshot`、`CoPilotArbitrator`。
  - 實作 `SyntheticInputMagicTag = 0x4150494C`、滑鼠死區計算（`< 15px` 忽略）、Max-Deadline 規則（先動滑鼠 3s 後按鍵盤不得縮短至 1.5s）、`HardStopped` 不可自動恢復、`TimeProvider` 注入、鎖外觸發 `StateChanged` / `AbortRequested`。

- [x] **T1.3 實作 `HumanInputMonitor`**
  - 新增：`src/AgePilot.App/HumanInputMonitor.cs`
  - 安裝 `WH_MOUSE_LL`（14）與 `WH_KEYBOARD_LL`（13）低階 Hook。
  - 過濾 `dwExtraInfo == CoPilotArbitrator.SyntheticInputMagicTag`，其餘實體輸入通報 `CoPilotArbitrator.NotifyHumanInput`。
  - 整合 `GlobalHotKeyParser.Parse` 辨識 `AutomationStopHotKey`（預設 `Ctrl+F12` → `HardStop()`）與 `AnchorFood/Wood/Gold/StoneHotKey`（預設 `Alt+1~4` → 觸發 `onResourceAnchorHotKey` 回呼並傳入當下游標座標）。
  - 保存 Hook 委派欄位防 GC 回收，`Dispose()` 確實執行 `UnhookWindowsHookEx`。

- [x] **T1.4 強化 `WindowsInputSender`**
  - 修改：`src/AgePilot.App/WindowsInputSender.cs`
  - **嚴格保留** `KEYEVENTF_SCANCODE = 0x0008` 與 `MapVirtualKey` 及 `IMouseProbeBackend`。
  - 所有 `KeyboardInputData.ExtraInfo` 與 `MouseInputData.ExtraInfo` 寫入 `CoPilotArbitrator.SyntheticInputMagicTag`。
  - 補上 `MOUSEEVENTF_RIGHTDOWN (0x0008)` / `MOUSEEVENTF_RIGHTUP (0x0010)` 與 `ProcedureStepKind.MinimapRightClick` 處理入口（座標經 `HudProfile.MinimapRegion` 換算）。
  - 新增 `BeforeMouseClickAsync`（點擊前顯示 120ms 預覽圈）與 `OnSyntheticCursorMoved`（同步游標基準點）。
  - 將 `Thread.Sleep` 替換為可立即中斷之 `WaitInterruptible(ms, ct)`；每一步驟前檢查 `ct.IsCancellationRequested`，且若遊戲視窗已不在前景則中止輸入（不強搶焦點）。

## 模組驗收
- [x] `dotnet build AgePilot.sln` 通過（0 Error, 0 Warning）
- [x] `dotnet run --project tests/AgePilot.Tests/AgePilot.Tests.csproj` 原有 29 項全數 PASS

## 完成紀錄

- 建置：`dotnet build AgePilot.sln` → 0 Error / 0 Warning。
- 測試：`29/29 tests passed`。
- **實作順序說明**：T1.4 需要 `ProcedureStepKind.MinimapRightClick` 才能建立處理分支，
  因此該 enum 成員提前在 M1 加入（僅成員本身與 M1 送出端邏輯）。M3 再補上
  `ProcedureStep.MinimapRightClick` 工廠方法、`Gather*`／`AdvanceAge` 程序與 Registry 串接。
  此調整不改變 `doc/detailed-design.md` 的簽章與常數契約，僅調整落地順序。
- `HumanInputMonitor` 目前尚未接入 `OverlayWindow`／`AutomationController`；依設計 §4 於 M4 整合。
- `TryFocusGame` 改為 `TryRequireForegroundGame`：不再主動 `SetForegroundWindow` 搶焦點，
  遊戲不在前景時直接中止輸入。滑鼠能力測試（`TryPrepareProbe`）仍保留使用者主動觸發時的前景恢復。
