# 首次送審文件的改寫來源

這個資料夾放首次送審定稿的來源與腳本。定稿在同一層的 `first-submission/`，對應的程式是送審版，也就是開發儲存庫提交 `d05abf29`
加上發布副本工具帶入的送審補充。來源原本只留在本機，使用者 2026-12-08 決定放進儲存庫，換機或重新 clone 之後仍改得了定稿（裁定 2026-12-08-57）。
首次送審文件的寫法見[首次送審的 SAT 文件](../../../../.agents/harness/sat-first-submission.md)。

2026-12-08 核對過，用這裡的來源產生的四份 Word 與兩份 Code Review 活頁簿，文字和定稿相同。比對的 Word 還沒經過 `Update-WordFields.ps1`，只差目錄還沒填入。
在發布副本的程式上重新執行 `Build-ReviewData.py`，產生的 `source/code-review.json` 也和這裡的相同。

## 和開發版腳本的差別

上一層的腳本與 `source/` 產生開發版的 `docs/SAT/`，寫的是開發版現在的程式。這裡的內容照送審版的程式寫，兩邊不能互相取代。

| 檔案 | 內容 |
|:---|:---|
| `Build-Documents.py` | 複製時和開發版相同。開發版之後改了版面時，這一份不跟著改。 |
| `Build-ReviewData.py` | 固定值清單、程式位置與「測試案例」的測試項目照送審版的程式寫，例如「報告明細列數上限」的程式位置是 `AuditCore/ValidationReportProgram.cs` 與 `AuditCore/PrescreenReportProgram.cs`。 |
| `Export-SatEvidence.py` | `COVERAGE_NOTES` 照送審版的量測結果寫各模組沒涵蓋的範圍。 |
| `global.json` | 重新量測時放在副本 `src` 的上一層，固定建置用的 .NET SDK 版本。 |
| `source/` 的四份 Markdown | 四份 Word 的內容。Technical Document 與 Design Principle 照首次送審的寫法寫，例如不留待填寫、不寫 commit ID、技術文件第 9 節寫 schema 版本檢查。Code review rule 與 Unit test rule 和開發版相同。 |
| `source/code-review.json`、`source/test-record.json` | 兩份活頁簿讀的資料。`test-record.json` 是 2026-12-07 在送審版上量測後轉換的結果，定稿的測試數字與涵蓋率都取自它。 |
| `source/release-notes.json` | 腳本只讀 `version`，寫進兩份活頁簿的「軟體與版本」。 |
| `source/dependencies.csv`、`source/package-summary.json`、`source/security-check.json` | 技術文件第 5 節元件表與弱點查詢的依據資料，腳本不讀。 |
| `source/document-properties.json` | 文件屬性的作者與上次儲存者，和開發版相同。 |
| `source/diagrams/framework.png` | 定稿技術文件第 6 節內嵌的系統架構圖。 |

下面這些不在這個資料夾：

- `Build-Workbooks.mjs`、`Set-WorkbookPrint.py` 與 `Update-WordFields.ps1` 用上一層開發版的腳本，上面的核對用的是 2026-12-08 上一層的版本。
  開發版之後改了這三支腳本時，改用定稿提交進儲存庫時的版本，也就是提交 `d5503ec`。
- `Workflow.xlsx` 與 `版本更新紀錄.xlsx` 沿用 2026-11-25 提交 `a941d9c` 的原檔，只改了文字，不由腳本產生，所以這裡沒有 `workflow.json`。圖表也沿用 `a941d9c` 的檔案。
- 2026-12-07 量測時的原始結果檔 `result.trx`、`jet.cobertura.xml` 與 `frontend.junit.xml`。它們帶有這台電腦的使用者名稱、電腦名稱與完整路徑，所以不放進儲存庫。
  寫進文件的數字都在 `source/test-record.json`，要重新量測時照下一節做。

## 重新產生定稿

腳本都把自己往上三層的資料夾當成專案根目錄，從那裡讀 `src/JET`、寫 `docs/SAT`，所以不在這個資料夾直接執行。

1. 在儲存庫外建一個工作資料夾，排成和儲存庫相同的結構：
   - `src\JET` 放送審版的程式。可以複製發布副本的 `JET` 資料夾。發布副本不在手邊時，在這個儲存庫用發布副本工具加 `-SkipTests` 組成一份，
     `artifacts/release-copy/copy/JET` 就是送審版的程式。
   - `tools\harness\sat-documents` 放這個資料夾的全部內容，再放上一層的 `Build-Workbooks.mjs`、`Set-WorkbookPrint.py` 與 `Update-WordFields.ps1`。
2. 改 `source/` 的 Markdown，或 `Build-ReviewData.py` 裡的文字。先在定稿上直接改過的文字，也要寫回來源。
3. 在工作資料夾執行下面的命令。Python 與 Node.js 的環境照上一層 README 的「執行環境」，Node.js 找不到套件時照那裡的連接點做法。

   ```powershell
   python tools/harness/sat-documents/Build-ReviewData.py
   python tools/harness/sat-documents/Build-Documents.py
   pwsh -NoProfile -File tools/harness/sat-documents/Update-WordFields.ps1
   node tools/harness/sat-documents/Build-Workbooks.mjs <工作資料夾的完整路徑>
   python tools/harness/sat-documents/Set-WorkbookPrint.py
   ```

4. 從 `a941d9c` 的原檔把公司的敏感度標籤搬回四份 Word 與兩份 Code Review 活頁簿，依據見首次送審的規定「敏感度標籤」。
   標籤在 Office 檔裡是 `docMetadata/LabelInfo.xml`，儲存庫沒有搬標籤的腳本。
   搬的時候要帶三樣：這個檔、`_rels/.rels` 裡指向它的 Relationship，以及 `[Content_Types].xml` 裡它的 Override。
   現有的定稿已經帶標籤，也可以直接從定稿的同名檔取。
5. 把工作資料夾 `docs\SAT` 的成品放進 `first-submission/`，取代同名的檔案，再照首次送審的規定做交付前的確認。

只改文字時不必重新量測。測試或程式改了，要重新量測時，照上一層 README 的「更新測試紀錄」在送審版程式的副本上執行測試，
結果檔留在儲存庫外，再用這裡的 `Export-SatEvidence.py` 轉換。重新量測會占滿 CPU，執行前先問使用者方不方便（裁定 2026-12-08-06）。
