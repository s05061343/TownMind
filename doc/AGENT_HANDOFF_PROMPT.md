# TownMind 經濟助手改造 — Coding Agent 執行交接指令（`llm` 分支）

請直接複製以下內容交給本機 Coding Agent（Claude Code / Codex / Cursor 等）：

---

你是本專案（`TownMind`，目標分支為 `llm`）的實作工程師。請嚴格依照倉庫中 `doc/` 目錄下已核准的完整四階段設計文件，依序實作所有模組並通過全部測試。

### 必讀文件（開始寫任何程式碼前必須先完整閱讀）
1. `doc/proposal.md`（Stage 1：需求範圍、已定案預設參數、Out of Scope 紅線）
2. `doc/high-level-design.md`（Stage 2：架構分層、模組職責邊界、狀態機與資料流）
3. `doc/detailed-design.md`（Stage 3：所有類別簽章、資料模型、Win32 常數、演算法常數與錯誤處理）
4. `doc/tasks/progress.md` 與 `doc/tasks/01-*.md` 至 `doc/tasks/07-*.md`（Stage 4：逐模組最小可執行子任務與驗收清單）

### 嚴格執行規則（零自行裁量）
1. **確認分支**：開始前先確認目前位於 `llm` 分支（`git branch --show-current`），嚴禁刪除或破壞 `llm` 既有功能（`StrategyEngine`、`LlamaServerPlanner`、`Qwen3VL`、`ActionOutcomeVerifier`、`GameActionRegistry`、`MinimapAnalyzer`、`aoe2de-tom.json`、`KEYEVENTF_SCANCODE`）。
2. **禁止擅改介面契約與預設參數**：所有型別名稱、命名空間、方法簽章、常數值（如 `SyntheticInputMagicTag = 0x4150494C`、`WDA_EXCLUDEFROMCAPTURE = 0x00000011`、`KeyboardResumeDelayMs = 1500`、`MouseResumeDelayMs = 3000`、`MouseInterruptDeadzonePx = 15`、`EnableAutoAgeUp = false`、`TargetPreviewDurationMs = 120`）均以 `doc/detailed-design.md` 為準。
3. **禁止越界實作 Out of Scope**：不得實作 TC 集結點修改、房屋以外的經濟建築、軍事微操、或任何記憶體讀取/侵入式操作。
4. **逐模組推進與即時更新進度**：
   - 依序完成 **M1 → M2 → M3 → M4 → M5 → M6 → M7**。
   - 每完成一個模組，立即執行 `dotnet build AgePilot.sln`（本專案啟用 `TreatWarningsAsErrors=true`，必須 0 Error 0 Warning）與 `dotnet run --project tests/AgePilot.Tests/AgePilot.Tests.csproj`，確認全數通過後，勾選對應 `doc/tasks/<module>.md` 與 `doc/tasks/progress.md` 的完成項目，再進入下一模組。
5. **遇設計缺漏或矛盾時先回報**：若實作過程中發現 `doc/detailed-design.md` 與 `llm` 程式碼有未預期衝突，先回報具體檔案與行號並提出修正建議，勿私自更改契約。

請先確認目前分支與既有建置／測試狀態，然後從 **M1（`doc/tasks/01-arbitration-and-input-guard.md`）** 開始實作。
