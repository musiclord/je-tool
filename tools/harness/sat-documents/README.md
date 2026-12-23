# SAT 文件的產生工具

`docs/SAT/` 只放交付的文件。這個資料夾放產生那些文件的腳本，`source` 放文字、表單資料與圖表來源。
哪些內容可以寫、文件該用什麼角度寫，見 [SAT 文件的製作與交接](../../../.agents/harness/sat-documents.md)。
文件的架構、版面與樣式以公司 2026-11-23 的更新版範本為準：Technical Document 共 17 節，章節對照也在那份文件。

首次送審的定稿放在本目錄的 `first-submission/`，組成發布副本時依[發布副本說明](../release-copy/README.md)取用。
定稿對齊的版本、怎麼產生、哪些檔案沿用原檔、敏感度標籤從哪裡搬回（裁定 2026-12-08-02），見[首次送審的 SAT 文件](../../../.agents/harness/sat-first-submission.md)。
修改定稿時不能用這裡的來源整份重新產生，因為開發版的來源已經和送審版不同。改寫定稿用的來源與腳本在本目錄的 `first-submission-source/`，用法見[那裡的說明](first-submission-source/README.md)。

這裡的腳本與來源產生的是開發版的 `docs/SAT/`。SAT 改以開發版為基礎之後，送審的就是這一份（裁定 2026-12-21-06）。
腳本產生的 Office 檔不帶公司的敏感度標籤，開發版的 `docs/SAT/` 平常也不帶，要送審時再從原檔搬（裁定 2026-12-08-56）。

開發版的 Word 與 Excel 依 `je-tool-clean` 的手改稿排版，內容依開發版的程式與量測結果更新。
技術文件的表格、表頭與各欄文字一律靠左。每一處「待填寫」都寫成 `==待填寫==`，產生時標成黃色（裁定 2026-12-22-03）。`==` 可以只包住一句話裡的幾個字。
複核表沿用檢查項目與下拉選單，人工填寫欄位留白。
補充既有規則時，`Build-ReviewData.py` 的 `supplement` 會在原文下方另起一行，保留原題、結果欄與備註欄的位置。
本機工作稿另存人工意見。更新工作稿時逐列核對原題與適用條件，不能只照列號搬移結果。
兩版的程式與測試不同，重新產生時使用本目錄的 `source/`。這次比對的範圍見[開發版 SAT 文件更新紀錄](../../../docs/specs/2026-11-30-next-release-feedback-plan.md#2026-12-16-依發布副本更新開發版-sat-文件)。

## 來源與成品

| 成品（在 docs/SAT 底下） | 來源 | 產生腳本 |
|---|---|---|
| Technical Document.docx、Design Principle.docx、Code Review/Code review rule.docx、Code Review/Unit test rule.docx | source 的同名 Markdown；版面與樣式寫在 Build-Documents.py | Build-Documents.py |
| Code Review/Code review.xlsx | Build-ReviewData.py 內的檢查項目、核心查核邏輯與固定值清單 | Build-ReviewData.py、Build-Workbooks.mjs |
| Code Review/Unit test Report.xlsx | 測試程式的結果檔；「測試案例」的測試項目寫在 Build-ReviewData.py，每一項對應 src/JET/tests/JET.Tests/Fixtures/audit-logic-cases.json 的案例，各案例的結果在 source/test-record.json 的 reviewCases | Build-ReviewData.py、Export-SatEvidence.py、Build-Workbooks.mjs |
| 版本更新紀錄.xlsx | 使用者自己在 Excel 填，腳本不產生也不覆寫（裁定 2026-12-02-11）；source/release-notes.json 只剩 version 還有腳本在讀，Build-Workbooks.mjs 把它寫進兩份活頁簿的「軟體與版本」，檔案裡其他欄位已經沒有腳本使用 | 無 |
| Workflow.xlsx | source/workflow.json | Build-Workflow.py |
| Diagrams/ERD.txt、ERD.png | 產品程式的建表語句，分組與關聯在 source/diagrams/erd.json | Build-Diagrams.mjs |
| Diagrams/Structure Diagrams/Class Diagram.txt 與同名 .png | source/diagrams/uml.json | Build-Diagrams.mjs |
| Diagrams/Structure Diagrams/Component Diagram.txt、Deployment Diagram.txt 與同名 .png | source/diagrams/architecture.json；位置與走線在 architecture/views | Build-ArchitectureDiagrams.mjs |
| Diagrams/Behavior diagrams/Activity Diagram.txt 與同名 .png | source/diagrams/activity.json | Build-Diagrams.mjs |
| Technical Document 第 6 節的系統架構圖與 Diagrams/System Architecture.png | source/diagrams/architecture.json；位置與走線在 architecture/views | Build-ArchitectureDiagrams.mjs 產生 source/diagrams/framework.png，Build-Documents.py 嵌入並另存附件 |
| 程式修訂紀錄/git_code_changes_log.txt | 直接編輯，見下方「提交紀錄」 | 無 |
| Github Security Reports | GitHub 匯出的檔案，見下方「GitHub 安全報告」 | 無 |

成品的文件屬性裡，作者與上次儲存者寫在 source/document-properties.json，是使用者指定的值；Build-Documents.py、Update-WordFields.ps1、Set-WorkbookPrint.py 與 Build-Workflow.py 都照它寫，活頁簿沒有文件屬性時由 Set-WorkbookPrint.py 補上（裁定 2026-11-25-05）。要換人時只改這個檔，再重新產生。

Technical Document 第 6、7、9 節的圖表都放在 `.\Diagrams`。第 7 節列出圖名、內容與檔案位置。

元件清冊是 source/dependencies.csv。送審只提交 `src/JET`，文件不能指向這個資料夾，所以 Technical Document 第 5.1 節的元件表直接列出直接與間接引用的元件、版本與授權；測試專案另外用到的套件只寫數量。更新 NuGet 套件後同步修改這份清冊、source/package-summary.json 的數量與第 5 節的表格，並重新查詢漏洞、核對授權；查詢結果存成 source/security-check.json，不要沿用先前的「未列出漏洞」。

## 執行環境

Python 腳本需要 Python 3。Build-Documents.py 用到 python-docx，Set-WorkbookPrint.py 與 Build-Workflow.py 用到 lxml；其他 Python 腳本只用內建模組。
Build-Workbooks.mjs 需要 Node.js 與 @oai/artifact-tool，Build-Diagrams.mjs 需要 Node.js、@viz-js/viz 與 sharp。
Build-ArchitectureDiagrams.mjs 需要 Node.js、playwright-core、sharp 與電腦上的 Microsoft Edge，找不到套件時會自己改用下面那個執行環境附的套件。
使用 Codex 提供的執行環境時，Python、Node.js 與這些套件可從 `%USERPROFILE%\.cache\codex-runtimes\codex-primary-runtime\dependencies` 取得。
Node.js 找不到套件時，先確認這個目錄裡的 `node/node_modules` 是否有該套件；套件已存在，可能只是目前腳本的搜尋位置沒有連到它。
套件不裝進產品專案。另建 Python 虛擬環境時也放在儲存庫外，避免被誤加進 Git。下方命令的 python 指的是這些環境中的 python.exe；PowerShell 用引號包住執行檔路徑時，前面要加 `&` 才會執行。

## 更新測試紀錄

報告的數字要和技術文件第 12 節寫的命令一致。那三行命令寫的是只有 `src/JET` 時的做法；這個儲存庫用 `tools/verify.ps1` 建置出來的測試程式
另外編進了 `tools/harness/development-repository-tests/` 的測試，不能拿來算報告的數字。所以測試紀錄在儲存庫外、只有 `src/JET` 的副本產生：
把 `src/JET` 複製到儲存庫外的新資料夾，在副本裡建置、執行後端測試並排除 `Scale` 標記，再用 Node.js 執行前端測試，
最後回到專案根目錄，把三份結果檔交給轉換工具。副本的路徑要以 `\src\JET` 結尾，轉換工具靠路徑裡的 `/src/JET/JET/` 辨認涵蓋率檔的原始檔。
先清掉 `tools/harness/lanes.json` 的 `environmentVariablesToRemove` 列出的環境變數，然後在專案根目錄執行：

```powershell
$work = '<儲存庫外的新資料夾，完整路徑>'
$copy = Join-Path $work 'src\JET'
$out = Join-Path $work 'results'
robocopy src\JET $copy /E /XD bin obj node_modules .vs /NFL /NDL /NJH /NJS /NP   # 結束碼小於 8 都是成功
Push-Location $copy
dotnet build JET.slnx -c Debug
tests\JET.Tests\bin\Debug\net10.0-windows\JET.Tests.exe --results-directory $out `
  --report-trx --report-trx-filename result.trx `
  --coverage --coverage-output-format cobertura --coverage-output "$out/jet.cobertura.xml" `
  --filter-not-trait "TestProfile=Scale"
node --test --test-concurrency=4 --test-reporter=junit "--test-reporter-destination=$out/frontend.junit.xml" tests/frontend/
Pop-Location
python tools/harness/sat-documents/Export-SatEvidence.py --trx "$out/result.trx" --coverage "$out/jet.cobertura.xml" `
  --frontend-junit "$out/frontend.junit.xml"
```

結果資料夾要給完整路徑；給相對路徑時，測試結果檔會寫到測試程式所在的資料夾底下。副本與結果檔用完可以刪除。

副本裡沒有專案根目錄的 `global.json`。電腦上另外裝了更新的 .NET SDK 時，副本會改用那一版建置，和報告「測試環境」寫的 SDK 版本不一致。
建置前在副本裡執行 `dotnet --version`，確認和專案根目錄查到的版本相同；不同時，把專案根目錄的 `global.json` 複製到 `$work`，也就是 `src` 的上一層，再建置。

轉換工具也接受 `Public -CollectCoverage` 的收據，但那份結果多出 `tools/harness/development-repository-tests/` 的測試，
不用來產生送審的報告。

轉換工具另外把六項核心查核邏輯每個測試案例的結果寫進 source/test-record.json 的 `reviewCases`，Unit test Report.xlsx 的「測試案例」讀它；「核心查核邏輯」工作表各項邏輯的測試案例數也包含這些案例，依案例編號只算進所屬的那一項邏輯。測試結果檔記的時間是 UTC，執行日期換算成這台電腦的日期。
案例編號取自測試顯示名稱裡的 `caseId`，例如 `AuditLogicCaseTests.Case_ProducesTheExpectedResult(caseId: "POP-01")`；結果檔裡沒有的案例記為未執行。
`reviewCases` 另外記下案例檔的 SHA-256；Build-Workbooks.mjs 發現它和 source/code-review.json 記的雜湊不同時，全部案例寫未執行。案例檔在 Build-ReviewData.py 執行後又改過時，轉換工具停止。
轉換工具從 source/code-review.json 讀案例的編號，所以改過案例之後，先執行 Build-ReviewData.py 再轉換。
測試資料與預期結果留在案例檔，不印進活頁簿；案例檔的寫法見下一節。
「測試案例」先列自動化測試、測試資料、執行日期及結果，再按查核邏輯分組。每列說明一項測試的輸入條件與預期結果，保留判定所需的數字和例外。
`Build-ReviewData.py` 的 `test_items` 用分類或編號對應案例。每個案例只計入一項，表格不照抄案例名稱。
各項列出案例數，結果依執行情形顯示「通過」「失敗」或「未執行」。全數通過時，摘要只列一次總數。
報告的表頭及各欄靠左。列印時每頁重複表頭，同一組若能排在一頁內就不拆頁。工作表不凍結窗格。

「測試結果」的其他測試範圍，以及「核心查核邏輯」的日期判讀與篩選測試統計，寫在 `Build-Workbooks.mjs`。
這些文字不會隨測試數字自動更新。更動測試類別或統計範圍時，一併核對實際執行結果、共用的測試與本次增減的原因。

只改了案例、不重新量測全部測試時，用 `--cases-trx` 單獨更新案例的結果，測試總數、測試環境與涵蓋率都不動：

```powershell
pwsh -NoProfile -File tools/verify.ps1 -Command Focused -Filter 'AuditLogicCaseTests'
python tools/harness/sat-documents/Export-SatEvidence.py --cases-trx artifacts/harness/runs/<這次執行的資料夾>/test-results/focused-selected/result.trx
```

若另已完成原生 Excel 驗證，可在轉換命令加上 `--excel-receipt <該次 receipt.json 路徑>`，結果只記在 source/test-record.json，不寫進報告。

轉換工具讀 TRX 的案例數與每個案例的結果、前端測試 JUnit 結果的案例數，再從 Cobertura 彙整程式行涵蓋率。
報告列 `src/JET/tests/JET.Tests` 與 `src/JET/tests/frontend` 的結果；JUnit 結果裡的檔案路徑不寫進紀錄。留在 `tools/tests` 的前端測試與 Excel 驗證
由 `tools/` 的工具執行，不在送審範圍，不寫進報告。它不執行測試，也不會把失敗改成通過。
結果檔放在儲存庫外，不放真實案件資料。

報告的「測試環境」是轉換工具在轉換當下查的：作業系統的名稱與位元、`dotnet --version` 與 `node --version` 的主要版本，以及測試專案檔引用的 xUnit v3；不記作業系統的建置編號與套件的完整版本。Build-Workbooks.mjs 把兩個主要版本寫成 .NET 10 SDK、Node.js 26 的樣子。涵蓋率工具的名稱寫在「涵蓋率量測方式」那一列。
所以轉換要和執行測試在同一台電腦、同一天做。報告的「執行命令」寫在 Export-SatEvidence.py 的 `COMMANDS`，要和 Technical Document 第 12 節的命令一致。

涵蓋率依來源檔與行號去重，只計本次列出的產品 C# 程式，排除產生碼。

複核規則要求測試在送交複核的那個版本上通過。兩份活頁簿以「軟體與版本」欄寫出受測與複核的版本，不另外記 commit ID。

報告的標題、測試資料、驗收條件、涵蓋率量測方式與模組名稱 Host 寫在 Export-SatEvidence.py，轉換時寫進 source/test-record.json。
Host 指 JET 資料夾最上層、不屬於任何子資料夾的原始檔，名稱寫在 `ROOT_MODULE`。只改文字、不重新執行測試時，腳本與 JSON 兩邊要改成一樣。
「程式碼涵蓋率」最後一欄取自 `Export-SatEvidence.py` 的 `COVERAGE_NOTES`，每個模組用一段話說明測試方式與未涵蓋的範圍。
行涵蓋率較低時簡述原因，不另訂驗收門檻。`FRONTEND_NOTE` 在合計下方說明未量測 JavaScript 行涵蓋率的原因及前端測試範圍。
「測試結果」的量測方式取自 `MEASURE`，只說明後端統計方式。
量測結果出現沒有說明的模組，或 `COVERAGE_NOTES` 有這次沒量到的模組時，轉換工具停止。
重新量測後，依新的逐行資料確認每一句仍是事實再轉換；沒涵蓋的主要是哪幾類程式改變時，句子跟著改。

## 核心查核邏輯的測試案例

案例與工作表的內容標準見 [SAT 文件的製作與交接](../../../.agents/harness/sat-documents.md) 的「核心查核邏輯的測試案例」。
這一節寫案例檔怎麼寫，以及測試與腳本怎麼核對它。結果怎麼轉進活頁簿，見上一節。

- 案例檔分成「測試資料」與「案例」兩段，鍵名是 `datasets` 與 `cases`。一份測試資料寫一次：前置條件、GL 分錄與 TB；案例只寫用哪一份資料、執行什麼，以及每一筆分錄的預期歸屬與原因。
  同一個欄位的篩選條件共用一份資料，例如總帳日期與傳票核准日的 48 個案例都用同一份八張傳票。測試類別替每一份資料只建立一次案件，
  用到它的案例各自執行自己的操作，每個案例仍是測試結果裡獨立的一列。
- 案例檔寫了測試不認得的鍵，或某一筆分錄的預期歸屬不屬於那種操作，測試會失敗。
- 案例檔的查核目的與規則說明用白話寫，不寫程式名稱，讓打開案例檔的人直接看懂這個查核程序在查什麼、規則怎麼判斷。
- 測試資料全部是自己編的合成分錄，不取自任何真實案件。一份資料最多 16 筆，少到人可以用眼睛驗算。欄名用 `docs/glossary.md` 的欄位名稱。
  資料要像真的帳：科目、摘要與借貸方向對得上，例如迴轉估列費用是借應付費用、貸費用，押金記在存出保證金；完整性測試的 TB 年度變動金額合計是 0。
  共用的資料要讓每一個條件都有命中與不命中的分錄，並放進邊界：區間的兩端、門檻當日、空白，以及只差頭尾空白或大小寫的值。
- 預篩選的案例用產品登錄的規則名稱，例如「週末過帳」「假日過帳」「未預期出現之特定借貸組合」，登錄在 `PrescreenRuleDefinitions`。
  進階條件篩選的案例用自己的名稱，寫成一句說明條件的話，例如「總帳日期是補班日」「金額絕對值在指定區間內」「傳票摘要不包含任一關鍵字」。
  同一個條件有兩個案例時，在後面用括號寫差別，例如「（空白也列入）」。常用篩選條件的卡片、條件組合與整張傳票條件用畫面上的名稱。
- 畫面會先換算的條件，案例執行換算後的條件，並在規則說明寫出怎麼換算。「查核期末最後幾天」由畫面換成日期區間：查核截止日往前數 X 減 1 天，到截止日為止。
  月初與月底幾天不換算，天數直接交給程式判斷。畫面的「指定日期」送的是日期清單，只指定一天時清單只有一個值，案例照這個寫法執行。
- 完整性測試與借貸不平測試的案例，每一筆分錄寫的是有沒有納入測試，測試一併核對。定義另外列出各科目的 TB 與 GL 金額、各傳票的借貸合計，
  測試會確認這些數字等於定義裡納入測試的分錄的合計，所以案例檔裡沒有未經核對的金額。
- 抽到哪幾筆樣本由案件的隨機種子決定，資料可靠性測試的案例寫明實際核對的項目：筆數、樣本不重複、樣本都是納入測試的分錄，以及重新執行後相同。
- 案例編號發出去之後不重編。新增的案例接在同一個字首的最後一號之後，所以進階條件篩選的編號順序和目錄的順序不同。
  「核准日不在期間」原本編成 FLT-155、放在進階條件篩選；它是資料驗證的輔助檢視，在送出複核前移到「納入測試的分錄範圍」並改編 POP-08，FLT-155 不再使用。
- 每個案例有一個分類，進階條件篩選的分類是欄位，例如「總帳日期」「傳票摘要」。測試項目用分類或案例編號指出它的案例。
- 測試項目照操作順序排：納入測試的分錄範圍、完整性測試、借貸不平測試、資料可靠性測試、預篩選、進階條件篩選。「複核範圍」工作表原本的順序不動。
- 「固定值與規則」的每一項至少要有一個案例直接用到，`Build-ReviewData.py` 會檢查。只影響匯出報告檔的兩項不做成案例：資料驗證報告的借貸淨額與報告明細列數上限，
  腳本記下核對它們的測試類別。要再增加不做成案例的項目時，先確認有測試核對它。
- 案例檔的欄位參考 ISO/IEC/IEEE 29119-3:2021（Software and systems engineering — Software testing — Part 3: Test documentation）的測試案例規格：
  編號、目的、前置條件、輸入、預期結果，以及案例和查核邏輯、自動化測試之間的追溯。活頁簿不引用這份標準。

## 更新 Word、Excel 與圖表

1. 修改 source 的 Markdown 或資料來源。Build-ReviewData.py 會確認固定值清單的每一項仍在程式裡，也確認複核範圍列的測試類別仍在測試專案裡；找不到時腳本停止。它也讀測試專案的案例定義 Fixtures/audit-logic-cases.json，把每個案例的編號與所屬的查核邏輯，以及腳本裡寫的測試項目，寫進 source/code-review.json，並在複核範圍每一項邏輯的測試類別加上 AuditLogicCaseTests；案例定義只有這一份，測試類別 AuditLogicCaseTests 執行的也是它。案例的查核邏輯不在複核範圍、某一項邏輯沒有案例、案例編號重複、案例指到清單沒有的固定值、固定值清單有一項既沒有案例也不在「未列案例」的名單，或測試類別不在測試專案時，腳本停止。複核人員填過的 Code review.xlsx 要另存，重新產生會蓋掉填寫的內容。
2. 執行 Build-Documents.py，產生四份 Word 文件。版面與樣式照公司範本：A4、四邊邊界 2.54 公分、沒有頁首與頁尾，字型是 Office 佈景主題的 Aptos 與新細明體，標題、目錄與內文用範本的樣式；設定值寫在腳本開頭的說明與常數，範本檔不放進儲存庫。第一頁是封面：Markdown 開頭的 `title` 是封面標題，也是文件屬性的標題；有 `subtitle` 時加一行副標題；`toc: true` 時下面是置中粗體的「Table of Contents」與目錄，正文從第二頁開始。`body` 指定一般段落的樣式，Technical Document 與 Design Principle 用範本的內文2；段落開頭寫 `{內文1} ` 時改用內文1。獨立一行的 `**名稱**` 是段落的小標。段落裡寫 `<br>` 會在同一段裡換行。Technical Document 第 2 到第 5 節項目多的段落寫成小標加「項目、內容」兩欄的表格。`cover: plain` 標記公司提供的 Code review rule，它的文件屬性不寫主旨；`cover: rules` 標記自己寫的 Unit test rule，目錄標籤的版面和 Code review rule 相同。除了 Code review rule，其他文件的主旨是腳本開頭的 `PRODUCT` 與 `VERSION`。Markdown 裡連續的「1. 」編號行會變成一份 Word 自動編號的清單，數字由 Word 產生，段落文字不含數字；公司的 Code review rule 靠這個做法讓段落文字和原文相同。「- 」項目前面縮排兩個以上的空白時，是上一個項目底下的第二層項目；設計原則的 UX 用它把各點放在四個類別底下。圖片寫成 `![圖名](檔案)`，圖名同時是圖片的替代文字與圖下方的圖名。表格的儲存格裡寫 `<br>` 會換一行，每一行是儲存格裡的一個段落。再執行 Update-WordFields.ps1，在背景用 Word 更新目錄與功能變數、重新分頁並存檔。Word 存檔時會把這台電腦的 Office 使用者名稱寫進「上次儲存者」，所以腳本在 Word 結束後把文件屬性的作者與上次儲存者改回 source/document-properties.json 寫的值，再檢查每份文件的內部 XML；找到 Windows 使用者名稱、Office 使用者名稱、電腦名稱或本機路徑時報錯。最後轉成 PDF，逐頁檢查排版。要先看結果再覆蓋 docs/SAT 時，Build-Documents.py 加 `--output <資料夾>`，Update-WordFields.ps1 加 `-Root <資料夾>`。
3. 執行 Build-Workbooks.mjs，產生三份 Excel 文件，再執行 Set-WorkbookPrint.py 設定列印範圍與分頁；只要重新產生其中一份活頁簿時，兩支腳本都在最後加上它的名稱，例如 `"Code Review/Code review"`，其餘兩份不會被改寫；活頁簿多了沒有列印規則的工作表時，Set-WorkbookPrint.py 會停止。產生套件會用自己的產品名稱替活頁簿內嵌的佈景主題命名，Set-WorkbookPrint.py 把主題名稱改成 Office，並確認每個內部檔案都搜尋不到那幾個產品名稱，找到時停止。它也替沒有檢視設定的工作表補上 sheetViews，少了這一段時 Excel 會把列高讀成一半；把產生套件留下的預設字型改成 Microsoft JhengHei，並把欄寬換算回原設計，因為換字型後 Excel 會把欄寬放大約 6%；每張工作表加上置中的頁尾「第 N 頁，共 M 頁」。分頁點放在分組之間，合併儲存格的一組不會被切到兩頁；「測試案例」的一個測試項目不跨頁；不能再切開的一組列比一頁還高時，Set-WorkbookPrint.py 停止。用 Excel 核對下拉選單、公式及列印版面。
4. 執行 Build-Diagrams.mjs，產生實體關聯圖、類別圖與活動圖。資料表與欄位直接讀產品程式的建表語句；每個類別、關係與活動節點都在來源的 JSON 記了可核對的檔案與字串，在程式裡找不到時腳本停止。再執行 Build-ArchitectureDiagrams.mjs，產生系統架構圖、元件圖、部署圖與資料驗證循序圖，規則見下方「架構圖」。系統架構圖要先產生，Build-Documents.py 才嵌得到新圖。
5. 執行 Build-Workflow.py，產生 Workflow.xlsx。流程圖最上面一列寫各欄的負責角色，最左邊一欄寫階段。來源 source/workflow.json 記錄角色名稱、階段名稱、每個圖形的種類、文字與位置，以及每條連接線的起點、終點、折點與 Pass、Fail 標籤；座標的寫法在檔案開頭的「說明」。角色名稱只寫角色，不寫機構、部門或團隊的名稱；產生後解開 Workflow.xlsx，確認內部檔案搜尋不到這些名稱。`cells` 記錄公司範本裡不屬於角色名稱、階段名稱與連接線標籤的儲存格，可以只合併不寫字，也可以指定靠左或用標籤的字級；圖形文字裡的換行會寫成同一個段落裡的分行，和公司範本相同。流程圖是 Excel 的原生圖形與肘形接點，版面是橫向 A4 縮成一頁。圖形重疊、連接線的起點或終點不存在、連接線穿過圖形時，腳本停止，不產生檔案。產生後用 Excel 在背景開啟並轉成 PDF，確認沒有修復提示、箭頭方向正確。
6. 執行文件檢查。

```powershell
python tools/harness/sat-documents/Build-ReviewData.py
python tools/harness/sat-documents/Build-Documents.py
pwsh -NoProfile -File tools/harness/sat-documents/Update-WordFields.ps1
node tools/harness/sat-documents/Build-Workbooks.mjs <專案根目錄>
python tools/harness/sat-documents/Set-WorkbookPrint.py
node tools/harness/sat-documents/Build-Diagrams.mjs <專案根目錄>
node tools/harness/sat-documents/Build-ArchitectureDiagrams.mjs
python tools/harness/sat-documents/Build-Workflow.py
pwsh -NoProfile -File tools/verify.ps1 -Command Documentation
```

若套件由外部執行環境提供，將 Build-Workbooks.mjs 與 Build-Diagrams.mjs 複製到本次暫存目錄，並在該處建立指向套件目錄的 node_modules 連接點，再執行腳本。參數仍填本專案根目錄。例如在專案根目錄執行：

```powershell
$repositoryRoot = (Resolve-Path '.').Path
$runtimeDependencies = Join-Path $env:USERPROFILE '.cache/codex-runtimes/codex-primary-runtime/dependencies'
$satTemporaryDirectory = Join-Path $env:TEMP ('jet-sat-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $satTemporaryDirectory | Out-Null
New-Item -ItemType Junction -Path (Join-Path $satTemporaryDirectory 'node_modules') -Target (Join-Path $runtimeDependencies 'node/node_modules') | Out-Null
Copy-Item -LiteralPath 'tools/harness/sat-documents/Build-Workbooks.mjs', 'tools/harness/sat-documents/Build-Diagrams.mjs' -Destination $satTemporaryDirectory
& (Join-Path $runtimeDependencies 'node/bin/node.exe') (Join-Path $satTemporaryDirectory 'Build-Workbooks.mjs') $repositoryRoot
& (Join-Path $runtimeDependencies 'node/bin/node.exe') (Join-Path $satTemporaryDirectory 'Build-Diagrams.mjs') $repositoryRoot
```

這個連接點只讓暫存腳本讀取既有套件，不變更套件目錄。

類別圖、活動圖與實體關聯圖由 Build-Diagrams.mjs 以 Graphviz 繪製，外觀是白底黑線，英文用 Arial，中文用微軟正黑體。
系統架構圖、元件圖、部署圖與循序圖的畫法見下一節。產生技術文件時，Build-Documents.py 將 source/diagrams/framework.png 嵌入第 6 節，並將同一張圖另存為輸出資料夾下的 `Diagrams/System Architecture.png`。
附件的其餘各圖同時輸出 PlantUML 格式的文字定義。這台電腦沒有 PlantUML，文字定義沒有實際轉過圖，改語法時要對照 plantuml.com 的官方說明。

### 架構圖

系統架構圖、元件圖、部署圖與資料驗證循序圖共用 source/diagrams/architecture.json 這一份模型。
循序圖不送審，和四張圖的可編輯檔一起放在 `docs/architecture/`，檔名是 `validation-sequence.png` 與 `architecture.drawio`。四張圖另外各輸出一份 SVG，放大不會模糊，也放在這個資料夾，不送審。

內容照下面的標準（裁定 2026-12-23-01 到 2026-12-23-11）：

- 一張圖只講一件事。系統架構圖畫組成、外部軟體、通訊與資料去向。元件圖畫程式之間的相依與介面實作。部署圖畫執行時的程序、檔案與位置。
- 程式、檔案與產品有原文名稱的，方塊標題寫原文，沒有的才用中文。
- 系統架構圖與元件圖在標題下面寫技術或內容，以及一行職責。移除多餘的文字時，不能把架構資訊一起刪掉。
- 部署圖先挑出關鍵資訊，再用文字輔助。每個方塊寫名稱，加一行最關鍵的資訊，例如檔案的格式或內容、程式的用途、資料夾的位置。核心的程序與資料庫可以寫兩行。不能把文字全部拿掉，也不能把細節全部寫上去。
- 技術文件已經寫過的作業系統版本、產品說明與版本號不畫在圖上，也不加附註段落。
- 圖例只列看圖不容易理解的符號，用詞照一般技術文件的說法。
- 查不到程式依據的事不畫，改善建議也不畫。

改圖時先改模型或 `architecture/views`，再執行腳本。可編輯檔直接改也可以，但下次執行時會被蓋掉。
腳本核對下面幾件事，有一項不符就停止，也不改寫現有的圖：

- 模型的每個元件、關係與步驟，都能在程式裡找到一處對應的片段。
- 程式裡各部分之間的引用，都畫在元件圖上，或列在模型的 `references` 並說明原因。
- 文字沒有超出方塊，方塊、標籤與線沒有重疊，線沒有交叉。
- 系統架構圖放進技術文件後，字不小於 8 點，高度不超過 20 公分。
- 用 draw.io 檢視器開啟可編輯檔，線與文字的位置和圖檔相同。電腦沒有安裝檢視器時略過這一項。

改文字時要一起改的地方：

- 工作表名稱寫在 `Build-Workbooks.mjs` 與 `Set-WorkbookPrint.py`。改名時一併核對 `Export-SatEvidence.py` 的 `COVERAGE_NOTES` 對「測試案例」的引用。
  「程式碼涵蓋率」的數字及說明須與技術文件第 12 節「測試結果與涵蓋率」一致。
- 活頁簿的文字有一部分寫死在腳本。Build-ReviewData.py 會重新產生 source/code-review.json，Export-SatEvidence.py 會重新產生 source/test-record.json，腳本與 JSON 要一起改。
- 圖表的文字在 source/diagrams 的 JSON。改完要重新產生圖檔。系統架構圖改了以後，還要重新產生技術文件才嵌得到新圖。

## 提交紀錄

開發版的 `git_code_changes_log.txt` 沿用發布副本的格式，只記「首次提交：JET 1.0.0.0」。首次提交的日期與人員以部門儲存庫的實際紀錄為準。
開發期間在個人儲存庫的 commit 不列進這份紀錄。首次 commit 完成後，在部門儲存庫執行下面的命令，用輸出取代檔案內容：

```powershell
git log --date=short --stat
```

## GitHub 安全報告

Github Security Reports 資料夾放 GitHub 匯出的檔案，不放自己寫的摘要。下表依 2026-11-10 讀到的 GitHub 官方文件整理；GitHub 沒有替單一儲存庫產出 PDF 或 Word 報告的功能。

| 功能 | 拿得到的檔案 | 取得方式 |
|---|---|---|
| 相依套件清冊 | SPDX 格式的 SBOM | 儲存庫的 Insights、Dependency graph、Export SBOM |
| 程式碼掃描（CodeQL） | SARIF 2.1.0 的分析結果；警示清單為 JSON | REST API 的 code-scanning analyses 與 alerts |
| 相依套件警示（Dependabot） | 警示清單，JSON | REST API 的 dependabot alerts |
| 機密掃描 | 警示清單，JSON；加上 hide_secret 參數避免輸出機密原文 | REST API 的 secret-scanning alerts |
| 組織的安全總覽 | CSV | 組織的 Security 頁面，Export CSV；不是單一儲存庫的功能 |

程式碼掃描、機密掃描與相依套件審查在公開儲存庫預設可用，私人儲存庫要另外購買授權；相依套件清冊與 Dependabot 警示各方案都有。部門的儲存庫啟用了哪些功能，要看到實際設定才知道，啟用前不要在文件裡寫成已掃描。

文件文字參考 [humanizer](https://github.com/blader/humanizer) 去除重複解釋與空泛說法，事實仍以專案程式、系統規格與官方來源為準。
