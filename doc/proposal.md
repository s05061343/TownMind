# Stage 1：需求分析（Proposal）— TownMind 經濟助手即時介入與自動接手改造（`llm` 分支基線）

- **目標專案**：`https://github.com/s05061343/TownMind`
- **目標分支與基線 Commit**：`llm`（基線 `9240232de075c81caa8bacd32b38277121b87c24`）
- **文件版本**：v2.0（依 `llm` 分支現況重編，取代先前誤以 `main` 分支為基線之舊版 `doc/`）
- **文件狀態**：已確認（4 項開放決策已由使用者定案，Coding Agent 不得自行變更）

---

## 1. 背景與核心痛點（基於 `llm` 分支現況）

`llm` 分支已建立完整的底層基礎建設：
- **遊戲鍵盤/滑鼠輸入**：`config/game-hotkeys/aoe2de-tom.json`（`verified: true`）、`GameHotKeyBindings`、`GameKeySequenceParser`（步驟分隔符號為 `>`）、`WindowsInputSender`（使用 `KEYEVENTF_SCANCODE = 0x0008` 確保 DirectInput 相容）與 `MouseCapabilitySession`。
- **非阻塞任務帳本（ADR 0020）**：`AutomationController` 已具備 `_awaitingAcceptance` 短期受理視窗、`ActionOutcomeVerifier` 結果驗證與 `_pendingTasks` 背景追蹤，避免長耗時指令（產村 25 秒、蓋房 25 秒）卡死控制迴圈。
- **決策權層級定義（ADR 0021）**：已定義「安全停止 / 使用者介入 > 進行中短輸入程序 > 有效 LLM Immediate Action > Runtime Maintenance 候選 > Observe / Wait」。
- **VLM 規劃管線**：`StrategyEngine`、`LlamaServerPlanner`（`Qwen3VL-8B-Instruct`）、`VisualPromptComposer`、`PanelHashTracker` 與 `MinimapAnalyzer`。

但對「**人類玩家隨時接管、放手自動續跑的即時經濟助手**」目標而言，目前仍有以下關鍵缺口：

1. **缺乏人類輸入仲裁（Human-in-the-Loop Arbitration）**：
   - `WindowsInputSender` 尚未標記合成輸入（`ExtraInfo` 未設魔數），系統無法區分「玩家自己動滑鼠/按鍵盤」與「程式送出的輸入」。
   - `AutomationController` 目前只有開（`Enabled`）與關（`Disabled`）；呼叫 `Disable()` 時會把所有背景 `_pendingTasks` 一併標記為 `Failed`，無法做到「玩家介入時立刻讓出（`Yielded`）、背景既有已受理任務照常追蹤、玩家停手後自動接手（`Active`）」。
2. **ADR 0021 的 Runtime Maintenance 尚未落地，且過度綁定 LLM**：
   - `AutomationController.TryRunFromUpdate` 目前僅消費 `update.Plan?.VisualDecision`。若未啟動本機 `llama-server`（或 `EnableLocalPlanning == false`），或 LLM 處於推理延遲期間，經濟維護（產村、蓋房、派閒置村民）完全停擺。
   - `GameActionRegistry` 中的 `GatherFood`、`GatherWood`、`GatherGold`、`AdvanceAge` 目前皆為未實作（`return false`）；`TryBuildHouse` 僅使用 6 個硬編碼固定點（`HousePlacementCandidates`），未偵測建築綠色預覽框，在樹木或既有建築阻擋時容易失敗。
3. **控制視覺回饋缺乏 Claude-in-Chrome 級別的即時掌控感**：
   - 現有 `OverlayWindow` 為傳統靜態建議卡片，沒有「全螢幕呼吸發光邊框（執行中明確提示、讓出時瞬退）」、沒有「點擊前 120ms 目標預覽圈」、也沒有「頂部置中不搶焦點且一鍵直停（無確認視窗）的浮動狀態膠囊」。
   - 現有覆蓋視窗未強制套用 `SetWindowDisplayAffinity(hwnd, WDA_EXCLUDEFROMCAPTURE)`，存在被畫面擷取或 VLM 截圖反讀到自家 UI 的風險。
4. **解析度設定檔僅覆蓋 1440p**：
   - 現有 `config/hud/aoe2de-zh-tw-2560x1440-50.json` 僅支援 2560×1440，尚未提供 1920×1080 比例對應檔。

---

## 2. 專案目標（Goals）

1. **零延遲人類優先權（Human-First Arbitration）**：
   - 玩家隨時移動滑鼠超過死區（預設 `15px`）或按下任何實體按鍵，系統須在 **≤ 50ms** 內中止當前輸入程序並切換至 `Yielded`。
   - `Yielded` 狀態下不得送出任何鍵盤或滑鼠輸入，但 **保留** ADR 0020 帳本中已受理（`Accepted`）的背景 `_pendingTasks` 繼續對帳，避免玩家介入導致重複派工。
   - 玩家停止操作達靜默門檻（鍵盤 `1500ms`、滑鼠 `3000ms`）後自動回到 `Active`，從最新一幀 `GameState` 重新評估決策，絕不續跑中斷前的殘留步驟。
2. **完整落地 ADR 0021 Runtime Maintenance（可獨立於 LLM 運作）**：
   - 即使 `EnableLocalPlanning == false` 或 LLM 離線，經濟助手仍能穩定執行：`QueueVillager`、`BuildHouse`（升級為動態綠色預覽框掃描）、`GatherFood` / `GatherWood` / `GatherGold`（小地圖錨點右鍵派遣）。
   - 當 `EnableLocalPlanning == true` 且 LLM 有有效 `VisualDecision` 時，嚴格遵守 ADR 0021 優先序（LLM Immediate Action 優先於 Runtime Maintenance，但仍受 `CoPilotArbitrator` 與安全狀態檢查約束）。
3. **Claude-in-Chrome 風格控制 UX**：
   - 全螢幕點擊穿透發光邊框（`ControlFrameWindow`）+ 點擊前 120ms 目標預覽圈。
   - 頂部置中不搶焦點浮動狀態膠囊（`StatusPillWindow`），顯示狀態、目前動作或自動接手倒數，並提供一鍵「停止」按鈕（直接進入 `HardStopped`，不跳確認彈窗）。
   - 所有覆蓋視窗套用 `WDA_EXCLUDEFROMCAPTURE = 0x00000011`，確保 `PrintWindow` / 畫面擷取完全免疫自家 UI 污染。
4. **保留 `llm` 分支既有資產零破壞**：
   - 完整保留 `Qwen3VL` / `StrategyEngine` / `LlamaServerPlanner` / `VisualPromptComposer` / `MinimapAnalyzer` / `ActionOutcomeVerifier` / `aoe2de-tom.json` / `KEYEVENTF_SCANCODE` 與現有 29 項自動化測試，全部通過且零編譯警告（`TreatWarningsAsErrors=true`）。

---

## 3. 範圍界定（In Scope / Out of Scope）

### In Scope（本次必須實作）
1. **輸入仲裁與合成輸入辨識（M1）**：
   - `CoPilotArbitrator` 四狀態機：`HardStopped`、`ArmedIdle`、`Active`、`Yielded`。
   - `HumanInputMonitor`（Win32 Low-Level Hook `WH_MOUSE_LL` + `WH_KEYBOARD_LL`），透過 `dwExtraInfo == 0x4150494C` 過濾程式合成輸入。
   - `WindowsInputSender` 保留 `KEYEVENTF_SCANCODE`，於每筆 `SendInput` 寫入 `SyntheticInputMagicTag`，並在每一步操作前檢查 `CancellationToken` 與中斷條件。
2. **資源目標抽象與動態建屋偵測（M2）**：
   - **已定案決策 #1（方案 C）**：定義 `IResourceTargetProvider` 介面；本次實作 `UserAnchoredMinimapTargetProvider`，透過全域熱鍵 `Alt+1`（食物）、`Alt+2`（木材）、`Alt+3`（黃金）、`Alt+4`（石頭）紀錄游標所在的小地圖正規化座標（持久化於本機設定檔），未來可直接替換為本機 ONNX / 視覺偵測實作而無須修改控制器或規劃器。
   - 實作 `BuildFootprintScanner`：進入蓋房放置模式後，掃描戰場區域（`BattlefieldRegion`）候選點並比對綠色可建造預覽像素比例，取代原本盲點 6 個硬編碼點；並搭配命令面板選取變化偵測（`SelectionPanelDiff`，重用 `HudProfile.CommandPanelRegion`）避免在未選到村民時空按熱鍵。
3. **ADR 0021 Runtime Maintenance 與經濟動作補齊（M3）**：
   - **已定案決策 #2**：核心經濟動作範圍為 `QueueVillager`、`BuildHouse`、`GatherFood`、`GatherWood`、`GatherGold`；`AdvanceAge` 實作動作流程但由設定開關 `EnableAutoAgeUp`（預設 `false`）控制，僅在使用者明確開啟時啟用。
   - 實作 `RuntimeMaintenancePlanner`（確定性經濟規則優先序：`BuildHouse` > `QueueVillager` > `AdvanceAge`（選配） > `GatherFood/Wood/Gold`）。
   - 擴充 `ProcedureStepKind` 支援小地圖右鍵（`MinimapRightClick`）以執行閒置村民派遣。
4. **控制器與 ADR 0020 帳本整合（M4）**：
   - 改造 `AutomationController` 整合 `CoPilotArbitrator`、ADR 0021 決策權仲裁、`RuntimeMaintenancePlanner` 與既有的 `_awaitingAcceptance` / `_pendingTasks` 帳本。
   - 實作 `Yielded`（保留已受理 `_pendingTasks`、取消進行中輸入）與 `HardStopped`（強制中止並清空未決受理）之差異化行為。
5. **Claude-in-Chrome 風格控制 UI（M5）**：
   - 新增 `ControlFrameWindow`（全螢幕點擊穿透、`#E87B35` 橘色呼吸邊框、120ms 目標預覽圈）與 `StatusPillWindow`（頂部置中 `WS_EX_NOACTIVATE`、狀態燈號、動作文字/倒數、一鍵直停按鈕）。
   - 所有覆蓋視窗（含既有 `OverlayWindow`）套用 `SetWindowDisplayAffinity(hwnd, 0x00000011)`。
   - 在 `DashboardWindow` 新增經濟助手與仲裁參數設定控制項。
6. **解析度設定檔與擷取資源優化（M6）**：
   - **已定案決策 #4**：保留 `2560×1440` zh-TW HUD 50% 為正式回歸基準，新增 `config/hud/aoe2de-zh-tw-1920x1080-50.json`（等比例映射，註明待實機 1080p 截圖微調）。
   - `HudProfile` 新增可選欄位 `IdleVillagerRegion` 與 `GlobalQueueRegion`（向後相容）。
   - `WindowsGdiFrameCapture` 重用相容 DC / Bitmap 並實作 `IDisposable`，減少每幀 GDI 物件建立/銷毀開銷。
7. **自動化測試與驗證（M7）**：
   - 保留現有 29 項測試全數通過，並新增覆蓋仲裁狀態機、資源錨點、綠色建築框掃描、Runtime Maintenance、帳本讓出語意與 1080p Profile 驗證之單元與整合測試。

### Out of Scope（明確排除，Coding Agent 嚴禁擅自實作）
- 修改城鎮中心集結點（TC Gather Point）。
- 房屋以外的其他經濟建築（伐木場、採礦營地、磨坊、農田、市集、兵工廠等）。
- 軍事單位微操、斥候自動探索、外交或聊天自動回覆。
- 記憶體讀取、DLL 注入或任何侵入式遊戲修改（維持 100% 非侵入式畫面擷取 + 合法作業系統輸入）。
- 訓練或打包新的 ONNX 視覺模型（本次僅完成 `IResourceTargetProvider` 介面與 `UserAnchoredMinimapTargetProvider`）。

---

## 4. 已確認之系統預設參數（不可任意更動）

| 參數名稱 | 預設值 | 說明 |
|---|---|---|
| `KeyboardResumeDelayMs` | `1500` | 鍵盤實體輸入後自動恢復延遲（毫秒） |
| `MouseResumeDelayMs` | `3000` | 滑鼠實體移動/點擊後自動恢復延遲（毫秒） |
| `MouseInterruptDeadzonePx` | `15` | 判定為人類移動滑鼠的歐氏距離門檻（像素） |
| `EnableAutoAgeUp` | `false` | 是否允許經濟助手自動點擊升級時代 |
| `EnableRuntimeMaintenance` | `true` | 是否啟用確定性經濟維護迴圈（即使 LLM 離線仍可運作） |
| `HardStopHotKey` | `Ctrl+F12` | 緊急硬停止全域熱鍵（複用 `AutomationStopHotKey`，不跳確認窗） |
| `AnchorFoodHotKey` | `Alt+1` | 紀錄游標所在小地圖位置為食物錨點 |
| `AnchorWoodHotKey` | `Alt+2` | 紀錄游標所在小地圖位置為木材錨點 |
| `AnchorGoldHotKey` | `Alt+3` | 紀錄游標所在小地圖位置為黃金錨點 |
| `AnchorStoneHotKey` | `Alt+4` | 紀錄游標所在小地圖位置為石頭錨點 |
| `TargetPreviewDurationMs` | `120` | 執行滑鼠點擊前在目標座標顯示預覽圈的時間（毫秒） |
| `SyntheticInputMagicTag` | `0x4150494C` (`"APIL"`) | 寫入 Win32 `INPUT.dwExtraInfo` 之魔數 |

---

## 5. 驗收標準（Acceptance Criteria）

1. **建置與既有回歸零破壞**：
   - `dotnet build AgePilot.sln` 0 Error、0 Warning（`TreatWarningsAsErrors=true`）。
   - `dotnet run --project tests/AgePilot.Tests/AgePilot.Tests.csproj` 原有 29 項 + 本次新增測試全數 `PASS`。
2. **仲裁即時性與安全性**：
   - 模擬人類鍵盤或滑鼠移動 ≥ `15px` 時，`CoPilotArbitrator` 立即轉為 `Yielded` 並觸發進行中 `CancellationToken`；合成輸入（`dwExtraInfo == 0x4150494C`）與 < `15px` 微抖動不觸發讓出。
   - `Yielded` 期間 `_pendingTasks` 既有已受理項目不會被標記為 `Failed`，仍正常透過 `ActionOutcomeVerifier` 對帳。
   - 停止輸入滿 `1500ms`（鍵盤）或 `3000ms`（滑鼠）後自動回到 `Active` 並依最新 `GameState` 重新規劃。
   - 按下 `Ctrl+F12` 或點擊膠囊「停止」按鈕後立即進入 `HardStopped`，不跳確認視窗，且不會自動恢復。
3. **經濟維護與資源錨點**：
   - 在 `EnableLocalPlanning == false` 下，系統可獨立產出 `BuildHouse`、`QueueVillager`、`GatherFood/Wood/Gold` 動作（缺錨點時 `Gather*` 安全略過不報錯）。
   - `BuildFootprintScanner` 在合成測試影像中能準確選出綠色像素比例最高的有效點，無綠框時安全回退不亂點。
4. **覆蓋 UI 隔離性**：
   - `ControlFrameWindow`、`StatusPillWindow`、`OverlayWindow` 建立 `Hwnd` 後均呼叫 `SetWindowDisplayAffinity(hwnd, 0x00000011)`；`ControlFrameWindow` 全程點擊穿透，`StatusPillWindow` 點擊「停止」不搶走遊戲視窗焦點。
5. **1080p 設定檔合法性**：
   - `HudProfileLoader.Load("config/hud/aoe2de-zh-tw-1920x1080-50.json")` 通過 `Validate()`（含必填 `BattlefieldRegion` 與所有 `HudField`）。
