# Coding Agent 執行交接提示詞（直接複製貼上使用）

請嚴格依照本專案 `doc/` 目錄下的分段設計文件執行重構，**不得自行更改架構、介面簽章、常數或預設門檻**：

1. 先閱讀以下三份基準文件：
   - `doc/proposal.md`
   - `doc/high-level-design.md`
   - `doc/detailed-design.md`
2. 依 `doc/tasks/progress.md` 的模組順序（`01` → `02` → `03` → `04` → `05` → `06` → `07`）逐一實作對應子任務文件 `doc/tasks/<module>.md`。
3. 硬性要求：
   - 禁止自行裁量或替換設計；若實作中發現 `doc/detailed-design.md` 與現有程式碼有缺漏或矛盾，必須先停止並回報，不可擅自改介面契約。
   - 維持 `Directory.Build.props` 的 `net8.0-windows` 與 `<TreatWarningsAsErrors>true</TreatWarningsAsErrors>`，禁止新增 NuGet 套件。
   - 每完成一個模組即執行 `dotnet build AgePilot.sln` 確認 0 Warning、0 Error，並更新 `doc/tasks/progress.md` 與對應模組任務檔的勾選狀態。
   - 全部 7 個模組完成後，執行：
     ```powershell
     dotnet build AgePilot.sln
     dotnet run --project tests/AgePilot.Tests
     ```
   - 最後彙整所有新增／修改／刪除檔案清單、建置結果與測試通過總數回報。
