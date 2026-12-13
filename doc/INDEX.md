# AgePilot 文件索引

本檔案是專案文件記憶的唯一入口。實作時先依任務選讀相關文件，不需要一次載入全部內容。

## 執行基準

| 文件 | 用途 | 何時讀取 |
|---|---|---|
| [AgePilot_Project_Plan_v2.md](AgePilot_Project_Plan_v2.md) | 目前產品範圍、Gate、里程碑與驗收基準 | 規劃功能、調整階段或驗收時 |
| [PRIVACY.md](PRIVACY.md) | 本機資料、無上傳與刪除方式 | 資料保存、Telemetry 或公開發佈時 |
| [business/vision-spike.md](business/vision-spike.md) | Phase 0 業務規則、支援矩陣與完成定義 | Capture、ROI、OCR、Observation 工作 |
| [business/public-alpha-release.md](business/public-alpha-release.md) | Public Alpha 軟體交付、產物與人工 Gate | 發佈前驗收、封裝與剩餘實機證據 |
| [business/verification-2026-08-09.md](business/verification-2026-08-09.md) | 自動測試、Vision／Replay 數據與未通過項目 | 評估 Gate 證據或比較效能回歸時 |
| [business/policy-review-2026-08-09.md](business/policy-review-2026-08-09.md) | 官方政策來源、非侵入式技術邊界與發佈限制 | 公開發佈、功能邊界或政策複查時 |
| [architecture/rts-runtime-architecture-proposal-v2.md](architecture/rts-runtime-architecture-proposal-v2.md) | RTS Runtime Architecture Proposal v2；Decision Authority、Observation、Dispatch Safety、Camera／Actor／Grounding Gate 與 RTS-A～RTS-I 候選路線 | 規劃 RTS Runtime 時；本文件是 Draft Proposal，不是 Accepted 實作基準 |
| [decisions/0001-normalized-roi.md](decisions/0001-normalized-roi.md) | 標準化 ROI 與 Anchor 校正的架構決策 | 修改 HUD 定位或解析度支援時 |
| [decisions/0002-local-paddleocr.md](decisions/0002-local-paddleocr.md) | 本機 PaddleOCR runtime、模型與替換邊界 | OCR 引擎、套件或部署工作 |
| [decisions/0003-sqlite-session-persistence.md](decisions/0003-sqlite-session-persistence.md) | Session、Snapshot、Recommendation event 與隱私邊界 | 歷史資料、報告或 DB schema 工作 |
| [decisions/0004-user-controlled-input-automation.md](decisions/0004-user-controlled-input-automation.md) | 真人席位的非侵入式控制後端、自動模式與停止邊界 | 修改自動操作、熱鍵、滑鼠或控制後端時 |
| [decisions/0005-generic-economic-agent.md](decisions/0005-generic-economic-agent.md) | 通用世界辨識、21 人經濟規劃、目標驗證與確認閉環 | 修改資源辨識、建築、升級或經濟狀態機時 |
| [decisions/0006-static-game-data.md](decisions/0006-static-game-data.md) | 唯讀解析 AOE2 DE 靜態資料、版本快取與即時狀態邊界 | 修改遊戲資料匯入、單位／科技映射或快取時 |
| [decisions/0007-local-llm-escalation.md](decisions/0007-local-llm-escalation.md) | Local LLM 的低頻異常升級、輸出白名單與效能邊界 | 規劃或實作 Local LLM 判斷時 |
| [decisions/0008-unified-local-llm-planner.md](decisions/0008-unified-local-llm-planner.md) | 統一 GamePlan、Qwen3 本機 runtime、小地圖上下文與安全邊界 | 修改提示、規劃或未來自動執行時 |
| [decisions/0009-gameplan-development-executor.md](decisions/0009-gameplan-development-executor.md) | GamePlan 唯一執行來源、發展閉環、Preview／Armed 與安全 Gate | 修改自動發展、建築、科技或執行狀態機時 |
| [decisions/0010-mouse-only-game-control.md](decisions/0010-mouse-only-game-control.md) | 遊戲內純滑鼠控制、命令格位校準與逐步確認 | 修改自動操作、VLM 工具或輸入後端時 |
| [decisions/0011-hierarchical-event-driven-planning.md](decisions/0011-hierarchical-event-driven-planning.md) | 大／中／小階層計畫、事件式局部重算與玩家目標時代 | 修改 LLM 決策層級、計畫生命週期或重算觸發時 |
| [decisions/0012-window-capture-and-foreground-focus.md](decisions/0012-window-capture-and-foreground-focus.md) | PrintWindow 視窗截圖與送出滑鼠前的前景恢復邏輯 | 修改截圖後端、Overlay 視窗樣式或滑鼠前景檢查時 |
| [decisions/0013-scoped-decision-schema-and-legacy-cleanup.md](decisions/0013-scoped-decision-schema-and-legacy-cleanup.md) | 依範圍限定的階層決策 schema、凍結父層邊界改由結構強制、清除舊版扁平計畫殘留 | 修改 LLM 規劃 schema／prompt、`GamePlan` 結構或視覺輸入圖片時 |
| [decisions/0014-panorama-coordinate-grid-and-notapplicable-fix.md](decisions/0014-panorama-coordinate-grid-and-notapplicable-fix.md) | 全景圖／小地圖座標網格輔助、`PreviousActionResult.NotApplicable` fail-closed 處理（已由 ADR 0015 取代） | 追溯座標網格與 NotApplicable 處理的歷史決策時 |
| [decisions/0015-game-action-registry.md](decisions/0015-game-action-registry.md) | 具名遊戲動作註冊表、程式化結果驗證、放寬遊戲快捷鍵；action 唯一決策權已由 ADR 0021 修訂 | 修改動作詞彙、Registry、輸入後端或動作確認機制時；決策權另讀 ADR 0021 |
| [decisions/0017-ocr-retry-and-no-frame-persistence.md](decisions/0017-ocr-retry-and-no-frame-persistence.md) | OCR 失敗重試、人口成對確認、不保存遊戲畫面與人口 Gate | 修改 OCR 快取、人口觀測、房屋決策或本機資料保存時 |
| [decisions/0018-event-driven-vlm-image-pipeline.md](decisions/0018-event-driven-vlm-image-pipeline.md) | VLM lazy encoding、battlefield crop、條件式 panel、immutable preset 與 Promotion Gate | 修改 VLM 圖片組成、token budget、panel hash、telemetry 或 A/B benchmark 時 |
| [decisions/0019-compact-gameplan-v2.md](decisions/0019-compact-gameplan-v2.md) | Compact GamePlan v2、scope token budget、deterministic presentation adapter 與 contract A/B Gate；action 唯一性已由 ADR 0021 修訂 | 修改 LLM contract／formatter／promotion 時；Immediate Action 語意另讀 ADR 0021 |
| [decisions/0020-nonblocking-rts-task-ledger.md](decisions/0020-nonblocking-rts-task-ledger.md) | RTS 原子命令的 Issued／Accepted／ObservedCompleted、非阻塞 task ledger 與持續重新規劃 | 修改 automation dispatch、pending task、動作完成語意、planner pending context 或生產佇列時 |
| [decisions/0021-rts-decision-authority.md](decisions/0021-rts-decision-authority.md) | LLM Strategy／Policy、受授權 Runtime Maintenance、transitional Immediate Action 的權責、優先級、取消規則與使用者授權交集；修訂 ADR 0015／0019 | 修改 StrategyPolicy、Runtime candidate、CompactGamePlan.action、action arbitration 或 autonomous maintenance 時 |
| [guides/running-phase0.md](guides/running-phase0.md) | 建置、參考圖 OCR、即時單幀掃描與已知限制 | 執行或驗證目前程式時 |
| [brand/branding.md](brand/branding.md) | 老鷹徽章、色彩、使用規則與資產重建方式 | 修改 UI、封裝、網站或發佈素材時 |

## 經濟助手改造（`llm` 分支，Stage 1–4）

| 文件 | 用途 | 何時讀取 |
|---|---|---|
| [proposal.md](proposal.md) | Stage 1 需求範圍、已定案預設參數與 Out of Scope 紅線 | 確認功能邊界或預設值時 |
| [high-level-design.md](high-level-design.md) | Stage 2 架構分層、模組職責、狀態機與資料流 | 修改模組邊界或跨模組流程時 |
| [detailed-design.md](detailed-design.md) | Stage 3 類別簽章、資料模型、Win32 常數、演算法常數與錯誤處理（實作契約） | 實作任一 M1–M7 模組前必讀 |
| [tasks/progress.md](tasks/progress.md) | Stage 4 全局任務進度、依賴與驗收門檻 | 每次開工與交接時 |
| [AGENT_HANDOFF_PROMPT.md](AGENT_HANDOFF_PROMPT.md) | 交接給 Coding Agent 的執行規則與禁止事項 | 交接或跨工具接續時 |

## 參考資料

| 文件 | 用途 |
|---|---|
| [AgePilot_Project_Plan.md](AgePilot_Project_Plan.md) | 初始完整構想；僅供歷史與長期願景參考 |
| [Snipaste_2026-08-09_16-28-36.jpg](Snipaste_2026-08-09_16-28-36.jpg) | 2560×1440、全螢幕、繁中、HUD 50% 設定證據 |
| [Snipaste_2026-08-09_16-29-15.jpg](Snipaste_2026-08-09_16-29-15.jpg) | Phase 0 遊戲 HUD 校正參考圖 |
| [../testdata/screenshots/manifest.json](../testdata/screenshots/manifest.json) | 截圖樣本、環境與人工標註 ground truth |

## 文件維護規則

- 業務行為與程式碼必須在同一次變更中同步。
- 新增文件後必須加入本索引。
- 架構取捨使用 `doc/decisions/NNNN-title.md` 記錄。
- 支援環境、驗收數據與已知限制必須有證據，不可只寫「支援」。
