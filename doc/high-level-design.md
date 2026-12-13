# Stage 2：概要設計（High-Level Design）— TownMind 經濟助手改造（`llm` 分支基線）

- **對應需求**：`doc/proposal.md`（v2.0，`llm` 分支 `9240232`）
- **設計原則**：
  1. **嚴格延續 `llm` 分支架構**：所有新元件自然嵌入既有的 `AgePilot.Core`、`AgePilot.Vision`、`AgePilot.App` 分層，不破壞 `StrategyEngine`、`LlamaServerPlanner`、`ActionOutcomeVerifier`、`MouseCapabilitySession` 與 ADR 0020 帳本。
  2. **純邏輯與 Win32/WPF 徹底解耦**：所有狀態機、經濟決策、建築綠框掃描、資源錨點解析皆置於 `AgePilot.Core` 或 `AgePilot.Vision`，可在無 GUI / 無遊戲視窗環境下 100% 單元測試。
  3. **單一事實來源（Single Source of Truth）**：仲裁狀態僅由 `CoPilotArbitrator` 維護；動作冷卻與進行中任務僅由 `AutomationController` 的 ADR 0020 帳本維護。

---

## 1. 系統架構與分層邊界

```mermaid
flowchart TB
    subgraph Vision["AgePilot.Vision（無 Win32 UI 依賴）"]
        GDI["WindowsGdiFrameCapture\n(重用 DC/Bitmap)"]
        OCR["AdaptiveHudOcrAnalyzer\n+ HudProfile (1440p / 1080p)"]
        Footprint["BuildFootprintScanner\n(綠色建築預覽框掃描)"]
        PanelDiff["SelectionPanelDiff\n(CommandPanelRegion MAD)"]
        Minimap["MinimapAnalyzer (既有)"]
    end

    subgraph Core["AgePilot.Core（純邏輯，100% 可測）"]
        Arb["CoPilotArbitrator\n(HardStopped / ArmedIdle / Active / Yielded)"]
        Maint["RuntimeMaintenancePlanner\n(ADR 0021 確定性經濟維護)"]
        Reg["GameActionRegistry\n(補齊 Gather* / AdvanceAge / BuildHouse)"]
        Target["IResourceTargetProvider\n+ UserAnchoredMinimapTargetProvider"]
        Verify["ActionOutcomeVerifier (既有)"]
        Strat["StrategyEngine (既有 Qwen3VL)"]
    end

    subgraph App["AgePilot.App（Win32 / WPF 整合）"]
        Hook["HumanInputMonitor\n(WH_MOUSE_LL / WH_KEYBOARD_LL\n過濾 0x4150494C)"]
        Sender["WindowsInputSender\n(保留 KEYEVENTF_SCANCODE\n+ 魔數標記 + 每步中止檢查)"]
        Ctrl["AutomationController\n(ADR 0020 帳本 + ADR 0021 仲裁)"]
        FrameWin["ControlFrameWindow\n(全螢幕穿透橘框 + 120ms 預覽圈)"]
        PillWin["StatusPillWindow\n(頂部不搶焦點膠囊 + 一鍵直停)"]
        Dash["DashboardWindow / OverlayWindow (既有擴充)"]
    end

    GDI --> OCR --> Ctrl
    GDI --> Footprint --> Ctrl
    GDI --> PanelDiff --> Ctrl
    GDI --> Minimap --> Strat
    Hook -->|實體鍵鼠事件| Arb
    Arb -->|狀態轉換 + Cancel| Ctrl
    Arb -->|狀態變更| FrameWin
    Arb -->|狀態與倒數| PillWin
    PillWin -->|一鍵 HardStop| Arb
    Strat -->|Immediate Action| Ctrl
    Maint -->|Maintenance Candidate| Ctrl
    Target --> Reg
    Reg --> Ctrl
    Ctrl --> Verify
    Ctrl -->|點擊前預覽座標| FrameWin
    Ctrl -->|執行程序 + CT| Sender
```

---

## 2. 模組劃分與職責邊界

| 模組代號 | 專案位置 | 核心類別 / 檔案 | 職責邊界 | 依賴方向 |
|---|---|---|---|---|
| **M1** | `Core` + `App` | `CoPilotArbitrator`、`HumanInputMonitor`、`WindowsInputSender`（強化） | 偵測實體鍵鼠輸入、過濾 `0x4150494C` 合成輸入、管理 4 狀態轉換與倒數、確保每次 `SendInput` 寫入魔數且可毫秒級中止。 | `App -> Core`；`CoPilotArbitrator` 不依賴任何 Win32 API（時間透過 `TimeProvider` 注入）。 |
| **M2** | `Core` + `Vision` | `IResourceTargetProvider`、`UserAnchoredMinimapTargetProvider`、`BuildFootprintScanner`、`SelectionPanelDiff` | 管理資源小地圖錨點（`Alt+1~4` 設定與持久化）；提供建屋綠色預覽框掃描與命令面板選取變化判定。 | `Vision -> Core`；兩者皆為純資料演算法，直接操作 BGRA `ReadOnlySpan<byte>`。 |
| **M3** | `Core` | `RuntimeMaintenancePlanner`、`GameActionRegistry`（擴充）、`GameActionProcedures`（擴充） | 實作 ADR 0021 確定性經濟維護決策（`BuildHouse` > `QueueVillager` > `AdvanceAge` > `Gather*`），補齊 `GatherFood/Wood/Gold` 與 `AdvanceAge` 程序建構器與 `MinimapRightClick` 步驟型別。 | 僅依賴 `AgePilot.Core` 內部型別。 |
| **M4** | `App` | `AutomationController`（重構）、`LiveCoachService`（小幅接線） | 整合 `CoPilotArbitrator`、ADR 0020 帳本與 ADR 0021 優先序；支援 `EnableLocalPlanning == false` 獨立經濟運作；實作 `Yielded` 保留背景對帳 vs `HardStopped` 強制停止語意。 | `App -> Core, Vision, Infrastructure`。 |
| **M5** | `App` | `ControlFrameWindow`、`StatusPillWindow`、`WindowCaptureExclusion`、`OverlayWindow`（補 Exclusion）、`DashboardWindow`（設定 UI） | 提供 Claude-in-Chrome 風格全螢幕發光邊框、120ms 目標預覽圈、不搶焦點狀態膠囊與一鍵直停；所有覆蓋視窗套用 `WDA_EXCLUDEFROMCAPTURE`。 | `App -> Core`（訂閱 `CoPilotArbitrator` 與 `AutomationController` 快照）。 |
| **M6** | `Vision` + `config` | `HudProfile`（選用欄位）、`config/hud/aoe2de-zh-tw-1920x1080-50.json`、`WindowsGdiFrameCapture`（GDI 資源重用） | 擴充選用 HUD 區域定義（向後相容）、提供 1080p 比例對應設定檔、降低每幀 GDI 配置開銷。 | `Vision -> Core`。 |
| **M7** | `Tests` | `tests/AgePilot.Tests/Program.cs` 及專屬測試檔案 | 保留既有 29 項測試並新增 M1–M6 全覆蓋單元與跨模組整合測試。 | `Tests -> Core, Vision, Infrastructure`。 |

---

## 3. 核心資料流與狀態機流向

### 3.1 仲裁狀態機（`CoPilotArbitrator`）

```mermaid
stateDiagram-v2
    [*] --> HardStopped
    HardStopped --> ArmedIdle: 使用者啟動 (Ctrl+F10 / Dashboard 開關)
    ArmedIdle --> Active: 遊戲在前景且無暫停、無阻斷
    Active --> Yielded: 偵測到實體鍵盤或滑鼠移動 >= 15px / 點擊
    ArmedIdle --> Yielded: 偵測到實體鍵盤或滑鼠移動 >= 15px / 點擊
    Yielded --> Yielded: 持續收到實體輸入 (重設計時器)
    Yielded --> Active: 靜默期滿 (鍵盤 1500ms / 滑鼠 3000ms) 且遊戲仍可執行
    Yielded --> ArmedIdle: 靜默期滿但遊戲暫停 / 失焦
    Active --> ArmedIdle: 遊戲暫停 / 失焦 / 滑鼠能力失效
    ArmedIdle --> HardStopped: Ctrl+F12 / 膠囊一鍵「停止」
    Active --> HardStopped: Ctrl+F12 / 膠囊一鍵「停止」
    Yielded --> HardStopped: Ctrl+F12 / 膠囊一鍵「停止」
```

### 3.2 單一控制週期資料流（`AutomationController.TryRunFromUpdate`）

1. **前置對帳（任何非 `HardStopped` 狀態皆執行，含 `Yielded`）**：
   - `ReconcilePendingTasks(update)`：對既有 `_pendingTasks` 執行 `ActionOutcomeVerifier.Evaluate`，在背景標記 `Completed` 或 `Failed`。
   - 若處於 `_awaitingAcceptance` 且當前非 `HardStopped`，同樣檢查 `ActionOutcomeVerifier.Evaluate`，確認受理後移入 `_pendingTasks`。
2. **仲裁閘門檢查**：
   - 呼叫 `_arbitrator.Refresh(now, gameReady)` 推進倒數。
   - 若狀態為 `HardStopped`、`Yielded` 或 `ArmedIdle`，立即返回（絕不送出輸入）。
   - 若 `_executionTask` 仍在執行中或 `_awaitingAcceptance` 尚未結案，直接返回（ADR 0021：進行中短輸入程序優先）。
3. **ADR 0021 決策來源選擇**：
   - **優先級 1（LLM Immediate Action）**：當 `settings.EnableLocalPlanning == true` 且 `update.Plan?.VisualDecision` 為有效非 `Observe`/`Wait` 決策且未重複時，透過 `GameActionRegistry.TryBuild` 建構程序。
   - **優先級 2（Runtime Maintenance）**：若無有效 LLM 動作（或 `EnableLocalPlanning == false`），且 `settings.EnableRuntimeMaintenance == true`，呼叫 `RuntimeMaintenancePlanner.SelectNext(state, pendingTasks, settings, targetProvider, mapContext)` 產生確定性經濟動作。
4. **兩段式安全執行（以 `BuildHouse` 為例）**：
   - 執行前檢查 `_arbitrator.State == CoPilotState.Active`。
   - 送出選取閒置村民熱鍵（`.`）前，先以 `SelectionPanelDiff` 記錄 `CommandPanelRegion` 基準；若選取後面板無變化且無法確認選到村民，則安全中止（避免對空地按 `Q > Q`）。
   - 進入建築放置模式（`Q > Q`）後，透過 `BuildFootprintScanner` 對最新一幀（或短等待後的擷取幀）掃描候選點，找出綠色可建造預覽框比例最高的點；若找不到有效綠框，送出 `Esc` 取消並回報阻擋，絕不盲點。
   - 任何滑鼠點擊前通知 `ControlFrameWindow` 顯示 120ms 目標預覽圈；等待期間若 `_arbitrator` 轉為 `Yielded`，立即取消點擊並退出。
5. **收尾與帳本登記**：
   - `WindowsInputSender.TryExecuteProcedure` 成功完成後，建立 `AwaitingAcceptance`（沿用既有 ADR 0020 流程），通知 `LiveCoachService.ReportExecutionEvent`。
   - 若中途因人類介入被取消（`OperationCanceledException` / 中止回傳），記錄 `copilot.yielded_mid_action`，不標記為程式故障，待自動恢復後由最新 `GameState` 重新決策。

---

## 4. 關鍵相容性與風險緩解

| 風險項目 | `llm` 分支現況 | 本設計緩解方案 |
|---|---|---|
| DirectInput 忽略 VirtualKey | `WindowsInputSender` 已使用 `KEYEVENTF_SCANCODE = 0x0008` | **嚴格保留** `MapVirtualKey` + `KEYEVENTF_SCANCODE`，僅補寫 `ExtraInfo = 0x4150494C` 與取消點檢查。 |
| 覆蓋視窗污染畫面擷取或 VLM | `OverlayWindow` 未設 `WDA_EXCLUDEFROMCAPTURE` | 建立共用 `WindowCaptureExclusion.Apply(Window)`，在 `SourceInitialized` 強制呼叫 `SetWindowDisplayAffinity(hwnd, 0x00000011)`，涵蓋 `ControlFrameWindow`、`StatusPillWindow`、`OverlayWindow`。 |
| 點擊膠囊「停止」搶走遊戲焦點 | WPF 視窗預設點擊會啟動焦點 | `StatusPillWindow` 套用 `WS_EX_NOACTIVATE` + `WM_MOUSEACTIVATE` 回傳 `MA_NOACTIVATE`，且按「停止」直接呼叫 `CoPilotArbitrator.HardStop()`，不跳 `MessageBox`。 |
| 玩家介入後背景任務誤判失敗 | `AutomationController.Disable()` 會把所有 `_pendingTasks` 標為 `Failed` | 區分 `Yield()`（僅取消 `_executionCancellation`，保留 `_pendingTasks` 繼續背景對帳）與 `HardStop()`（取消輸入並停止自動派工）。 |
| `CapturedFrame` 並發讀取資料競爭 | `VisualPromptComposer` 可能在背景讀取 `Frame.BgraPixels` | `WindowsGdiFrameCapture` 僅重用 GDI `memoryDc` 與 `bitmap`（尺寸相同時），每次仍回傳獨立的 `byte[]`（避免背景執行緒讀到覆寫中像素）。 |
| `HudProfile` 變更破壞現有 29 測試 | `BattlefieldRegion` 為必填，測試依賴既有名稱 | `IdleVillagerRegion` 與 `GlobalQueueRegion` 均設為可選 `NormalizedRect? = null`，所有現有 JSON 與測試零修改即通過。 |
