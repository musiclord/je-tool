# 歷史文件

這個目錄保存歷史開發脈絡，包含 `je-tool` 成立前的紀錄及後續從現行文件移出的執行紀錄。
內容能解釋設計為什麼長成現在這樣、哪些選擇被試過又放棄，但它**不描述 `je-tool` 現在的行為或驗證狀態**。

先前這些檔案依來源專案分成兩個目錄。目前已依時間軸重組，因為開發是連續的一條線，來源專案的名稱
對後續開發沒有意義。原本兩個來源在 2026-06-20 交接，交接前後的 Git tree 相同；詳細關係見
[`2026-08-30-repository-lineage.md`](2026-08-30-repository-lineage.md)。

## 壓縮過的文件

`specs/` 底下的每一份計畫、設計書與證據，以及 `development-log.md` 與 `2026-09-18-feedback-execution-records.md`，
2026-11-01 依使用者的裁定壓縮成摘要（裁定 2026-11-01-09）。使用者原話、題目與回答、日期、數字與裁定照原文保留，
實作經過、驗證收據與重跑過程壓成結果；開發日誌裡疑似真實公司名稱與案件統計的兩處一併移除（裁定 2026-11-01-08）。
壓縮前的全文在提交 `85af454`，每份開頭都寫了取回的命令。`superseded/` 的舊版文件與其他歷史紀錄照原樣保留。

## 目錄

| 位置 | 內容 |
|:---|:---|
| [`2026-08-30-repository-lineage.md`](2026-08-30-repository-lineage.md) | 技術選型原因與資料庫演進、兩個來源專案的提交關係、遷移基準的核對數字與關庫裁定；2026-10-02 從現行文件移入，來源專案摘要在 `../data-and-legacy.md` |
| [`2026-09-07-filter-acceptance-records.md`](2026-09-07-filter-acceptance-records.md) | 2026-09-05 到 09-07 的篩選補充與操作驗收紀錄；2026-10-02 從 `../idea-replacement-scope.md` 移出 |
| [`2026-09-18-feedback-execution-records.md`](2026-09-18-feedback-execution-records.md) | 從回饋修正計畫與開發現況移出的歷次執行紀錄；原話與驗證保留，當時的下一步不再指導本輪 |
| [`2026-09-23-frontend-terminology-review.md`](2026-09-23-frontend-terminology-review.md) | 2026-09-22 到 09-23 畫面用語與呈現的核對紀錄；現行用語表已併入 `../jet-frontend-description.md` |
| [`2026-10-02-development-status-archive.md`](2026-10-02-development-status-archive.md) | 2026-09-17 到 09-23 寫在開發現況裡的逐輪進度敘述與較早的驗證數字，原文照抄 |
| [`2026-11-05-superseded-rulings.md`](2026-11-05-superseded-rulings.md) | 2026-11-05 以前被取代的裁定；裁定總表快到長度上限時從 `../rulings.md` 移出，原文照搬 |
| [`2026-11-10-source-comment-records.txt`](2026-11-10-source-comment-records.txt) | 2026-11-10 整理 `src/JET` 原始碼註解前的原文：含裁定編號、測試收據與修改經過的每一段註解，依檔案與行號排列（裁定 2026-11-10-11）；裡面的收據編號 2026-11-12 換成「〔收據編號已拿掉〕」，其餘照原樣（裁定 2026-11-12-27） |
| [`2026-11-10-source-comment-cleanup-records.md`](2026-11-10-source-comment-cleanup-records.md) | 2026-11-10 整理 `src/JET` 原始碼註解的做法、一起改的地方與檢查紀錄；計畫檔只留摘要（裁定 2026-11-10-11） |
| [`2026-11-11-frontend-test-comment-records.txt`](2026-11-11-frontend-test-comment-records.txt) | 2026-11-11 前端測試搬進 `src/JET` 前的註解原文與 19 個測試的原名稱，依搬移前在 `tools/tests` 的檔案與行號排列（裁定 2026-11-11-01、2026-11-11-02）；裡面的收據編號 2026-11-12 換成「〔收據編號已拿掉〕」，其餘照原樣（裁定 2026-11-12-27） |
| [`2026-11-13-prepared-by-user-full-name-records.md`](2026-11-13-prepared-by-user-full-name-records.md) | 2026-11-13 建案者改記 Windows 帳號的使用者全名：使用者原話、查到的原因、這次的修改與限制（裁定 2026-11-13-04） |
| [`2026-11-13-criteria-summary-header-records.md`](2026-11-13-criteria-summary-header-records.md) | 2026-11-13 條件篩選報告摘要頁第 4 列的四個欄名改回和舊版一樣保留：使用者原話、查到的原因與這次的修改（裁定 2026-11-13-03） |
| [`2026-11-12-custom-account-category-records.md`](2026-11-12-custom-account-category-records.md) | 2026-11-12 讓「在 JET 配對」與「用 Excel 配對」都能新增科目分類：使用者原話、查到的原因、這次的修改，以及 Agent 定、使用者同日確認的做法（裁定 2026-11-12-34） |
| [`2026-11-27-backend-rename-records.md`](2026-11-27-backend-rename-records.md) | 2026-11-27 整理後端程式名稱時改名的檔案，以及名稱裡的工作表序號換成什麼；讀到較早紀錄裡的舊檔名時，從這裡找現在的檔案（裁定 2026-11-27-07 到 2026-11-27-11） |
| [`test-change-records.md`](test-change-records.md) | 修改既有測試的原因與第一次失敗的情形，用文字寫、不寫收據編號；2026-11-10 起記在這裡，不寫進測試的註解 |
| [`2026-11-06-deferred-items-plan-execution-records.md`](2026-11-06-deferred-items-plan-execution-records.md) | 延後事項與前端整理計畫第 2 到第 21 步的做法與驗證紀錄；計畫快到長度上限時移出，原文照搬 |
| [`2026-10-20-sqlserver-archive.md`](2026-10-20-sqlserver-archive.md) | 使用者 2026-10-20 要求封存的全部 SQL Server 事項：延後事項、企業環境範圍與暫緩期間的修改清單；重新開發 SQL Server 時從這裡取回 |
| [`architecture-2026-08-30/`](architecture-2026-08-30/README.md) | 2026-08-30 產生的執行期架構圖與說明；之後程式已大改，只供參考 |
| [`development-log.md`](development-log.md) | 合併後的開發紀錄，依日期排列，新的在上。共 81 個條目 |
| [`specs/`](specs/) | 當時的設計書、驗證證據與已結束的計畫，檔名以日期開頭。7 份設計書（2026-06）、5 份證據（2026-07），2026-09-30 從 `docs/specs/` 移入的 7 份計畫（2026-08 至 2026-09），以及之後移入的 2026-09-17、2026-10-06、2026-10-15、兩份 2026-10-16、兩份 2026-10-19、2026-10-22、2026-10-29、2026-11-05 與 2026-11-09 計畫，以及 2026-12-02 移入的兩份 2026-11-06 與 2026-11-16 計畫。專案紀錄收斂計畫附錄一的六次確認頁回覆，2026-11-03 因長度上限先照原文搬進來 |
| [`superseded/`](superseded/) | 已被現行文件取代的舊版本，檔名以世代月份結尾 |

`superseded/` 的每一份都有對應的現行文件，查現況請看現行文件而不是這裡：

| 舊版本 | 現行文件 |
|:---|:---|
| `jet-guide-2026-06.md`、`jet-guide-2026-08.md` | [`../jet-guide.md`](../jet-guide.md) |
| `action-contract-manifest-2026-06.md`、`-2026-08.md` | [`../action-contract-manifest.md`](../action-contract-manifest.md) |
| `jet-frontend-description-2026-06.md`、`-2026-08.md` | [`../jet-frontend-description.md`](../jet-frontend-description.md) |
| `development-status-2026-06.md`、`-2026-08.md` | [`../development-status.md`](../development-status.md) |
| `docs-readme-2026-06.md`、`docs-readme-2026-08.md` | [`../README.md`](../README.md) |
| `windows-handoff-2026-06.md`、`-2026-08.md` | 人工驗收改由現行計畫承接，沒有常設清單 |
| `agent-frameworks-2026-08.md` | [`../../.agents/harness/agent-compatibility.md`](../../.agents/harness/agent-compatibility.md) |
| `sqlserver-online-handoff-deferred-2026-08.md` | 內容回收為 `docs/sqlserver-enterprise-deferred.md`，2026-10-20 再併入 [SQL Server 封存事項](2026-10-20-sqlserver-archive.md) |

`agent-frameworks-2026-08.md` 記錄了當時對 Claude Code 與 Codex 載入機制的逐項查證，包含各家官方文件的
轉址與版本。那些查證有時效性，引用前要重新確認，不能直接當成目前的平台行為。

## 歷史設計與證據清單

以下 12 份均為歷史文件。檔內當時的待驗收文字不自動成為目前待辦；現行承接狀態見下方「已結束的計畫」
及 `../development-status.md`。

### 已結束的計畫

2026-09-30 起 `docs/specs/` 只放進行中的計畫。下列計畫已完成開發或由後續計畫接續，移到 `specs/` 下保存；
標為待使用者驗收的計畫，仍須由使用者確認成果，不能因歸檔就視為驗收通過。

| 計畫 | 歸屬 | 查閱用途 |
|:---|:---|:---|
| [2026-08-28 驗證框架重建](specs/2026-08-28-harness-rebuild-plan.md) | 已完成 | 框架各階段、當時驗證與第一次失敗；操作命令改看 `../../tools/README.md`。 |
| [2026-08-29 Agent 治理與專案脈絡](specs/2026-08-29-agent-governance-and-context-plan.md) | 已完成 | 共用入口、背景及跨 session 規則的建立過程。 |
| [2026-08-30 儲存庫收斂](specs/2026-08-30-repository-consolidation-plan.md) | 已完成 | 文件整理與工具轉接；當時的 Git 授權不適用現在。 |
| [2026-09-01 欄位配對同步、支援日誌與損壞案件復原](specs/2026-09-01-frontend-sync-devlog-mutation-plan.md) | 已完成，使用者已驗收 | 配對同步、報告與工作檔拆分、底稿版本及變異測試。 |
| [2026-09-06 篩選流程修正](specs/2026-09-06-filter-workflow-correction-plan.md) | 已由 9/07 接續 | 「待判定」及獨立排除區域已被新裁定取代，不重新列待驗收。 |
| [2026-09-07 篩選收斂](specs/2026-09-07-filter-convergence-plan.md) | 已由 9/09 接續 | 九項篩選功能與第五步操作已驗收；公司三項於 9/17 回覆通過。 |
| [2026-09-09 第一至第四步回饋](specs/2026-09-09-user-feedback-steps-1-to-4-plan.md) | 已由 9/17 接續 | 原話、PBC 盤查及既有修正來源；未完成部分已併入現行計畫。 |
| [2026-09-17 使用者回饋與操作流程一致性修正](specs/2026-09-17-user-feedback-and-workflow-review-plan.md) | 已完成，使用者 2026-11-02 驗收 | 2026-10-05 完成交付前修正後移入。 |
| [2026-10-06 KCT 總帳資料整理需求與新版 JET 對照](specs/2026-10-06-kct-gl-requirements-plan.md) | 已完成，使用者 2026-11-02 驗收 | 第九節驗收回饋已完成實作、整合驗證與獨立複審；本輪依使用者裁定未執行 Gui。 |
| [2026-10-15 介面動態與驗證循環整理](specs/2026-10-15-motion-and-verification-plan.md) | 已完成 | 2026-10-16 結案；動態經使用者試用確認，Gui 改到另一個桌面，前後端資料形狀核對與審計規則固定答案盤點。 |
| [2026-10-16 架構文件與圖表維護](specs/2026-10-16-architecture-documentation-plan.md) | 已完成，使用者 2026-11-02 驗收 | 2026-10-22 移入；三輪圖表重繪與連線證據，以及併入的期末後分錄、支援日誌、報告匯出與欄位配對標註。 |
| [2026-10-16 資料表分頁與 Agent 文件整理](specs/2026-10-16-table-pagination-and-agent-docs-plan.md) | 已完成，使用者已驗收 | 2026-10-20 使用者指示收尾並提交推送後移入；明細表 200 筆分頁與表頭、Agent 文件收斂。 |
| [2026-10-19 跨資料庫審計結果一致性整合](specs/2026-10-19-cross-database-consistency-plan.md) | 已完成，使用者 2026-11-02 驗收 | 2026-10-20 移入；三種資料庫的審計結果一致與 SQL Server 實機驗證，後續 SQL Server 事項已封存。 |
| [2026-10-19 延後事項清理](specs/2026-10-19-deferred-items-cleanup-plan.md) | 已完成，使用者 2026-11-02 驗收 | 2026-10-20 移入；延後事項的六項處理、獨立複審，以及複審後五個新問題的裁定與修正。 |
| [2026-10-22 預篩選收斂、技術債與延後事項](specs/2026-10-22-prescreen-tech-debt-deferred-items-plan.md) | 已完成，使用者大致確認 | 2026-10-30 移入；十一個階段的延後事項與技術債、驗收期間的修正、整體複審，以及 2026-10-29 的底稿外觀與畫面整理、合併常用篩選條件。 |
| [2026-10-29 專案紀錄收斂與判斷依據](specs/2026-10-29-records-and-judgment-basis-plan.md) | 已完成，使用者 2026-12-02 驗收 | 2026-11-04 移入；裁定總表與名詞表、照名詞表改名與重構、現行文件改寫與歷史文件壓縮、重繪架構圖，以及驗收時提出的五項改善。確認頁回覆的原文在[另一份文件](specs/2026-10-29-records-and-judgment-basis-plan-replies.md)。 |
| [2026-11-05 延後事項與前端整理](specs/2026-11-05-deferred-items-and-frontend-plan.md) | 已完成，使用者 2026-12-02 驗收 | 2026-11-06 移入；延後事項與前端整理、IDEA 版 JET 功能比對後的修改、SQLite 上線前的補強、推送前補齊的測試，以及提交前複審的修正。第 2 到第 21 步的做法與驗證紀錄另存在[執行紀錄](2026-11-06-deferred-items-plan-execution-records.md)。 |
| [2026-11-06 短期上線只保留 SQLite](specs/2026-11-06-sqlite-only-release-plan.md) | 已完成，使用者 2026-12-02 驗收 | 2026-12-02 移入；DuckDB 與 SQL Server 的產品程式、測試、套件與驗證路線暫時刪除，還原點是提交 `7e88b7b`。同一份計畫也做了「核准日不在期間」的明細加「傳票核准日」欄、兩份檔案欄位資訊工作表拿掉 V.2019，以及來源檔正被 Excel 開著時照樣匯入並提醒。接回 DuckDB 與 SQL Server 的事 2026-12-02 改列擱置。 |
| [2026-11-06 首次 SAT 文件製作](specs/2026-11-06-sat-initial-documents-plan.md) | 已完成，使用者 2026-12-02 驗收 | 2026-12-02 移入；`docs/SAT/` 照公司的文件目錄編排與產生、送審只提交 `src/JET` 的調整、原始碼註解整理、審計邏輯收進 `AuditCore`、發布副本同步工具、命名規範與後端改名、案件資料庫改為比對結構，以及註解不透露內部資訊的改寫。送審文件還要補的涵蓋率說明記在「2026-12-02：涵蓋率偏低處的說明與沒有呼叫端的程式」一節，由下一版使用意見計畫的最後一步承接。 |
| [2026-11-09 一般使用者權限與單一執行檔的 Gui 測試](specs/2026-11-09-standard-user-gui-plan.md) | 已完成，使用者 2026-11-09 驗收 | 2026-11-09 移入；所有 Gui 情境改用拿掉系統管理員權限的身分啟動 JET 並記錄結果、新增單一執行檔關閉後重新開啟同一個案件的情境，以及 `Package` 封裝前檢查的修正。新取的名稱列在計畫的「使用者確認的名稱」；現行做法改看 `../../tools/README.md`。 |
| [2026-11-09 由底稿匯入欄位](specs/2026-11-09-import-fields-from-working-paper-plan.md) | 已完成，使用者 2026-11-10 驗收 | 2026-11-10 移入；第三步「從報告帶入配對」改名為「由底稿匯入欄位」並支援舊版 IDEA JET 的工作底稿、借貸代碼說明的來回帶入，以及已存內容讀不出來時的處理。第二組私人案件的正式驗證還沒做。 |
| [2026-11-09 WebView2 捲動卡頓修正](specs/2026-11-09-scroll-performance-plan.md) | 已完成，使用者 2026-11-10 驗收 | 2026-11-10 移入；標題列的玻璃、流程軸線與目前步驟的圓環改成 `aria-hidden` 的小元素，外觀不變，並加上測試與前端設計規則。 |
| [2026-11-09 TB 多檔匯入](specs/2026-11-09-tb-multi-file-import-plan.md) | 已完成，使用者 2026-11-10 驗收 | 2026-11-10 移入；TB 的畫面說明改成和 GL 同一套句子、欄名不同時的錯誤訊息改成共用同一句，以及 TB 多檔的前後端測試。 |
| [2026-11-16 診斷日誌補強](specs/2026-11-16-diagnostic-log-plan.md) | 已完成，使用者 2026-12-02 驗收 | 2026-12-02 移入；日誌補記長時間操作、慢查詢與匯出進度，以及同期交辦的資料庫條件式、文字條件的多個值、日期讀不成時改成提醒、隨機種子與案件設定以案件資料庫為準、輸出筆數紀錄、處理紀錄、篩選條件和舊版的差異、隱式狀態機的修正與完整性測試的科目名稱。 |

### 設計書與證據

| 日期 | 文件 | 保存用途 |
|:---|:---|:---|
| 2026-06-20 | [全量明細基礎設施設計](specs/2026-06-20-full-detail-pagination-design.md) | 明細分頁設計來源。 |
| 2026-06-20 | [編製人員升級設計](specs/2026-06-20-preparer-escalation-design.md) | 授權清單與低頻規則設計來源；本輪對照 D08、D09、D32。 |
| 2026-06-21 | [低頻科目升級設計](specs/2026-06-21-low-frequency-account-escalation-design.md) | 低頻科目來源；本輪筆數與張數依現行程式及新裁定區分。 |
| 2026-06-21 | [多情境逐列 tag 矩陣設計](specs/2026-06-21-tag-matrix-design.md) | 情境、傳票與分錄矩陣的設計來源。 |
| 2026-06-21 | [測試案件資料擴充與欄位配對介面優化](specs/2026-06-21-test-case-data-and-mapping-ui-design.md) | 當時的測試資料與配對介面設計。 |
| 2026-06-21 | [匯出底稿 writer 設計](specs/2026-06-21-workpaper-export-writer-design.md) | 串流底稿輸出的設計來源。 |
| 2026-06-22 | [案件命名與操作修正設計](specs/2026-06-22-project-naming-and-ux-fixes-design.md) | 案件名稱、步驟切換及授權人員預覽的歷史設計。 |
| 2026-07-27 | [step4-1 Legacy 基準](specs/2026-07-27-step4-1-legacy-baseline.md) | 當時的語意及效能基準。 |
| 2026-07-27 | [step4-1 prepared-session 效能證據](specs/2026-07-27-step4-1-prepared-performance.md) | 集合式查詢的歷史量測。 |
| 2026-07-28 | [Excel 與 WorkingPaper 驗收修補證據](specs/2026-07-28-acceptance-repair.md) | 當時匯出及可讀性問題與後續驗收紀錄。 |
| 2026-07-30 | [Claude Design 前端整合](specs/2026-07-30-claude-design-frontend-integration.md) | 已棄用設計交接方式的整合紀錄。 |
| 2026-07-30 | [預篩選月份聚合量測](specs/2026-07-30-prescreen-monthly-aggregation-benchmark.md) | 當時聚合圖形取捨的量測證據。 |

## 這些副本被改過什麼

- legacy 腳本的檔名改成現行檔名：副本裡的 `legacy/idea-script.bas` 原文是 `legacy/ideascript.bas`，
  `legacy/idea-tool.bas` 原文是 `legacy/JE_Tool.ism`（使用者 2026-10-01 裁定以現行檔名為準）。原件的前言沒有帶入；
  五個指向舊目錄的連結改指現行目錄。
- 報表工作簿的檔名只有部分段落同步為 `data/` 的現行名稱（`ValidationReport.xlsx`、`AccountMapping.xlsx`、`INFReport.xlsx`、
  `PrescreeningReport.xlsx`），其他段落仍是原文寫法，例如 `INF_Report`、`Pre-screeningReport`。
- 已棄用的真實案件 fixture 敘述不再作為現行測試要求。
- 私人使用者路徑與組織信箱已改成中性 placeholder；秘密字面值不保留。
- 2026-08-30 合併開發紀錄時只重新排序並補上分界說明，沒有改動任何條目的文字、數字、條件、例外或
  使用者裁定。同一次把移動後失效的相對連結改成正確深度。

因為內容經過上述調整，本目錄不宣稱與來源逐位相同。未修改的原文、精確舊路徑與舊 commit blame 都在
保留範圍之外；不要為了補回它們把來源 Git history、mirror、bundle 或未分類 snapshot 匯入 `je-tool`，
也不要把來源專案的存在當成日常開發前提。

## 紀錄粒度

`development-log.md` 在 2026-06-29 前後粒度不同：之後是逐輪的完整條目，之前有一段是事後補寫的區間
摘要。兩段在 2026-06-20 到 2026-06-23 重疊但不矛盾，檔案中的分界說明有寫清楚差異。

一般閱讀先回到 [`../README.md`](../README.md)。
