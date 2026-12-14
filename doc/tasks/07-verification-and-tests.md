# M7：單元測試與跨模組整合驗收（`07-verification-and-tests.md`）

- **目標專案**：`AgePilot.Tests`
- **前置依賴**：M1、M2、M3、M4、M5、M6
- **對應規格**：`doc/detailed-design.md` §7

## 子任務清單

- [x] **T7.1 新增仲裁狀態機測試（M1）**
  - 於 `tests/AgePilot.Tests/Program.cs` 註冊並實作：
    1. `Arbitrator yields on human input and resumes after silence`（含 `FakeTimeProvider`、14px 死區忽略 vs 15px 觸發、1500ms 鍵盤 vs 3000ms 滑鼠、Max-Deadline 規則）。
    2. `Arbitrator hard stop never auto resumes`。

- [x] **T7.2 新增資源錨點、綠框掃描與面板變化測試（M2）**
  - 於 `tests/AgePilot.Tests/Program.cs` 註冊並實作：
    3. `Resource target provider persists and converts minimap points`。
    4. `Build footprint scanner selects green preview and rejects red`。
    5. `Selection panel diff detects unit selection change`。

- [x] **T7.3 新增經濟維護與動作註冊表測試（M3）**
  - 於 `tests/AgePilot.Tests/Program.cs` 註冊並實作：
    6. `Runtime maintenance prioritizes house over villager and respects age up flag`。
    7. `GameActionRegistry builds gather minimap right click and advance age`。

- [x] **T7.4 新增 1080p HUD 設定檔載入測試（M6）**
  - 於 `tests/AgePilot.Tests/Program.cs` 註冊並實作：
    8. `HudProfile 1080p loads and validates cleanly`。

- [x] **T7.5 執行完整建置與回歸驗證**
  - 執行 `dotnet build AgePilot.sln`，確認 0 Error、0 Warning（`TreatWarningsAsErrors=true`）。
  - 執行 `dotnet run --project tests/AgePilot.Tests/AgePilot.Tests.csproj`，確認 `37/37 tests passed.`。
  - 更新 `doc/tasks/progress.md` 所有項目為 `[x]`。

## 最終交付檢核
- [x] 確認未破壞 `llm` 既有 29 項測試與 `Qwen3VL` / `StrategyEngine` / `LlamaServerPlanner` / `aoe2de-tom.json` / `KEYEVENTF_SCANCODE`。
- [x] 確認未實作任何 Out of Scope 項目（TC 集結點、房屋以外建築、軍事微操、記憶體讀取）。
