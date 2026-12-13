# M4：Win32 被動真人輸入監聽器與可中斷輸入發送器

**前置依賴**：M1、M2  
**規格依據**：`doc/detailed-design.md` §3.1–3.2

## 子任務清單

- [ ] **T4.1 實作 `src/AgePilot.App/HumanInputMonitor.cs`**
  - 定義 `public static readonly nuint SyntheticInputMagicTag = 0x4150494C;`。
  - 安裝 `WH_KEYBOARD_LL (13)` 與 `WH_MOUSE_LL (14)` 只讀 Hook（永遠回傳 `CallNextHookEx`），將委派存為實例欄位避免 GC 回收。
  - 實作 `KBDLLHOOKSTRUCT` 與 `MSLLHOOKSTRUCT` 正確 P/Invoke 結構體。
  - 過濾所有 `dwExtraInfo == SyntheticInputMagicTag` 之事件。
  - 對 `WM_MOUSEMOVE` 實作 `SuppressSyntheticMove(targetX, targetY, 40)` 抑制窗與 `mouseDeadzonePx`（預設 `15px`）防抖；僅在達標或收到真人按鍵／滑鼠點擊／滾輪時觸發 `HumanInputDetected?.Invoke(Environment.TickCount64)`。
  - 嚴禁記錄任何按鍵 VirtualKey 或字元。
  - 實作 `Dispose()` 確實卸載雙 Hook。

- [ ] **T4.2 改造 `src/AgePilot.App/WindowsInputSender.cs`**
  - 所有 `KeyboardInputData.ExtraInfo` 與 `MouseInputData.ExtraInfo` 填入 `HumanInputMonitor.SyntheticInputMagicTag`。
  - 新增 `GetCursorPos(out Point pt)` P/Invoke。
  - 將鍵盤送出改為非同步 `TrySendAsync(string sequence, Func<bool> shouldAbort, CancellationToken ct)`：每個 chord 前檢查 `shouldAbort()` 與遊戲前景視窗，間隔改用 `await Task.Delay(35, ct)`（移除所有 `Thread.Sleep`）。
  - 實作 `TryClickWithRestoreAsync(...)`：記錄原游標 → 觸發 `onBeforeClickPreview` → 120ms 分段（4×30ms）檢查中斷 → `SuppressSyntheticMove` + `SetCursorPos` + 送出滑鼠點擊 → 25ms 後若未被中斷則 `SuppressSyntheticMove` 並歸位游標；`finally` 必呼叫 `onAfterClickPreview`。
  - 實作 `TryMoveCursorForScan(int screenX, int screenY, Func<bool> shouldAbort, HumanInputMonitor monitor, out string status)`。

## 完成檢查
- 確認程式碼無 `Thread.Sleep`、無未使用的 P/Invoke 警告，且所有 Hook 皆有配對 `UnhookWindowsHookEx`。
