# Stage 3：詳細設計（Detailed Design）— TownMind 經濟助手改造（`llm` 分支基線）

- **目標分支**：`llm`（基線 `9240232`）
- **建置規格**：`.NET 8`（`net8.0-windows`）、`<Nullable>enable</Nullable>`、`<ImplicitUsings>enable</ImplicitUsings>`、`<LangVersion>latest</LangVersion>`、`<TreatWarningsAsErrors>true</TreatWarningsAsErrors>`。
- **規範約束**：本文件所列命名空間、類別名稱、方法簽章、常數數值與錯誤處理規則均為最終契約；Coding Agent 必須逐項實作，不得自行更改介面或預設值。

---

## 0. `AppSettings` 擴充規格

檔案：`src/AgePilot.Core/Configuration/AppSettings.cs`

保留 `llm` 分支現有全部屬性（`HudProfilePath`、`GameHotKeyProfilePath`、`EnableLocalPlanning`、`LlmModelPath`、`VisionProjectorPath`、`LlamaRuntimePath`、`VlmPipelinePresetId`、`GamePlanContractId` 等），新增以下屬性（均附預設值以維持既有 `settings.json` 反序列化相容）：

```csharp
// --- 經濟助手與人類介入仲裁 ---
public bool EnableRuntimeMaintenance { get; init; } = true;
public bool EnableAutoAgeUp { get; init; } = false;
public int KeyboardResumeDelayMs { get; init; } = 1500;
public int MouseResumeDelayMs { get; init; } = 3000;
public int MouseInterruptDeadzonePx { get; init; } = 15;
public int TargetPreviewDurationMs { get; init; } = 120;
public bool EnableControlFrameOverlay { get; init; } = true;
public bool EnableStatusPillOverlay { get; init; } = true;

// --- 資源小地圖錨點熱鍵與儲存路徑 ---
public string ResourceAnchorsPath { get; init; } = "config/resource-anchors.json";
public string AnchorFoodHotKey { get; init; } = "Alt+1";
public string AnchorWoodHotKey { get; init; } = "Alt+2";
public string AnchorGoldHotKey { get; init; } = "Alt+3";
public string AnchorStoneHotKey { get; init; } = "Alt+4";
```

驗證約束（於 `JsonSettingsStore` 載入後或 `CoPilotArbitratorOptions.FromSettings` 防呆正規化）：
- `KeyboardResumeDelayMs` 夾限於 `[300, 15000]`。
- `MouseResumeDelayMs` 夾限於 `[500, 30000]`。
- `MouseInterruptDeadzonePx` 夾限於 `[3, 100]`。
- `TargetPreviewDurationMs` 夾限於 `[0, 500]`。

---

## 1. M1：輸入仲裁與合成輸入保護

### 1.1 `CoPilotArbitrator`（`AgePilot.Core.Automation`）

新增檔案：`src/AgePilot.Core/Automation/CoPilotArbitrator.cs`

```csharp
namespace AgePilot.Core.Automation;

public enum CoPilotState
{
    HardStopped = 0,
    ArmedIdle = 1,
    Active = 2,
    Yielded = 3,
}

public enum HumanInputKind
{
    Keyboard = 0,
    MouseMove = 1,
    MouseClick = 2,
    MouseWheel = 3,
}

public sealed record CoPilotArbitratorOptions(
    int KeyboardResumeDelayMs = 1500,
    int MouseResumeDelayMs = 3000,
    int MouseInterruptDeadzonePx = 15)
{
    public static CoPilotArbitratorOptions FromSettings(Configuration.AppSettings settings) => new(
        Math.Clamp(settings.KeyboardResumeDelayMs, 300, 15000),
        Math.Clamp(settings.MouseResumeDelayMs, 500, 30000),
        Math.Clamp(settings.MouseInterruptDeadzonePx, 3, 100));
}

public sealed record CoPilotArbitrationSnapshot(
    CoPilotState State,
    string Reason,
    TimeSpan? ResumeRemaining,
    HumanInputKind? LastInterruptKind,
    DateTimeOffset UpdatedAt);

public sealed class CoPilotArbitrator
{
    public const nuint SyntheticInputMagicTag = 0x4150494C; // ASCII "APIL"

    public CoPilotArbitrator(CoPilotArbitratorOptions options, TimeProvider? timeProvider = null);

    public CoPilotState State { get; }
    public CoPilotArbitrationSnapshot Snapshot { get; }

    /// <summary>狀態改變或倒數需刷新時觸發（呼叫端應確保非阻塞）。</summary>
    public event Action<CoPilotArbitrationSnapshot>? StateChanged;

    /// <summary>從 ArmedIdle/Active 進入 Yielded 或 HardStopped 時觸發，供 Controller 立即 Cancel 進行中輸入。</summary>
    public event Action<string>? AbortRequested;

    /// <summary>由 Ctrl+F10 或 UI 開關啟用助手：HardStopped -> ArmedIdle。</summary>
    public void Arm(string reason = "使用者啟動經濟助手");

    /// <summary>由 Ctrl+F12 或 StatusPill「停止」觸發：任何狀態 -> HardStopped（無確認窗，永不自動恢復）。</summary>
    public void HardStop(string reason = "使用者緊急停止");

    /// <summary>由 HumanInputMonitor 回報實體鍵盤或滑鼠輸入（僅限非 SyntheticInputMagicTag）。</summary>
    public void NotifyHumanInput(HumanInputKind kind, int? screenX = null, int? screenY = null);

    /// <summary>由主迴圈每個 Tick 呼叫，推進靜默倒數與遊戲就緒狀態轉換。</summary>
    public CoPilotArbitrationSnapshot Refresh(bool isGameReady, string notReadyReason = "等待遊戲就緒");

    /// <summary>記錄目前已知滑鼠基準座標（用於移動距離死區計算，程式移動游標完成後呼叫）。</summary>
    public void SyncCursorBaseline(int screenX, int screenY);
}
```

**狀態轉換與邊界規則（精確規格）**：
1. **執行緒安全**：所有公開方法與屬性以 `private readonly object _gate = new();` 保護；觸發 `StateChanged` 與 `AbortRequested` 前先釋放鎖（lock-free callback，避免死結）。
2. **滑鼠死區計算**：
   - 當 `kind == HumanInputKind.MouseMove` 且提供 `(screenX, screenY)` 時：
     - 若 `_lastMouseX`/`_lastMouseY` 尚未初始化，記錄基準點後返回（不中斷）。
     - 計算歐氏距離 `dx = screenX - _lastMouseX`, `dy = screenY - _lastMouseY`；若 `dx * dx + dy * dy < deadzone * deadzone`，忽略不觸發 `Yielded`。
     - 若達門檻，更新基準點並觸發 `Yielded`。
   - `Keyboard`、`MouseClick`、`MouseWheel` 均**無死區**，立即觸發 `Yielded`。
3. **靜默期取最大值（Max-Deadline Rule）**：
   - 鍵盤輸入延遲為 `TimeSpan.FromMilliseconds(options.KeyboardResumeDelayMs)`（預設 `1500ms`）。
   - 滑鼠輸入（`MouseMove` / `MouseClick` / `MouseWheel`）延遲為 `TimeSpan.FromMilliseconds(options.MouseResumeDelayMs)`（預設 `3000ms`）。
   - 若目前已在 `Yielded` 且既有 `_resumeAt` 晚於 `now + delay`，保留較晚的 `_resumeAt`（避免先動滑鼠 3s 又按一下鍵盤把倒數縮短為 1.5s）。
4. **`HardStopped` 不可被一般輸入或 `Refresh` 喚醒**：唯有明確呼叫 `Arm()` 才能離開 `HardStopped`。
5. **`Refresh(isGameReady)` 轉換**：
   - `HardStopped`：維持 `HardStopped`。
   - `Yielded`：
     - 若 `now < _resumeAt`：維持 `Yielded`，更新 `ResumeRemaining = _resumeAt - now`。
     - 若 `now >= _resumeAt`：若 `isGameReady` 則轉為 `Active`；否則轉為 `ArmedIdle`（`Reason = notReadyReason`）。
   - `ArmedIdle`：若 `isGameReady` 轉為 `Active`。
   - `Active`：若 `!isGameReady` 轉為 `ArmedIdle`（並觸發 `AbortRequested(notReadyReason)`）。

---

### 1.2 `HumanInputMonitor`（`AgePilot.App`）

新增檔案：`src/AgePilot.App/HumanInputMonitor.cs`

**設計契約**：
- 使用 Win32 `SetWindowsHookEx(WH_MOUSE_LL = 14, ...)` 與 `SetWindowsHookEx(WH_KEYBOARD_LL = 13, ...)`，在專用 STA/訊息迴圈執行緒或 WPF UI 執行緒安裝，確保 Hook 回呼永不阻塞（回呼耗時必須 < 1ms，只讀取 struct、檢查魔數、呼叫 `_arbitrator.NotifyHumanInput` 並立刻 `CallNextHookEx`）。
- 支援全域熱鍵攔截或分派：
  - `HardStopHotKey`（預設 `Ctrl+F12`）與 `AnchorFood/Wood/Gold/StoneHotKey`（預設 `Alt+1~4`）使用 `GlobalHotKeyParser.Parse`（既位於 `AgePilot.Core.Automation.InputSequence.cs`）解析。
  - **合成輸入過濾條件**：
    - `MSLLHOOKSTRUCT.dwExtraInfo == CoPilotArbitrator.SyntheticInputMagicTag` → 直接 `CallNextHookEx`，不通知 `CoPilotArbitrator`。
    - `KBDLLHOOKSTRUCT.dwExtraInfo == CoPilotArbitrator.SyntheticInputMagicTag` → 直接 `CallNextHookEx`，不通知 `CoPilotArbitrator`。
    - 注意：`LLMHF_INJECTED (0x01)` 與 `LLKHF_INJECTED (0x10)` 僅作輔助記錄，**主判定必須依賴 `dwExtraInfo == SyntheticInputMagicTag`**，確保遠端桌面/巨集鍵盤等合法情境不會誤判，同時確保自家 `SendInput` 100% 被放行。
- `Dispose()` 時確保呼叫 `UnhookWindowsHookEx` 並釋放委派參考（使用欄位保存 `LowLevelProc` 委派避免 GC 回收導致 `CallbackOnCollectedDelegate` 崩潰）。

```csharp
namespace AgePilot.App;

public sealed class HumanInputMonitor : IDisposable
{
    public HumanInputMonitor(
        CoPilotArbitrator arbitrator,
        Action<TrackedResource, int, int>? onResourceAnchorHotKey = null);

    public bool IsRunning { get; }
    public string Status { get; }

    public bool Start(AppSettings settings);
    public void Stop();
    public void Dispose();
}
```

---

### 1.3 `WindowsInputSender` 強化（`AgePilot.App`）

修改檔案：`src/AgePilot.App/WindowsInputSender.cs`

**嚴格保留**：
- 保留現有 `KEYEVENTF_SCANCODE = 0x0008` 與 `MapVirtualKey((uint)key, 0)`（DirectInput 相容關鍵）。
- 保留 `IMouseProbeBackend` 實作與 `MouseCapabilitySession` 相容性。

**新增／強化項目**：
1. **每筆 `SendInput` 寫入魔數**：
   - `KeyboardInputData.ExtraInfo = CoPilotArbitrator.SyntheticInputMagicTag;`
   - `MouseInputData.ExtraInfo = CoPilotArbitrator.SyntheticInputMagicTag;`
2. **新增 `OnBeforeMouseClick` 預覽回呼與可中斷等待**：
   ```csharp
   public Func<int, int, CancellationToken, ValueTask>? BeforeMouseClickAsync { get; set; }
   ```
   - 執行任何 `WorldClick`、`CommandGridClick`、`MinimapRightClick` 前，先將正規化座標換算為螢幕座標 `(screenX, screenY)`，呼叫 `BeforeMouseClickAsync?.Invoke(screenX, screenY, cancellationToken)`（由 `ControlFrameWindow` 顯示 `120ms` 預覽圈並支援 `CancellationToken` 立即中止）。
   - 等待期間若 `cancellationToken.IsCancellationRequested`，立刻停止且不送出 `MOUSEEVENTF_LEFTDOWN` / `MOUSEEVENTF_RIGHTDOWN`。
3. **支援右鍵點擊與可中斷延遲**：
   - 新增常數：`MOUSEEVENTF_RIGHTDOWN = 0x0008`, `MOUSEEVENTF_RIGHTUP = 0x0010`。
   - 原本 `Thread.Sleep(30)` / `Thread.Sleep(80)` 改為可回應取消的 `WaitInterruptible(int milliseconds, CancellationToken cancellationToken)`（以 `cancellationToken.WaitHandle.WaitOne(milliseconds)` 實作，取消時立即返回 `false`）。
   - 每個 `ProcedureStep` 執行前檢查 `cancellationToken.IsCancellationRequested`；且不主動 `SetForegroundWindow` 搶焦點若遊戲已不在前景（改為回報 `遊戲視窗已不在前景，中止輸入` 並返回 `false`）。
4. **合成滑鼠移動後同步基準點**：
   - 新增可選回呼 `Action<int, int>? OnSyntheticCursorMoved`，每次 `SetCursorPos` 或 `SendInput` 移動滑鼠後呼叫，通知 `CoPilotArbitrator.SyncCursorBaseline(x, y)` 防止後續人類微小移動產生座標跳躍誤判。

---

## 2. M2：資源目標抽象與動態建屋偵測

### 2.1 `IResourceTargetProvider` 與 `UserAnchoredMinimapTargetProvider`（`AgePilot.Core`）

新增檔案：`src/AgePilot.Core/Automation/ResourceTargets.cs`

```csharp
namespace AgePilot.Core.Automation;

public enum ResourceTargetSource
{
    UserMinimapAnchor = 0,
    LocalVisionDetector = 1, // 預留未來 ONNX / 視覺偵測器實作
}

public sealed record ResourceTarget(
    TrackedResource Resource,
    double MinimapNormalizedX,
    double MinimapNormalizedY,
    ResourceTargetSource Source,
    DateTimeOffset UpdatedAt,
    double Confidence = 1.0);

public interface IResourceTargetProvider
{
    bool TryGetTarget(TrackedResource resource, out ResourceTarget target);
    IReadOnlyDictionary<TrackedResource, ResourceTarget> GetAllTargets();
    void SetUserAnchor(TrackedResource resource, double minimapNormalizedX, double minimapNormalizedY, DateTimeOffset updatedAt);
    bool ClearAnchor(TrackedResource resource);
}
```

`UserAnchoredMinimapTargetProvider` 實作規則：
- 建構子：`public UserAnchoredMinimapTargetProvider(string? persistencePath = null)`。
- `SetUserAnchor` 驗證 `minimapNormalizedX` 與 `minimapNormalizedY` 位於 `[0.02, 0.98]`（超界則拋出 `ArgumentOutOfRangeException` 或拒絕），寫入記憶體字典並序列化至 `persistencePath`（JSON 格式，目錄不存在時自動建立；磁碟 I/O 失敗不得崩潰主程式，僅記錄錯誤）。
- 啟動時若 `persistencePath` 存在則載入已儲存的錨點；檔案損毀時安全回退為空集合。
- 螢幕座標轉小地圖正規化座標之輔助方法（供 `HumanInputMonitor` `Alt+1~4` 熱鍵使用）：
  ```csharp
  public static bool TryConvertScreenPointToMinimapNormalized(
      int screenX, int screenY,
      int windowLeft, int windowTop, int windowWidth, int windowHeight,
      double minimapNormX, double minimapNormY, double minimapNormW, double minimapNormH,
      out double minimapX, out double minimapY);
  ```
  若游標不在小地圖矩形內，返回 `false` 並在狀態膠囊提示「請將游標移至小地圖資源點再按 Alt+1~4」。

---

### 2.2 `BuildFootprintScanner`（`AgePilot.Vision`）

新增檔案：`src/AgePilot.Vision/World/BuildFootprintScanner.cs`

目的：解決 `llm` 分支 `TryBuildHouse` 盲點 6 個硬編碼點的問題。進入蓋房放置模式（`Q > Q`）後，游標移至候選點會顯示 AOE2 DE 的綠色（可建造）或紅色（阻擋）半透明菱形預覽框。

```csharp
namespace AgePilot.Vision.World;

public sealed record FootprintScanCandidate(
    double NormalizedX,
    double NormalizedY,
    double GreenRatio,
    double RedRatio,
    bool IsValid);

public sealed record FootprintScanResult(
    bool FoundValidSpot,
    double BestNormalizedX,
    double BestNormalizedY,
    double BestGreenRatio,
    string Status);

public static class BuildFootprintScanner
{
    /// <summary>
    /// 評估 BGRA 影像中指定正規化點位周圍 patch（預設 64x48 像素）之 AOE2 綠色/紅色建築預覽框比例。
    /// </summary>
    public static FootprintScanCandidate EvaluatePoint(
        ReadOnlySpan<byte> bgraPixels,
        int frameWidth,
        int frameHeight,
        double normalizedX,
        double normalizedY,
        int patchWidth = 64,
        int patchHeight = 48);

    /// <summary>
    /// 產生戰場區域（BattlefieldRegion）內由中心向外螺旋展開的候選點清單（預設 12 點），
    /// 避開畫面正中央 TC 位置與 HUD 邊緣。
    /// </summary>
    public static IReadOnlyList<(double X, double Y)> GenerateSpiralCandidates(
        Geometry.NormalizedRect battlefieldRegion);
}
```

**精確像素判定常數（BGRA 格式：index+0=B, +1=G, +2=R, +3=A）**：
- **綠色可建造像素判定**：`G >= 145 && (G - R) >= 45 && (G - B) >= 35`。
- **紅色阻擋像素判定**：`R >= 150 && (R - G) >= 50 && (R - B) >= 40`。
- **有效建屋點門檻**：`GreenRatio >= 0.08` 且 `RedRatio <= 0.025` 且 `GreenRatio > RedRatio * 3.0`。
- **螺旋候選點（12 點）**：相對於 `battlefieldRegion` 中心 `(cx, cy)` 與寬高 `(bw, bh)`，依半徑內圈（偏移 `±0.14*bw, ±0.14*bh` 的 4 個對角與 4 個正交點）與外圈（偏移 `±0.24*bw, ±0.22*bh` 的 4 個對角點）排序，並夾限於 `[battlefieldRegion.X + 0.04, battlefieldRegion.X + battlefieldRegion.Width - 0.04]` 與 `[battlefieldRegion.Y + 0.04, battlefieldRegion.Y + battlefieldRegion.Height - 0.04]`。

---

### 2.3 `SelectionPanelDiff`（`AgePilot.Vision`）

新增檔案：`src/AgePilot.Vision/Images/SelectionPanelDiff.cs`

目的：重用 `HudProfile.CommandPanelRegion`（`llm` 分支既有，預設 `x:0, y:0.66, w:0.47, h:0.34`），在送出「選取閒置村民（`.`）」前後計算命令面板區域的降採樣平均絕對差（MAD），驗證是否確實切換選取到單位，避免場上無閒置村民時誤送後續 `Q > Q` 或小地圖右鍵。

```csharp
namespace AgePilot.Vision.Images;

public static class SelectionPanelDiff
{
    public const double DefaultChangeThreshold = 6.5;

    /// <summary>計算兩幀在指定 PixelRect 內步長 stride=4 的灰階平均絕對差（0..255）。</summary>
    public static double ComputeMeanAbsoluteDiff(
        ReadOnlySpan<byte> beforeBgra,
        ReadOnlySpan<byte> afterBgra,
        int width,
        int height,
        Geometry.PixelRect region,
        int stride = 4);

    public static bool HasSelectionChanged(
        ReadOnlySpan<byte> beforeBgra,
        ReadOnlySpan<byte> afterBgra,
        int width,
        int height,
        Geometry.PixelRect region,
        double threshold = DefaultChangeThreshold) =>
        ComputeMeanAbsoluteDiff(beforeBgra, afterBgra, width, height, region) >= threshold;
}
```

---

## 3. M3：ADR 0021 Runtime Maintenance 與經濟動作補齊

### 3.1 `ProcedureStepKind` 與 `GameActionProcedures` 擴充（`AgePilot.Core`）

修改檔案：`src/AgePilot.Core/Automation/GameActionProcedures.cs`

1. **`ProcedureStepKind` 新增成員**：
   ```csharp
   public enum ProcedureStepKind
   {
       GameKey,
       CommandGridClick,
       WorldClick,
       Delay,
       MinimapRightClick, // 新增：於小地圖正規化座標執行右鍵點擊（派遣採集）
   }
   ```
   `ProcedureStep` 新增工廠方法：
   ```csharp
   public static ProcedureStep MinimapRightClick(double minimapNormalizedX, double minimapNormalizedY, string label) =>
       new(ProcedureStepKind.MinimapRightClick, Label: label, X: minimapNormalizedX, Y: minimapNormalizedY);
   ```
2. **補齊 `GameActionRegistry.TryBuild` 的缺失動作**（保留 `QueueVillager` 與 `BuildHouse` 既有契約並擴充參數）：
   - 新增多載（或可選參數，確保現有 29 項測試呼叫簽章 100% 相容）：
     ```csharp
     public static bool TryBuild(
         GameActionKind kind,
         GameState? state,
         GameHotKeyBindings hotKeys,
         out GameActionProcedure procedure,
         out string status,
         IReadOnlyList<PendingGameTask>? pendingTasks = null,
         IResourceTargetProvider? resourceTargets = null,
         bool allowAutoAgeUp = false,
         (double X, double Y)? overrideBuildPoint = null)
     ```
   - **`GatherFood` / `GatherWood` / `GatherGold`**：
     - 對應資源 `TrackedResource.Food` / `Wood` / `Gold`。
     - 透過 `resourceTargets.TryGetTarget(resource, out var target)` 取得小地圖正規化座標；若 `resourceTargets is null` 或尚未設定該資源錨點，返回 `false`（`status = $"尚未設定{Label(resource)}小地圖錨點（請按對應 Alt+1~4）"`）。
     - 驗證 `hotKeys.SelectIdleVillager` 可解析（`.`）。
     - 步驟序列：`[GameKey(selectIdleVillager), Delay(180), MinimapRightClick(target.MinimapNormalizedX, target.MinimapNormalizedY, $"右鍵小地圖派遣採集{Label(resource)}")]`。
     - `Postcondition`：`Postcondition.None`（立即受理，或透過冷卻視窗 4000ms 防連點），`CompletionPost`：`Postcondition.None`。
   - **`AdvanceAge`**：
     - 若 `!allowAutoAgeUp`，返回 `false`（`status = "自動升級時代已停用（EnableAutoAgeUp=false）"`）。
     - 檢查當前 `state.Age` 對應所需資源：
       - `Dark -> Feudal`：Food >= 500。
       - `Feudal -> Castle`：Food >= 800 且 Gold >= 200。
       - `Castle -> Imperial`：Food >= 1000 且 Gold >= 800。
       - 已達 `Imperial` 或 `Age is null`：返回 `false`。
     - 步驟序列：`[GameKey(selectTownCenter), Delay(180), GameKey(advanceAge)]`。
     - `Postcondition`：`ResourceSpent(Food, requiredFood)`，`CompletionPost`：`AgeAdvanced`。
   - **`BuildHouse`**：
     - 若提供 `overrideBuildPoint`，直接使用該動態掃描出的有效綠框座標；否則保留現有 `HousePlacementCandidates` 回退（維持現有單元測試通過）。

---

### 3.2 `RuntimeMaintenancePlanner`（`AgePilot.Core`）

新增檔案：`src/AgePilot.Core/Automation/RuntimeMaintenancePlanner.cs`

實作 ADR 0021 中的 **Runtime Maintenance** 確定性經濟維護層（不依賴 LLM）：

```csharp
namespace AgePilot.Core.Automation;

public sealed record MaintenanceDecision(
    GameActionKind Kind,
    string Reason,
    string DeduplicationKey);

public sealed class RuntimeMaintenancePlanner
{
    public MaintenanceDecision? SelectNext(
        GameState? state,
        IReadOnlyList<PendingGameTask> pendingTasks,
        Configuration.AppSettings settings,
        IResourceTargetProvider? resourceTargets,
        DateTimeOffset now,
        IReadOnlyDictionary<GameActionKind, DateTimeOffset>? lastDispatchedAt = null);
}
```

**確定性決策優先序（固定不可任意變更）**：
1. **防呆前置**：若 `state is null` 或 `Population?.IsUsable != true` 或 `PopulationCap?.IsUsable != true`，返回 `null`（fail-closed，對應現有 `PopulationDependentActionsFailClosed` 原則）。
2. **規則 1：`BuildHouse`（最高優先，防卡人口）**：
   - 條件：`GameActionRegistry.ProjectedPopulationSpace(state, pendingTasks) <= 2`
   - 且 `state.PopulationCap.Value < 200`
   - 且 `state.Wood?.IsUsable == true && state.Wood.Value >= 25`
   - 且 `pendingTasks` 中尚未有進行中的 `BuildHouse`
   - 且距離上次派發 `BuildHouse` ≥ `8000ms`。
3. **規則 2：`QueueVillager`（維持 TC 不停產）**：
   - 條件：`GameActionRegistry.ProjectedPopulationSpace(state, pendingTasks) > 2`
   - 且 `state.Food?.IsUsable == true && state.Food.Value >= 50`
   - 且 `pendingTasks` 中進行中的 `QueueVillager` 數量 `< 2`（避免一口氣排滿整個佇列吃光升級食物）
   - 且距離上次派發 `QueueVillager` ≥ `3000ms`。
4. **規則 3：`AdvanceAge`（僅當 `settings.EnableAutoAgeUp == true`）**：
   - 條件：`state.Age is GameAge.Dark or GameAge.Feudal or GameAge.Castle` 且 `state.Age < settings.TargetAge`
   - 且資源滿足該時代升級需求
   - 且 `pendingTasks` 中無進行中的 `AdvanceAge`
   - 且距離上次派發 `AdvanceAge` ≥ `15000ms`。
5. **規則 4：`GatherFood` / `GatherWood` / `GatherGold`（資源錨點派遣）**：
   - 僅當 `resourceTargets` 至少設定了一個錨點，且距離上次任一 `Gather*` 派發 ≥ `5000ms`。
   - 選資源缺口優先序：
     1. 若 `Food < 150` 且有 Food 錨點 → `GatherFood`。
     2. 若 `Wood < 100` 且有 Wood 錨點 → `GatherWood`。
     3. 若 `state.Age >= GameAge.Feudal` 且 `Gold < 200` 且有 Gold 錨點 → `GatherGold`。
     4. 否則依已設定錨點之最低資源量者（在 Food / Wood / Gold 中擇最低）回傳對應 `Gather*`。
6. 若上述皆不滿足，返回 `null`。

---

## 4. M4：控制器與 ADR 0020 / 0021 整合

修改檔案：`src/AgePilot.App/AutomationController.cs`

**建構子擴充（維持向後相容）**：
```csharp
public AutomationController(
    AppSettings settings,
    MouseCapabilitySession mouseCapability,
    CoPilotArbitrator arbitrator,
    IResourceTargetProvider resourceTargets,
    Func<CancellationToken, ValueTask<CapturedFrame?>>? captureFrameAsync = null,
    Func<int, int, CancellationToken, ValueTask>? previewClickAsync = null,
    LocalJsonLineLogger? logger = null)
```

**核心行為契約**：
1. **訂閱 `CoPilotArbitrator.AbortRequested`**：
   - 收到事件時立刻呼叫 `_executionCancellation?.Cancel()`。
   - **關鍵差異**：
     - 若新狀態為 `CoPilotState.Yielded`：**不清空 `_pendingTasks`**，背景繼續呼叫 `ReconcilePendingTasks(update)` 對帳；若 `_awaitingAcceptance` 正在進行中且本次輸入剛被取消，則清除 `_awaitingAcceptance` 並記錄 `copilot.yielded_mid_action`（不記為失敗）。
     - 若新狀態為 `CoPilotState.HardStopped`：取消 `_executionCancellation`，清除 `_awaitingAcceptance`，並通知 UI 進入停止態（既有背景 `_pendingTasks` 標記為 `Cancelled` 或停止新派工）。
2. **`TryRunFromUpdate(LiveCoachUpdate update, GameHistory? history, Action<PlanningEvent> reportEvent)` 執行序**：
   - Step 1：計算 `gameReady = update.IsConnected && update.Lifecycle == GameLifecycleState.InGame && update.State is not null && !IsPauseMenuVisible(update)`。
   - Step 2：若 `_arbitrator.State != CoPilotState.HardStopped`，執行 `ReconcilePendingTasks(update, history, reportEvent)` 與（若有）`PollAwaitingAcceptance(update, history, reportEvent)`。
   - Step 3：呼叫 `var arbSnap = _arbitrator.Refresh(gameReady, notReadyReason)`；若 `arbSnap.State != CoPilotState.Active`，更新 `Status` 並直接返回。
   - Step 4：若 `_executionTask is { IsCompleted: false }` 或 `_awaitingAcceptance is not null`，直接返回（ADR 0021 層級 2）。
   - Step 5：依 ADR 0021 選擇候選動作：
     - 若 `settings.EnableLocalPlanning && update.Plan?.VisualDecision is { } llmDecision && llmDecision.Action is not (GameActionKind.Observe or GameActionKind.Wait)` 且尚未執行過此 `Plan.GeneratedAt`，嘗試 `GameActionRegistry.TryBuild(...)`。
     - 否則若 `settings.EnableRuntimeMaintenance`，呼叫 `_maintenancePlanner.SelectNext(...)` 並嘗試 `GameActionRegistry.TryBuild(...)`。
   - Step 6：**`BuildHouse` 動態綠色預覽框流程**：
     - 選中 `BuildHouse` 時，先擷取當前幀（`beforeFrame`），送出 `SelectIdleVillager`（`.`）並等待 `180ms`，再擷取 `afterFrame`；若兩幀皆有效且 `SelectionPanelDiff.HasSelectionChanged` 為 `false`，則不進入蓋房模式（避免空按 `Q > Q`），記錄 `build_house.no_idle_villager_selected` 並返回。
     - 接著送出 `openEconomicBuildings` + `buildHouse`（`Q > Q`），迴圈遍歷 `BuildFootprintScanner.GenerateSpiralCandidates(profile.BattlefieldRegion)`（最多測試 6 個點，每點移動游標後等待 `90ms` 並檢查 `CancellationToken`，擷取幀並呼叫 `BuildFootprintScanner.EvaluatePoint`）。
     - 找到第一個 `IsValid == true` 的點即停下，顯示 `120ms` 預覽圈後左鍵點擊建造；若 6 個點皆無有效綠框，送出 `Escape` 取消放置模式，記錄 `build_house.no_valid_footprint`，不盲點。
   - Step 7：執行期間全程傳遞 `_executionCancellation.Token`；執行成功後登記 `_awaitingAcceptance`（沿用 ADR 0020）並更新 `_lastDispatchedAt[kind] = now`。

---

## 5. M5：Claude-in-Chrome 風格控制 UI 與防擷取隔離

### 5.1 `WindowCaptureExclusion`（`AgePilot.App`）

新增檔案：`src/AgePilot.App/WindowCaptureExclusion.cs`

```csharp
namespace AgePilot.App;

public static class WindowCaptureExclusion
{
    public const uint WdaExcludeFromCapture = 0x00000011;

    /// <summary>套用 SetWindowDisplayAffinity(hwnd, WDA_EXCLUDEFROMCAPTURE)，防止被 PrintWindow / 畫面擷取拍到。</summary>
    public static bool TryApply(nint hwnd);

    /// <summary>設定 WS_EX_TRANSPARENT | WS_EX_LAYERED | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE 達成全螢幕點擊穿透。</summary>
    public static void ApplyClickThrough(nint hwnd);

    /// <summary>設定 WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW 達成可點擊但不搶奪遊戲焦點。</summary>
    public static void ApplyNoActivate(nint hwnd);
}
```
- `OverlayWindow.xaml.cs` 的 `SourceInitialized` 亦須補上 `WindowCaptureExclusion.TryApply(hwnd)`。

### 5.2 `ControlFrameWindow`（`AgePilot.App`）

新增檔案：`src/AgePilot.App/ControlFrameWindow.xaml` 與 `ControlFrameWindow.xaml.cs`

- **視窗屬性**：`WindowStyle="None"`、`AllowsTransparency="True"`、`Background="Transparent"`、`Topmost="True"`、`ShowInTaskbar="False"`、`ShowActivated="False"`、`IsHitTestVisible="False"`。
- **`SourceInitialized`**：呼叫 `WindowCaptureExclusion.ApplyClickThrough(hwnd)` 與 `WindowCaptureExclusion.TryApply(hwnd)`。
- **覆蓋範圍**：自動對齊目前鎖定的遊戲視窗邊界（`GameWindow.Bounds`）；未鎖定遊戲視窗時隱藏。
- **四狀態視覺表現**：
  - `Active`（執行中 / 準備執行）：4px 圓角內縮邊框，顏色 `#E87B35`（暖橘），外發光 `DropShadowEffect`（`Color="#E87B35"`, `BlurRadius="18"`），搭配透明度 `0.45 <-> 0.95` 週期 `1.8s` 的柔和呼吸動畫（`Storyboard`）。
  - `ArmedIdle`（已武裝待命，如暫停或等待遊戲）：2px 靜態細邊框，顏色 `#66E87B35`，無呼吸動畫。
  - `Yielded`（玩家接管讓出中）：120ms 內快速淡出至 `Opacity = 0`（讓畫面完全無干擾）。
  - `HardStopped`：`Visibility.Collapsed`。
- **點擊前 120ms 目標預覽圈**：
  - 公開方法：`Task ShowTargetPreviewAsync(int screenX, int screenY, int durationMs, CancellationToken cancellationToken)`。
  - 在覆蓋 Canvas 的 `(screenX - windowLeft, screenY - windowTop)` 繪製直徑 `32px`、`#E87B35` 橘色空心縮放圈，持續 `durationMs`（預設 `120ms`）；若 `cancellationToken` 觸發，立刻隱藏並退出。

### 5.3 `StatusPillWindow`（`AgePilot.App`）

新增檔案：`src/AgePilot.App/StatusPillWindow.xaml` 與 `StatusPillWindow.xaml.cs`

- **定位**：對齊遊戲視窗頂部水平置中，距頂緣 `12px`（避開 AOE2 頂部資源列與正中時代文字，高度 `32px` 膠囊圓角 `CornerRadius="16"`，半透明深色底 `#CC1C1917`，細邊框 `#55E87B35`）。
- **不搶焦點**：`SourceInitialized` 呼叫 `WindowCaptureExclusion.ApplyNoActivate(hwnd)` 與 `WindowCaptureExclusion.TryApply(hwnd)`，並掛載 `HwndSource.AddHook` 處理 `WM_MOUSEACTIVATE (0x0021)` 直接回傳 `MA_NOACTIVATE (3)`。
- **顯示內容**：
  1. 狀態圓點（`Active` 亮橘 `#E87B35`、`Yielded` 琥珀 `#F59E0B`、`ArmedIdle` 灰 `#9CA3AF`、`HardStopped` 紅 `#EF4444`）。
  2. 精簡狀態文字：
     - `Active`：`"經濟助手｜{目前動作或監控中}"`
     - `Yielded`：`"你正在操作｜{剩餘秒數:0.0}s 後接手"`
     - `ArmedIdle`：`"經濟助手待命｜{原因}"`
     - `HardStopped`：`"已停止（Ctrl+F10 啟動）"`
  3. **一鍵「停止」按鈕**：點擊直接呼叫 `_arbitrator.HardStop("膠囊按鈕停止")`，**嚴禁跳出任何確認視窗**；若已在 `HardStopped`，按鈕文字切換為「啟動」並呼叫 `_arbitrator.Arm("膠囊按鈕啟動")`。

### 5.4 `DashboardWindow` 設定擴充（`AgePilot.App`）

修改檔案：`src/AgePilot.App/DashboardWindow.xaml` 與 `DashboardWindow.xaml.cs`
- 在設定區塊新增綁定控制項：
  - `啟用獨立經濟維護（EnableRuntimeMaintenance）` CheckBox
  - `自動升級時代（EnableAutoAgeUp）` CheckBox
  - `鍵盤讓出恢復毫秒（KeyboardResumeDelayMs）` TextBox
  - `滑鼠讓出恢復毫秒（MouseResumeDelayMs）` TextBox
  - `滑鼠介入死區像素（MouseInterruptDeadzonePx）` TextBox
  - 顯示目前已設定的資源錨點狀態（食物 / 木材 / 黃金 / 石頭，附「清除錨點」按鈕）。

---

## 6. M6：HUD 設定檔（1080p）與 GDI 擷取優化

### 6.1 `HudProfile` 擴充（`AgePilot.Vision`）

修改檔案：`src/AgePilot.Vision/Profiles/HudProfile.cs`
- 於 `HudProfile` record 尾端新增可選參數（附預設 `null`，維持現有 JSON 與測試 100% 相容）：
  ```csharp
  NormalizedRect? IdleVillagerRegion = null,
  NormalizedRect? GlobalQueueRegion = null
  ```
- 若 `IdleVillagerRegion` 或 `GlobalQueueRegion` 非 `null`，於 `Validate()` 呼叫其 `.Validate(...)`。

### 6.2 新增 1920×1080 設定檔

新增檔案：`config/hud/aoe2de-zh-tw-1920x1080-50.json`
- 結構與 `config/hud/aoe2de-zh-tw-2560x1440-50.json` 完全一致（包含必填 `battlefieldRegion`、`commandPanelRegion`、`minimapRegion`、`commandGridRegion`、`commandGridRows: 3`、`commandGridColumns: 5`、`ageRegion`、`pauseMenuRegion` 與全部 `regions`）。
- 由於 `HudProfile` 全採用正規化座標（`0..1`），`2560×1440` 與 `1920×1080` 同為 16:9 比例，以 1440p 實測校準值為等比例基準填入，並於 `name` 註記 `"AoE2 DE 1920x1080 繁體中文（HUD 50%，等比例基準）"`。

### 6.3 `WindowsGdiFrameCapture` GDI 資源重用（`AgePilot.Vision`）

修改檔案：`src/AgePilot.Vision/Capture/WindowsGdiFrameCapture.cs`
- 實作 `IDisposable`。
- 快取上次擷取的 `(_cachedWidth, _cachedHeight, _memoryDc, _bitmap, _previousObject)`；當新幀寬高與快取相同時直接重用 `_memoryDc` 與 `_bitmap`，省去每幀 `CreateCompatibleDC` / `CreateCompatibleBitmap` / `DeleteObject` / `DeleteDC`。
- 寬高改變或 `Dispose()` 時確實釋放舊的 GDI Handle。
- **並發安全**：`GetDIBits` 仍輸出至新配置的 `byte[]`（避免背景 `VisualPromptComposer` 與前景主迴圈同時讀取同一個 `byte[]` 造成畫面撕裂）。

---

## 7. M7：單元測試與跨模組整合測試規格

修改檔案：`tests/AgePilot.Tests/Program.cs`（維持現有 29 項測試全數通過，並新增以下測試函式註冊於 `tests` 陣列）：

| 測試名稱 | 覆蓋模組 | 驗證內容 |
|---|---|---|
| `Arbitrator yields on human input and resumes after silence` | M1 | 使用假 `FakeTimeProvider`：驗證 `Arm -> Active`，輸入鍵盤立即 `Yielded` 並觸發 `AbortRequested`，1499ms 仍為 `Yielded`，1500ms 恢復 `Active`；滑鼠移動 14px 不觸發，15px 觸發且需滿 3000ms 才恢復；滑鼠後按鍵盤取較晚截止時間（不縮短）。 |
| `Arbitrator hard stop never auto resumes` | M1 | `Active` / `Yielded` 呼叫 `HardStop()` 後推進 60 秒仍維持 `HardStopped`，僅 `Arm()` 可解除。 |
| `Resource target provider persists and converts minimap points` | M2 | 寫入暫存檔後重新實例化讀回 Food/Wood/Gold 錨點；驗證螢幕點在小地圖內回傳正確正規化座標、小地圖外回傳 `false`。 |
| `Build footprint scanner selects green preview and rejects red` | M2 | 建立合成 BGRA 測試圖（含綠色區域與紅色阻擋區域），驗證 `EvaluatePoint` 綠區 `IsValid == true`、紅區與灰區 `IsValid == false`。 |
| `Selection panel diff detects unit selection change` | M2 | 建立兩幀 BGRA 影像，相同影像 MAD=0（`false`），變更 `CommandPanelRegion` 像素後 MAD >= 6.5（`true`）。 |
| `Runtime maintenance prioritizes house over villager and respects age up flag` | M3 | 驗證人口剩餘空間 <= 2 時優先選 `BuildHouse`；空間足夠時選 `QueueVillager`；`EnableAutoAgeUp == false` 不出 `AdvanceAge`，改為 `true` 且資源足夠時產出 `AdvanceAge`；無錨點時不報錯且不產出 `Gather*`，有錨點時依缺口產出 `GatherFood/Wood/Gold`。 |
| `GameActionRegistry builds gather minimap right click and advance age` | M3 | 驗證 `GatherFood` 產生 `[GameKey(.), Delay(180), MinimapRightClick]`；`AdvanceAge` 依 `allowAutoAgeUp` 開關決定放行或阻擋。 |
| `HudProfile 1080p loads and validates cleanly` | M6 | 呼叫 `HudProfileLoader.Load("config/hud/aoe2de-zh-tw-1920x1080-50.json")` 並執行 `Validate()` 無例外。 |

**跨模組整合驗收流程**：
1. `dotnet build AgePilot.sln`（0 Error, 0 Warning）。
2. `dotnet run --project tests/AgePilot.Tests/AgePilot.Tests.csproj`（37/37 全部 PASS）。
3. 實機驗證步驟（由使用者或本機執行）：開啟 AOE2 DE 無邊框全螢幕 → 啟動 TownMind → 確認 `StatusPillWindow` 顯示於頂部且不搶焦點 → 游標移至小地圖按 `Alt+1`/`Alt+2` 設定錨點 → `Ctrl+F10` 啟動 → 觀察橘框呼吸與自動產村/蓋房 → 隨時動滑鼠確認 50ms 內退框停止、3 秒後自動接手 → 點擊膠囊「停止」確認立即硬停且不跳確認窗。
