# M5：Claude-in-Chrome 式雙視窗視覺控制層

**前置依賴**：M2  
**規格依據**：`doc/detailed-design.md` §3.3

## 子任務清單

- [ ] **T5.1 新增 `src/AgePilot.App/WindowInteropHelperEx.cs`**
  - 封裝 `SetWindowDisplayAffinity(hwnd, WDA_EXCLUDEFROMCAPTURE = 0x00000011)` 與 `AddExtendedStyles(hwnd, styles)`。
  - 定義常數：`WS_EX_TRANSPARENT = 0x00000020`、`WS_EX_TOOLWINDOW = 0x00000080`、`WS_EX_NOACTIVATE = 0x08000000`。

- [ ] **T5.2 新增 `src/AgePilot.App/ControlFrameWindow.xaml` 與 `.xaml.cs`**
  - 視窗屬性：`WindowStyle="None"`、`AllowsTransparency="True"`、`Background="Transparent"`、`Topmost="True"`、`ShowInTaskbar="False"`、`ShowActivated="False"`、`ResizeMode="NoResize"`。
  - `OnSourceInitialized` 套用 `ApplyExcludeFromCapture` 與 `WS_EX_TRANSPARENT | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW`。
  - 視覺元素：
    - `GlowBorder`（`#E87B35`）：
      - `Active && IsExecuting`：`BorderThickness="5"` + 呼吸動畫（Opacity `0.50 ↔ 0.95`，1.1s AutoReverse）。
      - `Active && !IsExecuting`：停止動畫，`BorderThickness="2"` + `#55E87B35`。
      - `Yielded`：立即停止動畫並於 120ms 淡出至 `0`。
      - `HardStopped` 或遊戲非前景：`Visibility = Visibility.Hidden`。
    - `PreviewCanvas` 內建 `TargetRing`（直徑 34、`#FFE87B35` 邊框 2.5、`#33E87B35` 填色），提供 `ShowTargetRing(int screenX, int screenY)` 與 `HideTargetRing()`。
  - 實作 `SyncBounds(WindowBounds bounds)`（正確換算 WPF DPI 縮放）。

- [ ] **T5.3 新增 `src/AgePilot.App/StatusPillWindow.xaml` 與 `.xaml.cs`**
  - 視窗屬性：`WindowStyle="None"`、`AllowsTransparency="True"`、`Background="Transparent"`、`Topmost="True"`、`ShowInTaskbar="False"`、`ShowActivated="False"`、`SizeToContent="WidthAndHeight"`。
  - `OnSourceInitialized` 套用 `ApplyExcludeFromCapture` 與 `WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW`（**不設** `WS_EX_TRANSPARENT`）。
  - UI 元素：圓角膠囊（`CornerRadius="16"`、`Background="#E61A1D18"`、`BorderBrush="#88E87B35"`）、狀態圓點、狀態／倒數文字、右側「停止」按鈕（點擊觸發 `HardStopRequested`，不彈確認框）。
  - 實作 `SyncPosition(WindowBounds bounds)`（水平置中於遊戲視窗、`Top = gameTopDip + 46`）、`UpdateStatus(CoPilotStatus status, bool isGameForeground)`、`ShowTransientToast(string message, int durationMs = 1500)`。

## 完成檢查
- 確認兩個視窗皆不會搶走 AOE2 焦點、不出現於 Alt+Tab，且皆已呼叫 `ApplyExcludeFromCapture`。
