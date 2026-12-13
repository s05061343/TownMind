# AgePilot / TownMind 經濟副駕駛概要設計（Stage 2 — High-Level Design）

**依據**：`doc/proposal.md`  
**設計原則**：單向依賴、低耦合、純領域邏輯 100% 離線可測、WPF UI 執行緒零阻塞。

---

## 1. 專案分層與依賴圖

維持現有 4 個主專案 + 1 個測試專案，不新增專案與第三方套件：

```text
AgePilot.App (WPF UI / Win32 Hooks & SendInput / Co-Pilot Worker / Composition Root)
   ├──▶ AgePilot.Core           (領域模型、三態仲裁、無狀態經濟規劃、資源目標介面)
   ├──▶ AgePilot.Vision         (緩衝重用擷取、HUD OCR、佇列模板偵測、綠框與選取掃描)
   └──▶ AgePilot.Infrastructure (JSON 設定、SQLite、JSONL 日誌、AOE2 hotkeys.json 匯入)

AgePilot.Vision         ──▶ AgePilot.Core
AgePilot.Infrastructure ──▶ AgePilot.Core
AgePilot.Core           ──▶ (零外部與平台依賴)

AgePilot.Tests          ──▶ AgePilot.Core, AgePilot.Vision, AgePilot.Infrastructure
```

---

## 2. 六大模組職責與邊界

### 模組 1：視覺觀測層（`AgePilot.Vision`）
- **職責**：從 AOE2 視窗擷取畫面，轉換為可信 `GameState`，並提供按需單幀驗證能力。
- **核心元件**：
  - `WindowsGdiFrameCapture`：重用單一 `byte[]` 像素緩衝區（僅解析度變動時重配），搭配 `WDA_EXCLUDEFROMCAPTURE` 確保只拍到乾淨遊戲畫面。
  - `HudProfile` + `AdaptiveHudOcrAnalyzer` + `TemporalGameStateEstimator`：既有 5 欄位 + 時代 + 暫停選單之外，擴充 3 個可選 ROI（`IdleVillagerRegion`、`GlobalQueueRegion`、`SelectionPanelRegion`），確保所有舊 Profile 與 24/24 回歸測試向後相容。
  - `GlobalQueueVillagerDetector`：於 `GlobalQueueRegion` 執行 `OpenCvSharp` `MatchTemplate(CCoeffNormed)` 偵測村民生產佇列圖示；無模板檔時回傳 `null`（交由規劃器自動降級至冷卻節流）。
  - `BuildFootprintScanner`：無狀態純影像驗證器，負責：(1) 64×64 綠色合法建築地基像素判定；(2) 按下 `.` 前後 `SelectionPanelRegion` 的像素平均絕對差（MAD）判定。
- **移除元件**：刪除 `GenericWorldAnalyzer`（RGB 顏色猜謎與寫死 6 偏移點）。

### 模組 2：真人優先權仲裁層（`AgePilot.Core` + `AgePilot.App`）
- **職責**：精準辨識真人操作與助手合成輸入，決定是否允許操作、是否立即中止、何時自動恢復。
- **核心元件**：
  - `CoPilotArbitrator`（`AgePilot.Core`）：純邏輯三態狀態機（`HardStopped` / `Active` / `Yielded`），所有時間皆由參數 `long nowMs` 注入，支援鍵盤／滑鼠分級冷卻與即時中斷查詢。
  - `HumanInputMonitor`（`AgePilot.App`）：在 WPF UI 執行緒掛載只讀低階 Hook（`WH_KEYBOARD_LL`、`WH_MOUSE_LL`），依 `SyntheticInputMagicTag (0x4150494C)` 過濾本程式送出的事件，對 `WM_MOUSEMOVE` 套用 `15px` 防抖與 `SetCursorPos` 40ms 合成移動抑制窗。

### 模組 3：經濟決策與資源目標抽象層（`AgePilot.Core`）
- **職責**：依當下單幀快照無狀態計算唯一最高優先權經濟動作，並將「資源位置取得方式」與決策邏輯解耦。
- **核心元件**：
  - `IResourceTargetProvider`（`AgePilot.Core`）：依 `ResourceKind`（`Food` / `Wood` / `Gold` / `Stone`）回傳 `ResourceTarget`（標準化座標 + `TargetSpace`）。本期實作 `UserAnchoredMinimapTargetProvider`，未來可直接替換為本機 ONNX/YOLO 偵測器。
  - `EconomicCoPilotPlanner`（`AgePilot.Core`）：取代 `AutomationPolicy` 與 `GenericEconomicPlanner`；單一無狀態優先權決策器：`BuildHouse` > `QueueVillager` > `AdvanceFeudal/Castle`（開關開啟時）> `AssignIdleVillager` > `Wait`。

### 模組 4：可中斷執行與背景協調層（`AgePilot.App`）
- **職責**：在背景執行緒執行經濟動作，每步前檢查中斷、點擊前顯示預告圈、點擊後自動歸位游標。
- **核心元件**：
  - `WindowsInputSender`：所有 `SendInput` 皆帶 `SyntheticInputMagicTag`；提供非同步可中斷鍵盤送出（`TrySendAsync`）與預告＋點擊＋游標歸位（`TryClickWithRestoreAsync`）。
  - `AutomationController`：完全脫離 WPF UI 執行緒，以獨立背景 `Task`（100ms tick）讀取最新快照、詢問仲裁器、呼叫規劃器、協調綠框掃描與輸入送出，並透過 `StatusChanged` 事件單向推送給 UI。

### 模組 5：Claude-in-Chrome 式雙視窗視覺控制層（`AgePilot.App`）
- **職責**：在不搶遊戲焦點、不遮擋操作且不被自身截圖拍到的前提下，呈現即時控制權狀態。
- **核心元件**：
  - `ControlFrameWindow`：全螢幕透明滑鼠穿透視窗（`WS_EX_TRANSPARENT | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW`），貼齊 AOE2 視窗邊界，繪製橘色呼吸發光邊框（執行中）、淡橘靜態微框（已武裝待命）、即時熄滅（`Yielded`）以及點擊前 120ms 目標預告圈。
  - `StatusPillWindow`：頂部中央極簡膠囊視窗（`WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW`，保留按鈕點擊但不搶焦點），顯示狀態圓點、當下動作或恢復倒數、一鍵急停按鈕。
  - `OverlayWindow` & `DashboardWindow`：移除軍事與舊世界辨識 UI，加入經濟開關、恢復延遲、AOE2 熱鍵匯入與 `Alt+1~4` 小地圖標記熱鍵。

### 模組 6：設定、熱鍵匯入與診斷（`AgePilot.Core` + `AgePilot.Infrastructure`）
- **職責**：驗證並持久化設定、從 AOE2 安裝目錄匯入預設鍵位、寫入結構化本機 JSONL 診斷日誌。
- **核心元件**：`AppSettings`、`JsonSettingsStore`、`Aoe2InstallationCatalog`、`LocalJsonLineLogger`。

---

## 3. 三執行緒併發模型與資料流

```text
[Thread 1: WPF UI Thread]
  ├── HumanInputMonitor (WH_KEYBOARD_LL / WH_MOUSE_LL, <1us O(1) filter)
  │     └──▶ CoPilotArbitrator.NotifyHumanInput(Environment.TickCount64)
  ├── Global Hotkeys (Ctrl+F10, Ctrl+F12, Alt+1~4)
  │     ├──▶ AutomationController.Arm() / HardStop()
  │     └──▶ IResourceTargetProvider.SetAnchor(kind, normalizedCursorPos)
  └── UI Rendering (OverlayWindow, ControlFrameWindow, StatusPillWindow)
        ◀── StatusChanged / TargetRingRequested (Dispatcher.BeginInvoke)

[Thread 2: Vision Loop (LiveCoachService, default 500ms)]
  └── WindowsGdiFrameCapture (reused buffer)
        ├──▶ AdaptiveHudOcrAnalyzer + GlobalQueueVillagerDetector
        ├──▶ TemporalGameStateEstimator ──▶ GameState
        └──▶ LiveCoachUpdate (含 GameWindowBounds)
              └──▶ AutomationController.UpdateLatestSnapshot(update) [無鎖 Volatile.Write]

[Thread 3: Co-Pilot Worker (AutomationController, 100ms tick)]
  └── 讀取最新 LiveCoachUpdate 快照
        ├──▶ 檢查遊戲生命週期 (GameEnded ──▶ ClearAll anchors)
        ├──▶ 詢問 CoPilotArbitrator.EvaluateStatus / CanExecute
        ├──▶ 呼叫 EconomicCoPilotPlanner.Decide(...)
        ├──▶ (BuildHouse) 按需單幀擷取 + SelectionPanel MAD 檢查 + 8 點綠框掃描
        ├──▶ WindowsInputSender (MagicTag + 每步查中斷 + 120ms 預告圈 + 游標歸位)
        └──▶ 觸發 StatusChanged & LocalJsonLineLogger.Write(...)
```

### 併發安全邊界
1. `LiveCoachService` 產出的 `LiveCoachUpdate` 與 `GameState` 為不可變（immutable）record/物件，跨執行緒傳遞僅透過 `Volatile.Write` / `Volatile.Read` 替換參考，無鎖爭用。
2. `CoPilotArbitrator` 內部對 `_mode`、`_lastHumanInputMs`、`_isExecuting` 的變更集中在輕量 `lock (_sync)`（無任何 I/O 或 `await`），且 `ShouldAbortCurrentAction()` 走 `Volatile.Read` 確保零延遲。
3. `WindowsGdiFrameCapture` 為非執行緒安全（持有重用緩衝區），因此 `LiveCoachService` 與 `AutomationController` 各自持有獨立的 `WindowsGdiFrameCapture` 實例，避免緩衝區互相覆寫。

---

## 4. 模組可獨立測試邊界

| 模組 | 測試類型 | 是否需遊戲/WPF | 驗證重點 |
|---|---|---|---|
| `CoPilotArbitrator` | 純單元測試 | 否 | 三態切換、鍵盤/滑鼠分級恢復、即時中斷、急停不自動恢復 |
| `EconomicCoPilotPlanner` | 純單元測試 | 否 | 5 層優先權排序、佇列有/無/null 退回、升時代開關、缺錨點 Wait |
| `UserAnchoredMinimapTargetProvider` | 純單元測試 | 否 | 標記、覆寫、查詢、`ClearAll` 清除 |
| `AppSettings` | 純單元測試 | 否 | 新欄位驗證、熱鍵衝突偵測、JSON 往返還原 |
| `BuildFootprintScanner` | 合成像素單元測試 | 否 | 綠框 true、紅框 false、邊界 clamp、選取面板 MAD 門檻 |
| `HudProfile` (1440p & 1080p) | 離線載入與回歸測試 | 否 | JSON 載入驗證、既有 24/24 截圖回歸 100% 不退化 |
| `HumanInputMonitor` / `WindowsInputSender` / 雙視窗 | 實機整合驗證 | 是（Windows + AOE2） | Magic Tag 過濾、15px 防抖、點擊歸位、不搶焦點、不自拍 |
