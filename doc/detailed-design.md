# AgePilot / TownMind 經濟副駕駛詳細設計（Stage 3 — Detailed Design）

**依據**：`doc/proposal.md`、`doc/high-level-design.md`  
**強制規則**：實作期間禁止擅自修改本文件定義之介面名稱、方法簽章、列舉值、Win32 常數與預設門檻。若發現缺漏或矛盾，須先回報並同步更新本文件。

---

## 1. `AgePilot.Core` 詳細規格

### 1.1 刪除檔案
- `src/AgePilot.Core/Automation/AutomationPolicy.cs`
- `src/AgePilot.Core/Automation/GenericEconomicPlanner.cs`
- `src/AgePilot.Core/Automation/WorldObservation.cs`（僅在確認無其他殘餘引用後刪除；若保留歷史參考則不得被任何執行期程式呼叫，**本規格要求直接刪除**）

### 1.2 修改 `src/AgePilot.Core/GameState.cs`
新增兩個可選屬性（預設 `null`，確保所有既有呼叫端零破壞）：
```csharp
public ObservedValue<int>? IdleVillagers { get; init; }
public bool? IsVillagerQueued { get; init; }
```

### 1.3 修改 `src/AgePilot.Core/Configuration/AppSettings.cs`
完整屬性清單與驗證規則（其餘軍事／市場／鐵匠鋪屬性一律移除）：

```csharp
namespace AgePilot.Core.Configuration;

public sealed class AppSettings
{
    public string HudProfilePath { get; set; } = "config/hud/aoe2de-zh-tw-2560x1440-50.json";
    public string Aoe2InstallationPath { get; set; } = string.Empty;
    public double OverlayOpacity { get; set; } = 0.93;
    public int ScanIntervalMilliseconds { get; set; } = 500;
    public bool EnableSessionRecording { get; set; } = true;
    public bool EnableLocalDiagnostics { get; set; } = true;

    // 全域控制熱鍵
    public string AutomationStartHotKey { get; set; } = "Ctrl+F10";
    public string AutomationStopHotKey { get; set; } = "Ctrl+F12";
    public string MarkFoodAnchorHotKey { get; set; } = "Alt+1";
    public string MarkWoodAnchorHotKey { get; set; } = "Alt+2";
    public string MarkGoldAnchorHotKey { get; set; } = "Alt+3";
    public string MarkStoneAnchorHotKey { get; set; } = "Alt+4";

    // 遊戲內經濟熱鍵序列
    public string VillagerProductionSequence { get; set; } = "Ctrl+Shift+H,Q";
    public string IdleVillagerSelectionSequence { get; set; } = ".";
    public string HouseBuildSequence { get; set; } = "B,Q";
    public string FeudalUpgradeSequence { get; set; } = "Ctrl+Shift+H,Z";
    public string CastleUpgradeSequence { get; set; } = "Ctrl+Shift+H,X";

    // 真人優先權仲裁與冷卻
    public int EconomyActionIntervalMilliseconds { get; set; } = 1000;
    public int KeyboardResumeDelayMs { get; set; } = 1500;
    public int MouseResumeDelayMs { get; set; } = 3000;
    public int MouseInterruptDeadzonePx { get; set; } = 15;
    public int VillagerQueueFallbackCooldownMs { get; set; } = 14500;

    // 經濟策略開關與目標門檻
    public bool EnableMouseEconomicActions { get; set; } = true;
    public bool EnableAutoAgeUp { get; set; } = false;
    public int TargetFeudalPopulation { get; set; } = 21;
    public int TargetFoodMin { get; set; } = 400;
    public int TargetWoodMin { get; set; } = 250;
    public int TargetGoldMin { get; set; } = 200;

    public void Validate() { /* 見下方驗證規則 */ }
}
```

`Validate()` 必須驗證所有項目，不符合時丟出 `InvalidDataException`（訊息使用繁體中文）：
1. `HudProfilePath` 不可空白；`OverlayOpacity` 介於 `0.4`～`1.0`；`ScanIntervalMilliseconds` 介於 `250`～`5000`。
2. 六個全域熱鍵（`AutomationStartHotKey`, `AutomationStopHotKey`, `MarkFoodAnchorHotKey`, `MarkWoodAnchorHotKey`, `MarkGoldAnchorHotKey`, `MarkStoneAnchorHotKey`）皆須通過 `InputSequence.ParseHotKey(...)`，且**忽略大小寫後六者不可有任兩個相同**。
3. 五個遊戲內序列（`VillagerProductionSequence`, `IdleVillagerSelectionSequence`, `HouseBuildSequence`, `FeudalUpgradeSequence`, `CastleUpgradeSequence`）皆須通過 `InputSequence.Parse(...)`。
4. 數值範圍：
   - `EconomyActionIntervalMilliseconds`: `250`～`10000`
   - `KeyboardResumeDelayMs`: `500`～`10000`
   - `MouseResumeDelayMs`: `1000`～`15000`
   - `MouseInterruptDeadzonePx`: `5`～`100`
   - `VillagerQueueFallbackCooldownMs`: `5000`～`30000`
   - `TargetFeudalPopulation`: `15`～`40`
   - `TargetFoodMin`: `50`～`5000`
   - `TargetWoodMin`: `50`～`5000`
   - `TargetGoldMin`: `0`～`5000`

### 1.4 新增 `src/AgePilot.Core/Automation/CoPilotArbitrator.cs`
```csharp
namespace AgePilot.Core.Automation;

public enum CoPilotMode
{
    HardStopped,
    Active,
    Yielded,
}

public sealed record CoPilotStatus(
    CoPilotMode Mode,
    bool IsExecuting,
    string CurrentActionLabel,
    TimeSpan? ResumeRemaining);

public sealed class CoPilotArbitrator
{
    private readonly object _sync = new();
    private readonly int _keyboardResumeDelayMs;
    private readonly int _mouseResumeDelayMs;
    private int _mode = (int)CoPilotMode.HardStopped;
    private long _lastHumanInputMs = long.MinValue;
    private bool _isExecuting;
    private string _currentActionLabel = "經濟助手已關閉";

    public CoPilotArbitrator(int keyboardResumeDelayMs = 1500, int mouseResumeDelayMs = 3000);

    public CoPilotMode Mode => (CoPilotMode)Volatile.Read(ref _mode);
    public bool ShouldAbortCurrentAction() => Mode != CoPilotMode.Active;

    public void Arm(long nowMs);
    public void HardStop(string reason = "經濟助手已關閉");
    public void NotifyHumanInput(long nowMs);
    public bool CanExecute(bool usesMouse, long nowMs);
    public void SetExecuting(bool executing, string label);
    public CoPilotStatus EvaluateStatus(bool nextActionUsesMouse, long nowMs);
}
```
**狀態轉移精確語意**：
- `Arm(nowMs)`：`_mode = Active`、`_isExecuting = false`、`_currentActionLabel = "已武裝 · 監測中"`。若先前已有 `_lastHumanInputMs` 且 `nowMs - _lastHumanInputMs < _keyboardResumeDelayMs`，仍設為 `Active`（玩家主動按武裝鍵代表立即授權）。
- `HardStop(reason)`：`_mode = HardStopped`、`_isExecuting = false`、`_currentActionLabel = reason`。
- `NotifyHumanInput(nowMs)`：寫入 `_lastHumanInputMs = nowMs`；若目前為 `Active`，立刻將 `_mode = Yielded`、`_isExecuting = false`、`_currentActionLabel = "玩家操作中"`。（若原本就是 `HardStopped`，維持 `HardStopped`，絕不變為 `Yielded`。）
- `CanExecute(usesMouse, nowMs)`：
  - 若 `Mode == HardStopped` → `false`。
  - 若 `_lastHumanInputMs == long.MinValue` → 維持 `Active`，回傳 `true`。
  - 計算 `elapsed = nowMs - _lastHumanInputMs`、`required = usesMouse ? _mouseResumeDelayMs : _keyboardResumeDelayMs`。
  - 若 `elapsed < required` → `_mode = Yielded`、`_isExecuting = false`，回傳 `false`。
  - 若 `elapsed >= required` → `_mode = Active`，回傳 `true`。
- `EvaluateStatus(nextActionUsesMouse, nowMs)`：
  - 若 `Mode == HardStopped` → `new(HardStopped, false, _currentActionLabel, null)`。
  - 若 `_lastHumanInputMs != long.MinValue`：計算 `required = nextActionUsesMouse ? _mouseResumeDelayMs : _keyboardResumeDelayMs`，`remainingMs = required - (nowMs - _lastHumanInputMs)`；若 `remainingMs > 0`，確保 `_mode = Yielded` 並回傳 `new(Yielded, false, "玩家操作中", TimeSpan.FromMilliseconds(remainingMs))`；否則若原本為 `Yielded`，轉回 `Active` 並回傳 `new(Active, _isExecuting, _currentActionLabel, null)`。

### 1.5 新增 `src/AgePilot.Core/Automation/ResourceTargets.cs`
```csharp
namespace AgePilot.Core.Automation;

public enum ResourceKind
{
    Food,
    Wood,
    Gold,
    Stone,
}

public enum TargetCoordinateSpace
{
    MinimapNormalized,
    ViewportNormalized,
}

public sealed record ResourceTarget(
    ResourceKind Kind,
    double X,
    double Y,
    TargetCoordinateSpace Space,
    DateTimeOffset UpdatedAt)
{
    public bool IsValid => X is > 0d and < 1d && Y is > 0d and < 1d;
}

public interface IResourceTargetProvider
{
    ResourceTarget? GetTarget(ResourceKind kind);
    void SetTarget(ResourceTarget target);
    IReadOnlyDictionary<ResourceKind, ResourceTarget> GetAll();
    void ClearAll();
}

public sealed class UserAnchoredMinimapTargetProvider : IResourceTargetProvider
{
    // 使用 ConcurrentDictionary<ResourceKind, ResourceTarget> 實作執行緒安全讀寫
}
```
> 未來若導入本機 ONNX/YOLO 視覺偵測，只需實作新的 `IResourceTargetProvider`（回傳 `TargetCoordinateSpace.ViewportNormalized`），不須改動 `EconomicCoPilotPlanner` 契約。

### 1.6 新增 `src/AgePilot.Core/Automation/EconomicCoPilotPlanner.cs`
```csharp
namespace AgePilot.Core.Automation;

public enum CoPilotActionKind
{
    Wait,
    BuildHouse,
    QueueVillager,
    AdvanceFeudal,
    AdvanceCastle,
    AssignIdleVillager,
}

public sealed record CoPilotAction(
    CoPilotActionKind Kind,
    bool UsesMouse,
    string Label,
    ResourceKind? ResourceKind = null,
    ResourceTarget? Target = null);

public sealed class EconomicCoPilotPlanner
{
    public CoPilotAction Decide(
        GameState? state,
        AppSettings settings,
        IResourceTargetProvider targets,
        long nowMs,
        long lastVillagerSentMs);
}
```
**決策樹（嚴格依序，不可調整順序）**：
1. 檢查 `state?.Food?.IsUsable == true && state.Wood?.IsUsable == true && state.Population?.IsUsable == true && state.PopulationCap?.IsUsable == true`，否則回傳 `Wait(false, "等待可靠的 HUD 資料")`。
2. 取值：`pop`, `cap`, `food`, `wood`, `gold = state.Gold?.IsUsable == true ? state.Gold.Value!.Value : 0`。
3. **補房**：若 `settings.EnableMouseEconomicActions && cap - pop <= 2 && wood >= 25` → 回傳 `new(BuildHouse, true, "補建房屋")`。
4. **不斷村**：若 `pop < cap && food >= 50`：
   - 若 `state.IsVillagerQueued == false` → 回傳 `new(QueueVillager, false, "排入村民")`。
   - 若 `state.IsVillagerQueued is null` 且 `(lastVillagerSentMs == long.MinValue || nowMs - lastVillagerSentMs >= settings.VillagerQueueFallbackCooldownMs)` → 回傳 `new(QueueVillager, false, "排入村民")`。
5. **自動升時代**（僅當 `settings.EnableAutoAgeUp`）：
   - `state.Age == GameAge.Dark && pop >= settings.TargetFeudalPopulation && food >= 500` → 回傳 `new(AdvanceFeudal, false, "升級封建時代")`。
   - `state.Age == GameAge.Feudal && food >= 800 && gold >= 200` → 回傳 `new(AdvanceCastle, false, "升級城堡時代")`。
6. **派閒置村民採資源**：若 `settings.EnableMouseEconomicActions && state.IdleVillagers?.IsUsable == true && state.IdleVillagers.Value > 0`：
   - 依序挑選有效（`IsValid`）目標：
     1. 若 `food < settings.TargetFoodMin`，試取 `ResourceKind.Food`
     2. 若未命中且 `wood < settings.TargetWoodMin`，試取 `ResourceKind.Wood`
     3. 若未命中且 `state.Age is GameAge.Feudal or GameAge.Castle && gold < settings.TargetGoldMin`，試取 `ResourceKind.Gold`
     4. 若仍未命中，依序嘗試 `Wood` → `Food` → `Gold` → `Stone` 第一個有效目標
   - 若取得 `target` → 回傳 `new(AssignIdleVillager, true, $"派閒置村 → {FormatResource(target.Kind)}", target.Kind, target)`。
   - 若無任何有效目標 → 回傳 `Wait(false, "有閒置村民，請按 Alt+1~4 標記小地圖資源點")`。
7. 否則回傳 `Wait(false, "經濟穩定待命中")`。

---

## 2. `AgePilot.Vision` 詳細規格

### 2.1 刪除檔案
- `src/AgePilot.Vision/World/GenericWorldAnalyzer.cs`

### 2.2 修改 `src/AgePilot.Vision/Capture/WindowsGdiFrameCapture.cs`
- 新增執行個體欄位 `private byte[]? _pixelBuffer;`。
- 計算 `requiredBytes = checked(width * height * 4)`；僅當 `_pixelBuffer is null || _pixelBuffer.Length != requiredBytes` 時才重新配置 `_pixelBuffer = new byte[requiredBytes];`。
- `GetDIBits` 直接寫入 `_pixelBuffer`，並回傳 `new CapturedFrame(width, height, _pixelBuffer, DateTimeOffset.UtcNow)`。
- 同步在 `GameWindow`（`IGameWindowLocator.cs`）或透過 `GetWindowRect` 輸出視窗矩形 `WindowBounds(int Left, int Top, int Width, int Height)` 供 UI 貼齊。

### 2.3 擴充 `HudProfile` 與新增 1080p Profile
- `src/AgePilot.Vision/Profiles/HudProfile.cs` 新增 3 個可選屬性並於 `Validate()` 驗證：
  ```csharp
  public NormalizedRect? IdleVillagerRegion { get; init; }
  public NormalizedRect? GlobalQueueRegion { get; init; }
  public NormalizedRect? SelectionPanelRegion { get; init; }
  ```
- 更新 `config/hud/aoe2de-zh-tw-2560x1440-50.json`，補入：
  ```json
  "idleVillagerRegion": { "x": 0.28906250, "y": 0.01041667, "width": 0.02187500, "height": 0.02500000 },
  "globalQueueRegion": { "x": 0.00400000, "y": 0.04400000, "width": 0.16000000, "height": 0.04500000 },
  "selectionPanelRegion": { "x": 0.25000000, "y": 0.85500000, "width": 0.22000000, "height": 0.13000000 }
  ```
- 新增 `config/hud/aoe2de-zh-tw-1920x1080-50.json`：使用與 `2560x1440` 相同的標準化 ROI 座標，`id = "aoe2de-zh-tw-1920x1080-50"`、`calibrationWidth = 1920`、`calibrationHeight = 1080`、`hudScalePercent = 50`（`AgePilot.App.csproj` 已有 `config\hud\*.json` 自動複製規則，無須修改 csproj）。

### 2.4 新增 `src/AgePilot.Vision/Ocr/GlobalQueueVillagerDetector.cs`
```csharp
namespace AgePilot.Vision.Ocr;

public sealed class GlobalQueueVillagerDetector : IDisposable
{
    public const double DefaultMatchThreshold = 0.72;
    public GlobalQueueVillagerDetector(string? templatePath = null);
    public bool HasTemplate { get; }
    public bool? IsVillagerQueued(ReadOnlySpan<byte> bgraPixels, int frameWidth, int frameHeight, PixelRect queueRegion);
    public void Dispose();
}
```
- 預設搜尋路徑：`Path.Combine(AppContext.BaseDirectory, "config", "hud", "templates", "villager-queue.png")`。
- 若檔案不存在或讀圖失敗：`HasTemplate = false`，`IsVillagerQueued(...)` 一律回傳 `null`（不丟例外）。
- 若模板存在：將 `queueRegion` 裁切轉為 BGR，若模板尺寸大於 ROI 則回傳 `null`；執行 `Cv2.MatchTemplate(roiBgr, _templateBgr, result, TemplateMatchModes.CCoeffNormed)` + `Cv2.MinMaxLoc(..., out _, out double maxVal)`，回傳 `maxVal >= DefaultMatchThreshold`。

### 2.5 更新 `HudOcrAnalyzer.cs`、`AdaptiveHudOcrAnalyzer.cs` 與 `TemporalGameStateEstimator.cs`
- `HudOcrResult` 新增可選欄位（放尾端並給預設值 `null` 以維持相容）：
  - `OcrResult? IdleVillagerObservation = null`
  - `bool? IsVillagerQueued = null`
- `AdaptiveHudOcrAnalyzer` 若 `profile.IdleVillagerRegion` 非空，納入差異偵測與 OCR 批次（key = `"idle_villager"`）；若注入 `GlobalQueueVillagerDetector` 且 `profile.GlobalQueueRegion` 非空，呼叫 `IsVillagerQueued(...)`。
- `TemporalGameStateEstimator.Update`：
  - 若 `result.IdleVillagerObservation` 非空，經 `NumericTextParser` 解析值並檢核 `Confidence >= 0.65`，寫入 `GameState.IdleVillagers`（否則 `Unavailable`）。
  - 直接傳遞 `IsVillagerQueued = result.IsVillagerQueued`。

### 2.6 新增 `src/AgePilot.Vision/World/BuildFootprintScanner.cs`
```csharp
namespace AgePilot.Vision.World;

public sealed class BuildFootprintScanner
{
    public const int PatchHalfSize = 32; // 64x64 區域
    public const int SampleStep = 2;
    public const int MinGreenPixels = 60;
    public const int MaxRedPixels = 15;
    public const double SelectionChangeMadThreshold = 6.0;

    // 8 點螺旋偏移（以 2560x1440 為基準）
    public static readonly (int Dx, int Dy)[] ReferenceSpiralOffsets =
    [
        (-140, -100), (140, -100), (-140, 100), (140, 100),
        (-260, 0),    (260, 0),    (0, -180),   (0, 180),
    ];

    public bool IsGreenFootprint(ReadOnlySpan<byte> bgra, int width, int height, int cursorX, int cursorY);
    public IReadOnlyList<(int X, int Y)> GetCandidateScreenPoints(int frameWidth, int frameHeight);
    public bool HasSelectionChanged(ReadOnlySpan<byte> beforeBgra, ReadOnlySpan<byte> afterBgra, int width, int height, PixelRect selectionRegion);
}
```
- `IsGreenFootprint`：
  - `minX = Math.Clamp(cursorX - PatchHalfSize, 0, width - 1)`，`maxX = Math.Clamp(cursorX + PatchHalfSize, 0, width - 1)`，Y 同理。
  - 步長 `SampleStep = 2` 遍歷像素 `(b, g, r)`：
    - 若 `g > 140 && g > r * 1.35 && g > b * 1.35` → `greenCount++`
    - 若 `r > 140 && r > g * 1.35 && r > b * 1.35` → `redCount++`
  - 回傳 `greenCount >= MinGreenPixels && redCount < MaxRedPixels`。
- `GetCandidateScreenPoints(frameWidth, frameHeight)`：
  - `cx = frameWidth / 2`，`cy = frameHeight / 2`。
  - 每個 `(dx, dy)` 縮放為 `x = Math.Clamp(cx + dx * frameWidth / 2560, 80, frameWidth - 80)`，`y = Math.Clamp(cy + dy * frameHeight / 1440, 100, frameHeight - 240)`。
- `HasSelectionChanged`：
  - 在 `selectionRegion` 內以步長 `4` 計算 `(|b1-b2| + |g1-g2| + |r1-r2|) / 3.0` 的平均值 `mad`，回傳 `mad >= SelectionChangeMadThreshold`。

---

## 3. `AgePilot.App` 詳細規格

### 3.1 新增 `src/AgePilot.App/HumanInputMonitor.cs`
- Win32 常數：
  - `WH_KEYBOARD_LL = 13`、`WH_MOUSE_LL = 14`
  - `WM_KEYDOWN = 0x0100`、`WM_SYSKEYDOWN = 0x0104`
  - `WM_MOUSEMOVE = 0x0200`、`WM_LBUTTONDOWN = 0x0201`、`WM_RBUTTONDOWN = 0x0204`、`WM_MBUTTONDOWN = 0x0207`、`WM_MOUSEWHEEL = 0x020A`
  - `public static readonly nuint SyntheticInputMagicTag = 0x4150494C;`
- 必須將 Hook Delegate 存為執行個體欄位（`_keyboardProc`, `_mouseProc`），**禁止使用區域變數以免 GC 回收導致崩潰**。
- 公開 API：
  ```csharp
  public sealed class HumanInputMonitor : IDisposable
  {
      public static readonly nuint SyntheticInputMagicTag = 0x4150494C;
      public event Action<long>? HumanInputDetected;

      public HumanInputMonitor(int mouseDeadzonePx = 15);
      public void Start(); // 必須於 WPF UI Thread 呼叫
      public void SuppressSyntheticMove(int targetX, int targetY, int durationMs = 40);
      public void Dispose();
  }
  ```
- **防誤觸邏輯**：
  - 任何 `dwExtraInfo == SyntheticInputMagicTag` 直接 `return CallNextHookEx(...)`。
  - `WM_MOUSEMOVE`：若 `Environment.TickCount64 <= Volatile.Read(ref _suppressMoveUntilMs)`，僅更新 `_lastX/_lastY` 不觸發事件；否則計算 `dx*dx + dy*dy >= _deadzoneSq`，達標才更新 `_lastX/_lastY` 並呼叫 `HumanInputDetected?.Invoke(Environment.TickCount64)`。
  - **絕對不記錄按鍵 VirtualKey 或字元**，只通知時間戳。

### 3.2 改造 `src/AgePilot.App/WindowsInputSender.cs`
- 所有 `KeyboardInputData.ExtraInfo` 與 `MouseInputData.ExtraInfo` 固定設為 `HumanInputMonitor.SyntheticInputMagicTag`。
- 新增 P/Invoke：`GetCursorPos(out Point pt)`。
- 公開非同步 API：
  ```csharp
  internal sealed class WindowsInputSender
  {
      public Task<(bool Sent, string Status)> TrySendAsync(
          string sequence,
          Func<bool> shouldAbort,
          CancellationToken ct);

      public Task<(bool Sent, string Status)> TryClickWithRestoreAsync(
          double normalizedX,
          double normalizedY,
          bool rightClick,
          Func<bool> shouldAbort,
          HumanInputMonitor monitor,
          Action<int, int>? onBeforeClickPreview,
          Action? onAfterClickPreview,
          CancellationToken ct);

      public bool TryMoveCursorForScan(
          int screenX,
          int screenY,
          Func<bool> shouldAbort,
          HumanInputMonitor monitor,
          out string status);
  }
  ```
- 錯誤處理與中斷保證：
  - `TrySendAsync` 每個 chord 之前都檢查 `shouldAbort()` 與前景視窗；若任一不成立立刻回傳 `(false, "玩家介入，已中止")` 且不補送任何按鍵。
  - `TryClickWithRestoreAsync` 在 `onBeforeClickPreview` 後等待 `120ms`（分 4 次 `30ms` 檢查 `shouldAbort()`，確保中斷反應 ≤30ms），在 `finally` 一定呼叫 `onAfterClickPreview?.Invoke()` 隱藏預告圈；只有在 `!shouldAbort()` 時才執行滑鼠移動、點擊與 25ms 後歸位。

### 3.3 新增 `ControlFrameWindow.xaml/.cs` 與 `StatusPillWindow.xaml/.cs`
- 共用 Win32 Helper（可新增 `src/AgePilot.App/WindowInteropHelperEx.cs`）：
  - `WDA_EXCLUDEFROMCAPTURE = 0x00000011`
  - `WS_EX_TRANSPARENT = 0x00000020`、`WS_EX_TOOLWINDOW = 0x00000080`、`WS_EX_NOACTIVATE = 0x08000000`
  - 提供 `ApplyExcludeFromCapture(nint hwnd)` 與 `AddExtendedStyles(nint hwnd, long styles)`。
- `ControlFrameWindow`：
  - 套用 `ApplyExcludeFromCapture` 與 `WS_EX_TRANSPARENT | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW`。
  - 公開方法：`SyncBounds(WindowBounds bounds)`、`UpdateMode(CoPilotStatus status, bool isGameForeground)`、`ShowTargetRing(int screenX, int screenY)`、`HideTargetRing()`。
  - 橘色呼吸邊框顏色固定 `#E87B35`，執行中 `BorderThickness = 5` + Opacity `0.50 ↔ 0.95`（1.1s AutoReverse）；武裝待命 `BorderThickness = 2` + 靜態 `#55E87B35`；`Yielded` 120ms 淡出至 `0`；`HardStopped` 或遊戲非前景則隱藏。
- `StatusPillWindow`：
  - 套用 `ApplyExcludeFromCapture` 與 `WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW`（**不含** `WS_EX_TRANSPARENT`）。
  - 公開事件：`event Action? HardStopRequested;`
  - 公開方法：`SyncPosition(WindowBounds bounds)`、`UpdateStatus(CoPilotStatus status, bool isGameForeground)`、`ShowTransientToast(string message, int durationMs = 1500)`（供 `Alt+1~4` 標記錨點時短暫顯示）。

### 3.4 重寫 `src/AgePilot.App/AutomationController.cs`
- 建構參數：`(AppSettings settings, HumanInputMonitor monitor, IResourceTargetProvider targets, LocalJsonLineLogger? logger = null)`。
- 實作 `IDisposable`；啟動背景 `Task` 迴圈（`100ms` 週期），不阻塞任何 UI 執行緒。
- 公開成員：
  - `CoPilotArbitrator Arbitrator { get; }`
  - `event Action<CoPilotStatus, bool>? StatusChanged;`（第二參數為 `isGameForeground`）
  - `event Action<int, int>? TargetRingRequested;`
  - `event Action? TargetRingCleared;`
  - `void Arm()` / `void HardStop(string reason)` / `void Toggle()`
  - `void UpdateLatestSnapshot(LiveCoachUpdate update)`
- 背景迴圈錯誤處理：
  - 所有例外皆捕獲寫入 `logger?.Write("automation.error", ...)` 並繼續迴圈，絕不讓背景工作崩潰。
  - `BuildHouse` 8 點掃描流程中，每一步（`.` → 等 80ms → MAD 檢核 → `B,Q` → 等 80ms → 逐點移動等 60ms 擷取檢查綠框）都檢查 `Arbitrator.ShouldAbortCurrentAction()`；若 8 點皆非綠框，在 `!ShouldAbortCurrentAction()` 時送出 `Escape` 並將 `BuildHouse` 退避 `10000ms`（若因玩家中斷則不送 `Escape`）。
  - `LiveCoachUpdate.Lifecycle == GameLifecycleState.GameEnded` 時自動呼叫 `targets.ClearAll()`。

### 3.5 更新 `OverlayWindow.xaml/.cs` 與 `DashboardWindow.xaml/.cs`
- `OverlayWindow`：
  - 建立並管理 `HumanInputMonitor`、`UserAnchoredMinimapTargetProvider`、`AutomationController`、`ControlFrameWindow`、`StatusPillWindow` 生命週期（`OnClosed` 依序關閉與 `Dispose`）。
  - 註冊 6 組全域熱鍵（`Start`、`Stop`、`MarkFood`、`MarkWood`、`MarkGold`、`MarkStone`）。按下 `Mark*` 時，若 AOE2 在前景，讀取當前滑鼠螢幕座標並換算為遊戲視窗標準化座標 `(0..1)` 寫入 `targets`，並呼叫 `StatusPillWindow.ShowTransientToast(...)`。
  - `OnSourceInitialized` 套用 `ApplyExcludeFromCapture`。
  - 急停按鈕與 `Toggle` 關閉皆直接呼叫 `HardStop`，不彈 `MessageBox`。
- `DashboardWindow`：
  - 移除軍事／市場／鐵匠鋪欄位，補齊新經濟欄位與 `OnImportHotkeys`（串接 `Aoe2InstallationCatalog.Load`）。

---

## 4. 單元測試與跨模組整合驗證規格

### 4.1 單元測試（`tests/AgePilot.Tests/Program.cs`）
1. **移除**：`GenericWorldAnalyzerFindsCandidates`、舊 `AutomationPolicy` / `GenericEconomicPlanner` / `EnableMilitaryAutomation` 測試。
2. **保留並驗證通過**：既有 24/24 HUD 截圖回歸測試、規則引擎、SQLite、設定與 `Aoe2InstallationCatalog` 測試。
3. **新增 6 個必測案例**：
   - `CoPilotArbitratorTransitionsCorrectly`
   - `EconomicCoPilotPlannerPriorityOrder`
   - `UserAnchoredMinimapTargetProviderLifecycle`
   - `BuildFootprintScannerDetectsGreenAndRejectsRed`
   - `HudProfileLoads1440pAnd1080pWithOptionalRegions`
   - `AppSettingsValidatesNewCoPilotFieldsAndHotKeyConflicts`

### 4.2 跨模組整合驗證（完成 M1～M7 後）
1. 自動建置與測試：
   ```powershell
   dotnet build AgePilot.sln
   dotnet run --project tests/AgePilot.Tests
   ```
   條件：0 Warning、0 Error、所有測試 100% 通過。
2. 實機驗證清單（交由使用者於 AOE2 DE 單人對 AI 驗證）：
   - 開啟 Overlay + `Ctrl+F10` 武裝，確認橘框出現且 `scan-live` / OCR 讀值未受邊框干擾。
   - 遊戲中動滑鼠／按鍵，確認橘框立即熄滅、不搶選取，停手 1.5s / 3.0s 後自動恢復。
   - 滑鼠指小地圖按 `Alt+1~4` 標記資源點，確認閒置村民能正確右鍵派工且游標歸位。
   - 人口差 ≤ 2 時確認綠框掃描可放下房屋或無空地時自動 `Escape` 取消。
