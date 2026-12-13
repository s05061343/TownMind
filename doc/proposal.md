# AgePilot / TownMind 經濟副駕駛需求規格書（Stage 1 — Proposal）

**狀態**：Confirmed（2026-12-13）  
**目標專案**：`AgePilot.sln`（`net8.0-windows`、`TreatWarningsAsErrors=true`）  
**核心定位**：《Age of Empires II: Definitive Edition》真人玩家席位的非侵入式經濟副駕駛。

---

## 1. 產品目標

將現有 `TownMind / AgePilot` 從「唯讀 OCR 教練＋半殘自動代打」重構為專注於**經濟輔助**的即時副駕駛：

1. **隨時中斷**：玩家在任何時刻動滑鼠或按鍵，助手立即中止當下未完成的輸入序列並讓出控制權，絕不搶遊戲焦點、不搶選取、不拉走戰場鏡頭。
2. **隨時介入繼續**：玩家停手超過冷卻門檻後，助手自動重新讀取最新遊戲畫面，無狀態重算當下最高優先權經濟動作並無縫接手，不重複執行玩家剛手動完成的操作。
3. **明確可視化控制回饋（類 Claude in Chrome）**：助手接管執行時，遊戲視窗四周顯示橘色呼吸發光邊框，頂部中央顯示極簡狀態膠囊（目前動作／恢復倒數＋一鍵急停按鈕），滑鼠點擊地圖前顯示 120ms 目標預告圈。

---

## 2. 範圍界定（Scope）

### 2.1 In Scope（本次必須完成）

1. **真人優先權仲裁機制**
   - 三態控制權狀態機：`HardStopped`（手動急停）、`Active`（武裝接管中）、`Yielded`（玩家操作中自動退讓）。
   - 被動只讀低階鍵鼠監聽（`WH_KEYBOARD_LL` / `WH_MOUSE_LL`），使用 `ExtraInfo` Magic Tag（`0x4150494C`）精準區分助手自身輸入與真人輸入，絕不攔截任何輸入、不記錄鍵盤字元。
   - 鍵盤序列與滑鼠操作每一步前皆檢查中斷旗標；滑鼠點擊完成後自動將游標歸位至介入前位置。
2. **Claude-in-Chrome 式雙視窗控制層**
   - `ControlFrameWindow`：貼齊 AOE2 視窗的全螢幕滑鼠穿透發光邊框視窗（`WS_EX_TRANSPARENT | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW`）＋點擊前 120ms 目標預告圈。
   - `StatusPillWindow`：貼齊 AOE2 頂部中央偏下的極簡狀態膠囊（`WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW`，不設穿透），顯示當下狀態與一鍵直接急停按鈕（不彈確認視窗）。
   - 所有覆蓋視窗（`OverlayWindow`、`ControlFrameWindow`、`StatusPillWindow`）皆套用 `SetWindowDisplayAffinity(hwnd, WDA_EXCLUDEFROMCAPTURE)`，防止畫面擷取拍到自身 UI。
3. **無狀態即時經濟決策**
   - **不斷村（`QueueVillager`）**：優先使用左上角全域佇列（Global Queue）模板比對確認 TC 是否正在生村；若尚未提供模板圖檔，退回 `14500ms` 冷卻節流（對應 1.7x 遊戲速度下 1 名村民約 14.7 秒）。預設改用 `Ctrl+Shift+H,Q`（全選 TC 不切鏡頭）。
   - **自動補房（`BuildHouse`）**：人口空間 `<= 2` 且木頭 `>= 25` 時觸發；按 `.` 後透過 `SelectionPanelRegion` 像素變化確認選到閒置村民，按 `B,Q` 後掃描 8 點螺旋座標並以遊戲內合法綠色地基預覽判定可建空地，無合法點則按 `Escape` 取消。
   - **派閒置村民採資源（`AssignIdleVillager`）**：讀取 HUD 閒置村民數；本期以小地圖熱鍵標記錨點（`Alt+1` 食、`Alt+2` 木、`Alt+3` 金、`Alt+4` 石）作為目標來源，並在 `AgePilot.Core` 定義 `IResourceTargetProvider` 抽象介面，預留未來抽換本機視覺偵測模型（如 ONNX/YOLO）而不更動規劃器與控制器。
   - **自動升時代（`AdvanceFeudal` / `AdvanceCastle`）**：保留為獨立可選開關 `EnableAutoAgeUp`，**預設關閉（`false`）**。
4. **基礎重構、效能修復與解析度支援**
   - 刪除無效 RGB 世界分析器（`GenericWorldAnalyzer`）、舊版 `AutomationPolicy`、`GenericEconomicPlanner` 與軍事自動循環。
   - 修復 `WindowsGdiFrameCapture` 每幀重複配置 14.7MB 緩衝區與 `LiveCoachService` `.ToArray()` 複製。
   - 接通 `Aoe2InstallationCatalog`，在 Dashboard 提供一鍵從 AOE2 安裝目錄匯入 `hotkeys.json`。
   - 將自動化控制迴圈完全移出 WPF UI 執行緒。
   - 正式驗收環境維持 `2560×1440` 繁中 HUD 50% 無邊框全螢幕，並同步提供 `config/hud/aoe2de-zh-tw-1920x1080-50.json` 等比例換算 Profile（在補齊 1080p 實機截圖回歸樣本前明確標示為等比例換算支援）。

### 2.2 Out of Scope（明確排除，禁止實作）

1. 軍事自動產兵循環、自動控兵、防守或進攻。
2. 自動修改 TC 集結點（Gather Point）。
3. 除房屋以外的經濟建築自動選址與建造（伐木場、採礦營地、磨坊、農田、市集、鐵匠鋪）。
4. Local LLM（ADR 0007 暫緩，不納入本次範圍）。
5. 任何侵入式手段（遊戲程序 Hook、DLL 注入、讀取遊戲記憶體、修改遊戲檔案或攔截封包）。
6. 新增第三方 NuGet 套件或更改 `TargetFramework`。

---

## 3. 已鎖定預設參數與約束

| 項目 | 鎖定值 | 說明 |
|---|---|---|
| `TargetFramework` | `net8.0-windows` | 維持 `Directory.Build.props`，`TreatWarningsAsErrors=true` |
| `KeyboardResumeDelayMs` | `1500` ms | 真人停手後恢復純鍵盤動作之延遲 |
| `MouseResumeDelayMs` | `3000` ms | 真人停手後恢復滑鼠動作之延遲 |
| `MouseInterruptDeadzonePx` | `15` px | 滑鼠移動防抖門檻（避免桌面微震誤觸退讓） |
| `VillagerQueueFallbackCooldownMs` | `14500` ms | 無全域佇列模板時之生村節流 |
| `EnableMouseEconomicActions` | `true` | 允許補房與派閒置村民 |
| `EnableAutoAgeUp` | `false` | 預設關閉自動升時代 |
| `AutomationStartHotKey` / `Stop` | `Ctrl+F10` / `Ctrl+F12` | 急停不彈確認視窗 |
| 小地圖資源標記熱鍵 | `Alt+1` / `2` / `3` / `4` | 依序標記 食 / 木 / 金 / 石 |
| 正式驗收基準環境 | `2560×1440` 繁中 HUD 50% | 無邊框全螢幕；另附 `1920×1080` 等比例換算 Profile |

---

## 4. 驗收標準

1. **即時中斷**：助手送出鍵盤序列或顯示 120ms 目標預告圈期間，真人按任意鍵、點擊滑鼠或移動滑鼠超過 15px，橘色邊框於 150ms 內熄滅，剩餘按鍵與滑鼠動作立即中止。
2. **無狀態恢復**：真人停手超過 `1500ms`（鍵盤）或 `3000ms`（滑鼠）後自動切回 `Active`，依最新畫面決定單一最高優先權動作，不重複執行玩家剛完成的動作。
3. **無自拍與零退化**：所有覆蓋視窗啟用 `WDA_EXCLUDEFROMCAPTURE`；既有 24/24 HUD 截圖回歸測試維持 100% 通過。
4. **建置與自動測試**：`dotnet build AgePilot.sln` 0 Warning、0 Error；`dotnet run --project tests/AgePilot.Tests` 全數通過。
