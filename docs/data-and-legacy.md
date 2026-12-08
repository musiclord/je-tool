# `data/`、程式隨附範本與 `legacy/`

這份文件說明 `data/` 的參考工作簿、程式隨附範本與 `legacy/` 各自的角色，以及它們和來源專案的關係。

## 來源專案

`je-tool` 之前有兩個前後接續的來源專案：早期的 `je-testing` 與後期的 `new-je-tool`。兩者在交接時的
Git tree 相同，所以是同一條開發線，不是需要合併的兩套產品。`je-tool` 以 `new-je-tool` 的最後狀態作為
產品基準，逐路徑核對後沒有發現未解釋的業務邏輯差異。來源專案的 Git 歷史沒有匯入 `je-tool`，需要的背景
改由現行文件、`docs/history/` 與 `legacy/` 承接。兩個來源專案已準備封存，日常開發不依賴它們繼續存在。
提交編號、核對數字與封存條件記在歷史文件的來源專案關係紀錄，可從[歷史文件索引](history/README.md)找到。

## `data/` 是檔名權威

`data/` 目前有十份參考工作簿，名稱與大小寫如下：

- `AccountMapping.xlsx`
- `CriteriaSelectionReport.xlsx`
- `Holiday2024CN.xlsx`
- `Holiday2025TW.xlsx`
- `INFReport.xlsx`
- `MakeupDay2024CN.xlsx`
- `MakeUpDay2025TW.xlsx`
- `PrescreeningReport.xlsx`
- `ValidationReport.xlsx`
- `WorkingPaper.xlsx`

這十份是使用者裁定保留的 JET 業務範例（裁定 2026-08-28-04）。內容沿用 `new-je-tool/data/` 的對應來源，整理時只更正檔名；
不清除 Office 文件屬性、外部關聯或嵌入物，也不以匯入或匯出的方式重存。
唯一的例外是 Excel 存檔時記在活頁簿設定裡的存檔資料夾路徑：2026-11-20 從有這一段的九份拿掉（裁定 2026-11-20-16），
檔內其他項目逐位元組不變。業務邏輯有歧義時，應回查
[`business-logic-provenance.md`](business-logic-provenance.md) 指定的儲存庫內證據，不從檔案封裝痕跡
自行推導新規則，也不要求來源專案繼續存在。

整理時以唯讀方式檢查工作簿結構、工作表清單與封裝中繼資料，確認其角色涵蓋科目配對、日期參考、
驗證、篩選與抽樣報告，以及工作底稿；整理當時十份檔案的 SHA-256 逐一等於 `new-je-tool/data/` 對應來源，拿掉存檔資料夾路徑之後九份的雜湊值已經不同。
`JE.xlsx` 與 `TB.xlsx` 沒有進入 `je-tool/data/`，因為它們是來源資料角色，不屬於這十份範例模板。

這項裁定只適用於上述十份頂層範例，不放寬真實案件、客戶資料或本機私人資料目錄的限制。

規則查核另用使用者提供的一份篩選條件工作簿 `〔檔名〕.xlsm`，檔名以〔檔名〕代替，真正的檔名不寫進文件。它不是上述十份版控範例或程式範本；
原件保留本機並由精確忽略規則排除，未改寫或刪除。來源版本、雜湊、儲存格對照及已裁定差異記在已歸檔的使用者回饋計畫，
可從[歷史文件索引](history/README.md)找到；程式條件目錄與合成固定答案納入 Git。建立、測試及發布 JET 不依賴此原件；
文件中的來源連結只供持有原件者查閱。

## 程式隨附範本

程式發布的八份模板位於 `src/JET/JET/Templates/`：

| `data/` 名稱 | 程式隨附狀態 |
|:---|:---|
| `AccountMapping.xlsx` | 同名打包 |
| `CriteriaSelectionReport.xlsx` | 同名打包 |
| `Holiday2025TW.xlsx` | 同名打包，放在程式的 Templates 資料夾；第二步畫面沒有取得範本的按鈕（裁定 2026-10-08-08） |
| `MakeUpDay2025TW.xlsx` | 同名打包，放在程式的 Templates 資料夾；第二步畫面沒有取得範本的按鈕（裁定 2026-10-08-08） |
| `INFReport.xlsx` | 同名打包；程式隨附內容不以 `data/` 版本覆蓋 |
| `PrescreeningReport.xlsx` | 同名打包 |
| `ValidationReport.xlsx` | 同名打包 |
| `WorkingPaper.xlsx` | 同名打包；程式隨附內容不以 `data/` 版本覆蓋 |
| `Holiday2024CN.xlsx` | 只保留在 `data/` |
| `MakeupDay2024CN.xlsx` | 只保留在 `data/` |

整理時只統一名稱，沒有改寫 `data/` 工作簿內容，也沒有替 2024 CN 檔案臆造程式用途。
範本與參考工作簿的檔名維持 `INFReport.xlsx` 與 `PrescreeningReport.xlsx`。JET 匯出到案件資料夾的檔名結尾另外定：
資料可靠性抽樣清單是 `INF_Report`，預篩選報告是 `Pre-screeningReport`（裁定 2026-11-23-12）。
舊版 IDEA JET 存檔的結尾是 `INFReport` 與 `PrescreeningReport`，JET 的檔名結尾和舊版不同是使用者指定的。

`INFReport.xlsx` 與 `WorkingPaper.xlsx` 的程式隨附版本曾在來源專案另做安全清理，因此刻意不與
`data/` 中的參考檔逐位相同。兩者用途不同，不是遷移漏檔。

隨附範本不留 Excel 存檔時記在活頁簿設定裡的存檔資料夾路徑（裁定 2026-11-20-15），因為範本會隨程式發出去，匯出的報告也從範本複製而來；
`data/` 的參考工作簿也拿掉了同一段（裁定 2026-11-20-16）。其餘六份隨附範本和 `data/` 的來源逐位元組相同，由測試核對。

## `legacy/`

`legacy/` 保存 IDEA、VBA、早期 .NET、流程圖與輔助工具。其文字來源已依目前權威檔名正規化，
目前整理後的結構與重新命名檔案就是最終保留版本；不再補回 `JE_Tool.ism`、重複的 VBA 匯出檔、舊路徑
副本或來源專案的逐位原文。詳細索引見
[`../legacy/README.md`](../legacy/README.md)。

真實案件與由真實案件產生的輸出不是 `data/` 的參考工作簿，也不屬於 `legacy/`。它們只放在被 Git 忽略的本機私人資料目錄，
例如 `data/test-case/`、`data/temporary-test-case/` 與 `data/legacy-parity-work/`，不進入 Git 追蹤的內容。
這些目錄可以在這台電腦讀取，用來核對業務邏輯，但不得寫入、複製進儲存庫，也不得送進聊天與外部服務。
驗證命令與測試只用合成資料，平常工作也不順便搜尋這些目錄。

舊專案的 `TestResults`、`StrykerOutput`、執行產物、`bin` 與 `obj`、執行階段的 `projects` 與本機私人資料目錄，
都不屬於 `data/`、程式隨附範本或 `legacy/`，也不是新驗證框架的輸入、判定基準或執行紀錄。它們可以暫留
舊的本機工作目錄；若日後要刪除該目錄，應先由使用者另行確認是否仍有需保留的私人或專案資料，
但不得為了關庫把這些內容加入 Git 或搬進 `je-tool`。
