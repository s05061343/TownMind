# M5：Claude-in-Chrome 風格控制 UI 與防擷取隔離（`05-claude-style-overlay-ux.md`）

- **目標專案**：`AgePilot.App`
- **前置依賴**：M1、M4
- **對應規格**：`doc/detailed-design.md` §5.1、§5.2、§5.3、§5.4

## 子任務清單

- [ ] **T5.1 實作 `WindowCaptureExclusion` 並套用至既有 `OverlayWindow`**
  - 新增：`src/AgePilot.App/WindowCaptureExclusion.cs`
  - 封裝 `SetWindowDisplayAffinity(hwnd, 0x00000011)`（`WDA_EXCLUDEFROMCAPTURE`）、`ApplyClickThrough`（`WS_EX_TRANSPARENT | WS_EX_LAYERED | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE`）、`ApplyNoActivate`（`WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW`）。
  - 修改：`src/AgePilot.App/OverlayWindow.xaml.cs`，於 `SourceInitialized` 補上 `WindowCaptureExclusion.TryApply(hwnd)`。

- [ ] **T5.2 實作全螢幕發光邊框 `ControlFrameWindow`**
  - 新增：`src/AgePilot.App/ControlFrameWindow.xaml`、`src/AgePilot.App/ControlFrameWindow.xaml.cs`
  - 全程點擊穿透 + 防擷取隔離，對齊鎖定遊戲視窗邊界。
  - 依 `CoPilotArbitrator.State` 切換視覺：`Active`（4px `#E87B35` 呼吸發光邊框）、`ArmedIdle`（2px `#66E87B35` 靜態邊框）、`Yielded`（120ms 淡出）、`HardStopped`（隱藏）。
  - 實作 `ShowTargetPreviewAsync(int screenX, int screenY, int durationMs, CancellationToken ct)`：於點擊座標顯示直徑 32px `#E87B35` 空心預覽圈（預設 120ms），`ct` 取消時即時消失。

- [ ] **T5.3 實作頂部浮動膠囊 `StatusPillWindow`**
  - 新增：`src/AgePilot.App/StatusPillWindow.xaml`、`src/AgePilot.App/StatusPillWindow.xaml.cs`
  - 固定對齊遊戲視窗頂部水平置中距頂緣 12px，套用 `ApplyNoActivate`、`TryApply` 與 `WM_MOUSEACTIVATE -> MA_NOACTIVATE`（點擊絕不搶奪遊戲焦點）。
  - 顯示狀態圓點、目前動作或「你正在操作｜X.Xs 後接手」倒數、一鍵「停止」按鈕（直接呼叫 `HardStop()`，嚴禁彈出確認視窗）。

- [ ] **T5.4 擴充 `DashboardWindow` 設定區塊**
  - 修改：`src/AgePilot.App/DashboardWindow.xaml`、`src/AgePilot.App/DashboardWindow.xaml.cs`
  - 新增 `EnableRuntimeMaintenance`、`EnableAutoAgeUp`、`KeyboardResumeDelayMs`、`MouseResumeDelayMs`、`MouseInterruptDeadzonePx` 設定綁定，以及資源錨點（食物/木材/黃金/石頭）顯示與清除按鈕。

## 模組驗收
- [ ] `dotnet build AgePilot.sln` 通過（0 Error, 0 Warning）
- [ ] `dotnet run --project tests/AgePilot.Tests/AgePilot.Tests.csproj` 原有 29 項全數 PASS
