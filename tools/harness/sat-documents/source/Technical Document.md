---
title: Software Technical Document
body: 內文2
toc: true
---
## 1. Document Overview & Control

| 項目 | 內容 |
|---|---|
| 軟體名稱 | JE TOOL（以下簡稱 JET） |
| 軟體版本 | v1.0.0.0 |
| 文件目的 | 記錄 JET 的功能範圍、技術架構、設計與相關參考資料，供開發、測試、維護及交接使用。 |

## 2. Software Overview & Scope

JET 為總帳測試工具，供 KCT、ITA 等相關人員進行總帳資料測試與底稿產出作業。

**系統邊界、使用假設與限制**

| 項目 | 內容 |
|---|---|
| 系統邊界 | JET 在本機讀取來源檔，將查核結果、報告與工作底稿存入案件資料夾。 |
| 使用假設 | GD 環境採用 Windows 11 x64，並已安裝 WebView2 Runtime 與 Microsoft 365（含 Access）。 |
| 限制 | 使用者須能讀取來源檔，存放各案件的案件根資料夾須位於本機磁碟。 |
| 不在範圍內的項目 | 查核團隊自行向受查者取得總帳（GL）與試算表（TB）。 |

**操作步驟**

| 步驟 | 功能 |
|---|---|
| 建立案件 | 輸入案件名稱與查核期間，期末財報準備日可於建立案件後補填。 |
| 匯入資料 | 匯入 GL 與 TB，視需要加入國定假日、補班日及授權編製人員清單。 |
| 欄位配對 | 將來源欄位對應到標準欄位，確認後產生標準化的 GL 與 TB。 |
| 資料驗證與測試 | 執行完整性測試、借貸不平測試、資料缺漏輔助檢視與資料可靠性測試，並可設定科目配對及執行預篩選。 |
| 進階條件篩選 | 組合篩選條件，檢視符合條件的傳票與分錄，並儲存篩選情境。 |
| 匯出底稿 | 選取要納入工作底稿的情境，並可一併匯出預篩選報告。未選取情境時，工作底稿不含篩選結果。 |

## 3. Requirements & Constraints

功能需求以舊版 JET 的功能與查核團隊的作業需求為準，查核程序的名稱以及報告與工作底稿的格式則沿用舊版 JET。

**功能需求**

- 匯入 GL、TB 及參考資料，依使用者確認的欄位配對整理資料。
- 保存案件設定與操作進度，供使用者查閱摘要及分頁明細。
- 依進階篩選條件找出分錄，輸出報告、抽樣清單與工作底稿。
- 資料異動後，清除受影響的結果與篩選情境，並將相關報告標示為過期。

**非功能需求與限制**

| 項目 | 內容 |
|---|---|
| 效能 | 效能測試方式見第 12 節。 |
| 可用性與擴充性 | JET 為單機桌面應用程式，無常駐服務。 |
| 安全性 | 見第 10 節。 |
| 匯入格式 | Excel（.xlsx、.xlsm、.xls）、以分隔符號分欄的文字檔（.csv、.txt）與 Access（.mdb、.accdb）。 |
| 匯出格式 | 報告與工作底稿採用 Excel（.xlsx）格式。 |
| 其他限制 | 使用環境見第 2 節，已知限制見第 17 節。 |

**驗收與參考資料**

| 項目 | 內容 |
|---|---|
| 驗收標準 | 自動化測試全數通過，且經 Code Review 核准。 |
| 需求參考資料 | 使用者提供的架構圖。 |

## 4. Technology Stack & Dependencies

JET 以 C# 處理應用流程，前端與後端透過 WebView2 傳送 JSON 訊息。案件資料由 SQLite 儲存及查詢，畫面只載入摘要與當頁明細。

**內部模組與相依關係**

| 項目 | 內容 |
|---|---|
| 專案組成 | 各模組編譯成同一個 assembly，職責見第 6 節。 |
| 請求處理 | Bridge 依請求名稱呼叫 Application 中對應的處理程式（handler）。 |
| 查核與資料存取 | Application 呼叫 AuditCore 的入口類別 JetAuditProgram 執行查核，並透過 Domain 與 AuditCore 定義的介面存取資料。 |
| 相依方向 | Domain 不相依於其他模組，Application 與 Bridge 不直接相依於 Infrastructure，Infrastructure 也不相依於 Application，這些限制由架構測試檢查。 |

**版本、外部相依項目與相容性**

| 項目 | 內容 |
|---|---|
| 語言與框架 | C# 14、.NET 10（net10.0-windows）與 WinForms。 |
| 執行環境 | 發布檔適用於 win-x64，並內含 10.0.16 以上版本的 .NET 10 runtime。 |
| WebView2 | 以 Microsoft.Web.WebView2 1.0.4402.50 開發，執行時採用使用者電腦已安裝的 WebView2 Runtime。 |
| 前端 | 以 HTML、CSS 與 JavaScript 撰寫，未使用前端框架，也無須另行建置，圖表採用 Apache ECharts。 |
| 資料庫 | 透過 Microsoft.Data.Sqlite 10.0.16 與 SQLitePCLRaw.bundle_e_sqlite3 3.0.5 存取 SQLite 3.55.0。 |
| 檔案讀寫 | 以 DocumentFormat.OpenXml 3.5.1 讀取 .xlsx、.xlsm 並輸出 .xlsx，以 ExcelDataReader 3.9.0 讀取 .xls，文字檔由 .NET 直接讀取。 |
| Access | 透過 System.Data.OleDb 與 x64 版 Microsoft.ACE.OLEDB.16.0 讀取資料表。 |
| 使用者全名 | JET 啟動時以 Windows 的 ADSI WinNT 查詢使用者全名，網域帳號可能需連線至網域控制站。使用者建立案件時，JET 最多等候 3 秒，查詢失敗或逾時則記錄帳號短名。 |

第 5.1 節列出元件版本與授權，第 6 節說明技術選擇的理由與取捨。

**請求種類**

| 請求 | 用途 |
|---|---|
| project.* | 管理案件、儲存操作進度與釋放案件鎖。 |
| import.* | 預覽及匯入 GL、TB 與參考資料。 |
| mapping.* | 帶入配對草稿並確認欄位配對。 |
| accountMapping.save | 儲存科目配對。 |
| accountCategory.save | 儲存科目分類。 |
| calendar.setNonWorkingDays | 設定每週休息日。 |
| validate.run、prescreen.run | 執行資料驗證與預篩選。 |
| filter.* | 預覽條件、管理及檢查篩選情境。 |
| query.* | 分頁查詢來源資料與查核結果。 |
| export.* | 輸出報告、工作底稿與科目配對範本。 |
| log.*、support.log.export | 讀寫「訊息」區的紀錄及匯出支援日誌。 |
| host.* | 選取檔案、開啟案件資料夾或結束 JET。 |
| operation.cancel、system.* | 取消作業、檢查連線或取得登入帳號。 |
| dev.*、demo.*、project.loadDemo | 僅在 Debug 組態下提供，見第 10.1 節。 |

**JSON 訊息**

前端以 requestId 配對請求與回應，後端另提供 correlationId 供查閱支援日誌。

| 訊息 | 主要欄位 | 用途 |
|---|---|---|
| 請求 | requestId、action、payload | action 指定作業，例如 validate.run 代表資料驗證，payload 提供該項作業的參數。 |
| 成功回應 | ok、data | ok 為 true 時，data 提供作業結果。 |
| 失敗回應 | ok、error | ok 為 false 時，error 提供 JetErrorCodes 定義的錯誤碼及中文錯誤訊息，必要時附上欄位名稱與錯誤明細。 |
| 進度事件 | event、requestId、data | 前端依事件更新匯入、欄位配對或匯出的進度，作業結果以最後的回應為準。 |

請求未設逾時，但使用者可取消作業。「訊息」區的紀錄寫入失敗時，前端會在下次畫面狀態變更時重送，其他請求則不會自動重送。

## 5. Dependency Security: SBOM & SCA

### 5.1 SBOM Inventory & Traceability

| 項目 | 內容 |
|---|---|
| 清冊範圍 | JET 1.0.0.0 直接引用 12 個 NuGet 套件，含間接引用共 23 個，清冊另列出 JET/wwwroot 的前端元件。 |
| 排除項目 | 清冊不含測試專案專用的 34 個套件、Windows、Microsoft Office、Access Database Engine、WebView2 Runtime 及 .NET runtime，其中 .NET runtime 的弱點核對結果見第 5.2 節。 |
| 編製與維護 | 套件異動時，開發人員依套件還原結果核對名稱與版本，並依元件的授權聲明更新清冊。清冊以專案檔案為準，未掃描發布檔。 |
| 清冊管理 | 清冊列於本節並隨本文件分發，存取權限與保存期限均與本文件相同。 |

清冊依直接引用、間接引用與前端元件分類，列出的元件均無須另購商業授權。

| 直接引用的 NuGet 套件 | 版本 | 授權 |
|---|---|---|
| ClosedXML | 0.105.1 | MIT |
| DocumentFormat.OpenXml | 3.5.1 | MIT |
| ExcelDataReader | 3.9.0 | MIT |
| ExcelNumberFormat | 1.2.0 | MIT |
| Microsoft.Data.Sqlite | 10.0.16 | MIT |
| Microsoft.Extensions.Logging | 10.0.16 | MIT |
| Microsoft.Extensions.Logging.Abstractions | 10.0.16 | MIT |
| Microsoft.Web.WebView2 | 1.0.4402.50 | Microsoft WebView2 SDK 授權（BSD-3-Clause 形式） |
| SixLabors.Fonts | 1.0.1 | Apache-2.0 |
| SQLite | 3.55.0 | 公有領域 |
| SQLitePCLRaw.bundle_e_sqlite3 | 3.0.5 | Apache-2.0 |
| System.Data.OleDb | 10.0.16 | MIT |

| 間接引用的套件與內含元件 | 版本 | 授權 |
|---|---|---|
| ClosedXML.Parser | 2.0.0 | MIT |
| DocumentFormat.OpenXml.Framework | 3.5.1 | MIT |
| Microsoft.Data.Sqlite.Core | 10.0.16 | MIT |
| Microsoft.Extensions.DependencyInjection | 10.0.16 | MIT |
| Microsoft.Extensions.DependencyInjection.Abstractions | 10.0.16 | MIT |
| Microsoft.Extensions.Options | 10.0.16 | MIT |
| Microsoft.Extensions.Primitives | 10.0.16 | MIT |
| RBush.Signed | 4.0.0 | MIT |
| SQLitePCLRaw.config.e_sqlite3 | 3.0.5 | Apache-2.0 |
| SQLitePCLRaw.core | 3.0.5 | Apache-2.0 |
| SQLitePCLRaw.provider.e_sqlite3 | 3.0.5 | Apache-2.0 |

| 前端元件 | 版本 | 授權 |
|---|---|---|
| Apache ECharts（含 d3.js 子元件） | 6.1.0 | Apache-2.0（d3.js 採 BSD-3-Clause） |
| ZRender | 6.1.0 | BSD-3-Clause |
| tslib | 2.3.0 | 0BSD |
| Fluent UI System Icons | 1.1.344 | MIT |
| Instrument Sans | Google Fonts v4 | SIL Open Font License 1.1 |
| Noto Sans TC | 2.004-H2 | SIL Open Font License 1.1 |

### 5.2 SCA & Remediation

| 項目 | 內容 |
|---|---|
| 查詢範圍 | 開發人員於 2026-12-22 以 .NET 10 SDK 查詢直接及間接引用套件的已知弱點與停止維護通知，並核對 .NET runtime、原生 SQLite 與前端元件的弱點公告。 |
| NuGet 套件 | nuget.org 未列出第 5.1 節 23 個套件的已知弱點或停止維護通知。 |
| .NET runtime | JET/JET.csproj 將發布檔內含的 .NET runtime 最低版本訂為 10.0.16，該版本已包含原廠 2026-12-08 發布的安全修正。建置環境的 SDK 內建較舊的 runtime 時，發布檔改用 10.0.16。 |
| SQLite | CVE-2025-6965 影響早於 3.50.2 的 SQLite 版本，JET 採用的 3.55.0 不受影響。原廠於 3.54.0 修正的其他弱點，3.55.0 也已包含修正。 |
| 全文檢索 | CVE-2026-152923 及 CVE-2026-154739 至 CVE-2026-154742 的影響範圍包含 3.55.0。原生程式庫已編入全文檢索功能 FTS5，但 JET 目前未使用該功能，尚未確認 JET 會觸發這五項弱點。部分通報另涉及來自外部的資料庫檔案，原廠發布修正或 JET 的案件讀取方式變更時，由開發人員重新評估。 |
| Apache ECharts | CVE-2026-45249 涉及 Lines series 圖表的提示文字，JET 未使用該圖表類型，且採用的 6.1.0 已包含修正。 |
| 授權 | 各元件的授權見第 5.1 節。 |
| 處置責任 | 開發人員依 Design Principle.docx 第 8 節查詢及處置弱點。 |
| 通報核對 | SQLite 原廠指出，部分通報無法重現，疑為生成式 AI 產生的不實內容。CVE Program 已撤銷 CVE-2026-51296、CVE-2026-51297、CVE-2026-51300、CVE-2026-51302、CVE-2026-51303 及 CVE-2026-51304，「全文檢索」一列的五項 FTS5 通報則仍為公開狀態，由開發人員持續追蹤。 |
| 誤判與例外 | 開發人員將通報判定為誤報時，須記錄公告狀態及判定依據。需例外核准時，由複核人員記錄核准結果。 |
| 核准政策 | 元件核准與授權政策、合併與發布的阻擋條件。 |

下列命令用於查詢已知弱點，將 --vulnerable 改為 --deprecated 後，可查詢已停止維護的套件。

```
dotnet package list --project JET/JET.csproj `
  --no-restore --vulnerable --include-transitive `
  --format json --output-version 1
```

### 5.3 CI/CD & Release Evidence

| 項目 | 內容 |
|---|---|
| 套件異動 | 更新套件後，開發人員重新查詢弱點並更新元件清冊。 |
| 發布佐證 | 1.0.0.0 的元件清冊及查詢結果見第 5.1、5.2 節，發布流程見第 13 節。 |

## 6. System Architecture

系統架構文件：請參閱下列資料夾（路徑相對於上層文件資料夾）：

.\Diagrams

![系統架構圖](diagrams/framework.png)

| 層級 | 模組 | 職責 |
|---|---|---|
| Host | Program、Form1、AppCompositionRoot | 建立主視窗、初始化 WebView2，並組裝各模組所需的物件。 |
| Presentation Layer | JET/wwwroot、Bridge | 呈現資料、分派請求並回傳進度與結果。 |
| Application Layer | Application | 檢查請求參數，依作業順序讀取案件資料、執行查核並儲存結果。 |
| Domain Layer | AuditCore、Domain | 定義查核邏輯、資料格式與存取介面，並將查核條件轉成 SQL。 |
| Infrastructure Layer | Infrastructure | 讀取來源檔、存取案件資料庫，輸出報告及工作底稿，並記錄作業過程。 |

| 作業 | 執行方式 |
|---|---|
| 開啟案件 | JET 開啟案件時會鎖定該案件，避免另一個 JET 視窗同時開啟。 |
| 執行請求 | 一般作業在背景執行，選取檔案、取消作業等操作則由視窗的主執行緒處理。 |
| 同時執行 | 開啟案件、變更資料與匯出檔案一次只能執行一項，唯讀查詢則可同時執行。 |
| 關閉視窗 | 作業結束後，使用者才能關閉視窗。若有尚未儲存的科目分類，JET 會先請使用者選擇是否儲存。關閉前，JET 會記錄目前所在的步驟，並解除案件鎖定。 |

| 架構說明 | 理由 | 取捨 |
|---|---|---|
| 資料庫分頁查詢 | 無須將整份總帳載入記憶體。 | 每次翻頁均須查詢資料庫。 |
| 金額以 Int64 儲存 | 以整數加總和比對，避免浮點誤差。 | 金額精度固定到小數點後四位。 |
| 執行檔內含 .NET runtime | 使用者無須另行安裝 .NET。 | 更新 runtime 時須重新發布 JET。 |

## 7. Diagrams & Technical Design

圖表與技術設計文件：請參閱下列資料夾（路徑相對於上層文件資料夾）：

.\Diagrams

| 圖表 | 內容 | 檔案 |
|---|---|---|
| 系統架構圖 | 系統組成、外部軟體與資料流向。 | Diagrams/System Architecture |
| 元件圖 | 各層的元件、介面與相依關係。 | Diagrams/Structure Diagrams/Component Diagram |
| 部署圖 | 執行時的程序、外部軟體與檔案位置。 | Diagrams/Structure Diagrams/Deployment Diagram |
| 類別圖 | 資料驗證與匯出底稿的主要類別。 | Diagrams/Structure Diagrams/Class Diagram |
| 活動圖 | 資料驗證與測試流程。 | Diagrams/Behavior diagrams/Activity Diagram |
| 實體關聯圖（ERD） | 案件資料表與查詢時的關聯欄位。 | Diagrams/ERD |
| 開發至部署的流程圖 | 各階段的作業與文件。 | Workflow.xlsx |

| 項目 | 內容 |
|---|---|
| 資料流程 | 來源資料經欄位配對後轉為標準格式，再由 SQLite 依查核條件產生結果，供使用者查詢及匯出。 |
| 信任邊界 | JET 與 WebView2 在同一個 Windows 登入工作階段內交換資料。 |
| 外部輸入 | 外部輸入包括使用者選取的檔案、前端請求及 Windows 回傳的使用者全名，輸入檢查見第 10.1 節。 |

## 8. Source Code Structure & Development Standards

原始碼結構與開發規範：請參閱下列檔案（路徑相對於上層文件資料夾）：.\Design Principle.docx

下表的位置以 JET.slnx 所在的資料夾為起點。

| 位置 | 內容 |
|---|---|
| JET.slnx | 包含應用程式專案 JET/JET.csproj 與測試專案 tests/JET.Tests/JET.Tests.csproj。 |
| JET | Program.cs 為程式進入點，Form1.cs 建立主視窗，AppCompositionRoot.cs 組裝各模組。 |
| JET/wwwroot | index.html 為主頁面，六個操作步驟的程式位於 js/steps。 |
| JET/Bridge | WebView2 訊息的收發與請求分派。 |
| JET/Application | 各項請求的 handler、共用處理程序與介面。 |
| JET/AuditCore | 資料驗證、篩選、查詢與報告所用的查核邏輯。 |
| JET/Domain | 資料型別、欄位與篩選規則，以及判定結果是否過期的條件。 |
| JET/Infrastructure | 讀寫案件資料庫及檔案，輸出報告並記錄日誌。 |
| JET/Templates | 報告、工作底稿與科目配對範本，以及國定假日與補班日的範例檔。 |
| JET/Properties/PublishProfiles | 發布設定檔 FolderProfile.pubxml。 |
| tests/JET.Tests | 後端測試及架構測試。 |
| tests/frontend | 前端測試。 |

撰寫與命名慣例詳閱 Design Principle.docx 第 4 節，commit 慣例詳閱該文件第 7 節。

## 9. Data Design & Management

資料設計與管理文件：請參閱下列資料夾（路徑相對於上層文件資料夾）：

.\Diagrams

JET 為每個案件建立資料夾，並以案件名稱命名。ERD 的連線表示查詢時使用的關聯欄位，資料庫未宣告外鍵。

| 資料 | 儲存方式 |
|---|---|
| 案件檔案 | jet.db 儲存案件資料，project.json 記錄設定與進度，reports.json 記錄報告檔名與狀態。 |
| 來源與標準化資料 | 資料表 pbc_gl 與 pbc_tb 以 JSON 保留匯入的每一列原始值。使用者確認欄位配對後，JET 產生標準化的資料表 gl 與 tb，其中 gl 另記錄分錄是否納入測試及排除原因。 |
| 查核結果 | 資料庫分別保存驗證結果、抽樣紀錄、預篩選結果及符合篩選條件的分錄。 |
| 資料格式 | 金額以整數儲存，日期格式為 yyyy-MM-dd。JET 會去除文字的前後空白，文字超過欄位長度時回覆錯誤。 |
| 機密資訊 | 案件可能包含受查者資料與人員姓名。案件設定檔及資料庫保留建案者姓名或帳號短名，供報告填入「Prepared by」欄位。 |

| 管理項目 | 處理方式 |
|---|---|
| 寫入與取消 | JET 以一筆資料庫交易匯入同一批來源檔，作業失敗或取消時會撤銷整筆交易。 |
| 完整性核對 | 使用者確認欄位配對時，JET 記錄存入筆數及借貸合計，資料驗證時再與 gl 核對。GL 與 TB 的科目金額有差異時，JET 顯示提醒，使用者仍可繼續作業並在底稿說明原因。 |
| 案件設定 | 建立案件後，資料庫禁止變更查核期間、金額存放倍率、民國年選項、隨機種子序號及建案者。設定檔與資料庫不一致時，JET 以資料庫為準並顯示提示。 |
| 資料異動 | 使用者重新匯入 GL 或 TB，或確認欄位配對後，JET 會清除所有結果、篩選情境及科目配對，其他異動只清除受影響的結果與情境。JET 同時將相關的報告及工作底稿標示為過期。 |
| 版本與移轉 | 開啟案件時，JET 檢查設定檔的格式版本，並核對資料庫的資料表、欄位、索引與觸發程序。 |
| 保存與刪除 | 案件由使用者保存。刪除案件時，JET 先列出報告及工作底稿數量，經使用者確認後永久刪除整個案件資料夾。 |
| 備份與復原 | 備份時，使用者先關閉 JET，再複製整個案件資料夾，復原時則將備份以原名稱放回案件根資料夾。 |

案件根資料夾預設為 `%USERPROFILE%\JET`，可透過環境變數 JET_PROJECTS_ROOT 指定其他本機位置。

## 10. Application Security & GitHub Security

### 10.1 Application Security

應用程式安全性文件與佐證報告：請參閱下列資料夾（路徑相對於上層文件資料夾）：.\Github Security Reports

Github Security Reports 資料夾目前無報告。

| 項目 | 現行控制 |
|---|---|
| 身分驗證與授權 | JET 在本機執行，沿用 Windows 登入身分與資料夾權限，無須另行登入。 |
| 來源檔 | JET 只以唯讀方式開啟支援格式的檔案，且不執行檔案內的巨集。 |
| 案件與輸出路徑 | 案件名稱限 100 字以內，且不得使用 Windows 保留名稱。案件路徑不得包含指向其他位置的檔案系統連結，報告與工作底稿僅能寫入案件資料夾。 |
| 報告與工作底稿 | 檔案寫入完成後，JET 才以正式檔名儲存。再次匯出報告時，新報告會取代同名報告，工作底稿則每次匯出均於檔名加註匯出時間並另存新檔。 |
| 請求參數 | 執行請求前，JET 檢查欄位格式、日期範圍及筆數上限，檢查未通過時回覆錯誤碼與中文錯誤訊息。 |
| 資料庫查詢 | 查詢時以 SQL 參數傳入資料值，無法使用參數的項目，例如欄位名稱，只能從程式預先定義的清單選取。 |
| WebView2 | 只允許開啟本機頁面 https://app.jet.local，禁止開啟新視窗或從網頁直接呼叫後端物件。頁面的內容安全原則只允許載入 JET 附帶的檔案，並禁止執行行內程式碼及連線至外部網址。 |
| 發布組態 | 資料庫檢視、診斷日誌、示範資料、WebView2 開發人員工具、瀏覽器快速鍵與右鍵選單僅在 Debug 組態啟用。 |
| 機密管理 | JET 不使用密碼、金鑰、token 或含密碼的連線字串。發生未預期的例外時，後端不會將詳細內容傳至前端。 |

### 10.2 GitHub & Repository Security

GitHub 與程式碼儲存庫安全性文件與佐證報告：請參閱下列資料夾（路徑相對於上層文件資料夾）：.\Github Security Reports。SBOM/SCA 政策與佐證請參閱第 5 節。

| 項目 | 設定 |
|---|---|
| 存取權限 | ==待填寫== |
| Branch protection、required reviews 與 required checks | ==待填寫== |
| Secret scanning 與 push protection | ==待填寫== |
| Code scanning | ==待填寫== |
| Dependabot alerts 與 dependency review | ==待填寫== |
| 安全警示的處理 | ==待填寫== |
| Workflow permissions | ==待填寫== |

## 11. Code Review

程式碼審查文件與佐證紀錄：請參閱下列資料夾：.\Code Review

| 項目 | 內容 |
|---|---|
| 複核流程 | 開發人員送交變更說明、需求依據、受影響的程式與版本、測試報告及固定值清單，再由複核人員核對測試結果、執行人工複核並記錄結論。 |
| 驗收依據與測試佐證 | 以自動化測試結果為主要驗收依據，詳閱 Code Review/Unit test Report.xlsx。 |
| 人工複核範圍 | 針對直接影響查核結果的六項核心查核邏輯，檢查寫在程式中的固定值與規則。 |
| 安全與第三方元件 | 檢查項目包括輸入檢查、例外處理與機密資訊的處理，第三方元件的檢查結果見第 5.2 節。 |
| 發現事項 | 發現事項記錄於 Code Review/Code review.xlsx，開發人員修正後重新執行受影響的測試，再送交複核。 |
| 核准條件 | 核准前，必要測試須全數通過，人工複核須已完成，固定值與規則須經接受或修正，且不得有未解決的發現事項。無法合理執行的檢查，須由指定核准人例外核准。 |

複核程序與核准條件詳閱 Code Review/Code review rule.docx 第 5、6 節。

## 12. Testing & Quality Assurance

請參閱下列檔案（路徑相對於上層文件資料夾）：

.\New JE Tool_SAT Test Scenario & Results.xlsx

.\New JE Tool_SAT Test Scenario & Results_進階篩選測試.xlsx

| 測試類型 | 核對內容 |
|---|---|
| 單元測試 | 以 xUnit v3 核對查核邏輯、來源值的整理規則與各項請求的回應，部分規則另以 FsCheck 產生的隨機輸入核對。 |
| 整合測試 | 在暫存的 SQLite 案件資料庫執行匯入至匯出的流程，再讀回 Excel 檔核對內容。 |
| 架構測試 | 檢查模組間的相依方向，並確認其他模組未重複定義 AuditCore 的查核條件。 |
| 前端測試 | 以 Node.js 模擬網頁與後端回應，檢查使用者操作後的畫面變化。 |
| 回歸測試 | 修改程式後執行受影響的測試，發布前執行全部自動化測試。 |
| 效能測試 | 另以 1,000,000 筆合成 GL 資料量測匯入至匯出的耗時與記憶體用量。 |
| 安全測試 | 查詢 NuGet 套件的已知弱點，結果見第 5.2 節。 |

**測試結果與涵蓋率**

開發人員於 2026-12-23 以合成測試資料執行自動化測試，後端 5,834 個案例與前端 1,328 個案例全數通過，且未略過任何案例。

金額與查核結果由後端計算，主要查核邏輯集中在 AuditCore 與 Domain。Host 與 Bridge 負責視窗操作及訊息傳遞，不含查核邏輯。

| 範圍 | 行涵蓋率 | 測試內容與限制 |
|---|---|---|
| 後端 C# | 93.9% | 後端程式碼共 48,671 行，自動化測試執行到其中 45,704 行。 |
| AuditCore | 96.5% | 以單元測試及查核案例核對資料驗證與篩選結果。 |
| Domain | 96.9% | 核對來源值的整理方式、欄位與篩選規則。 |
| Host | 70.7% | 單元測試核對案件路徑與關閉主視窗的流程，並模擬使用者全名查詢。測試未啟動完整桌面流程，因此未涵蓋部分啟動程序、網頁畫面的載入及檔案選取對話框。 |
| Bridge | 80.4% | 單元測試核對請求分派、取消、錯誤碼與事件格式。透過 WebView2 傳送 JSON 訊息須開啟實際視窗，單元測試因此未涵蓋訊息傳送的程式。 |
| JavaScript | 未量測 | 前端負責操作與呈現，由前端測試核對畫面內容及送出的請求，並確認請求的欄位與後端定義一致。 |

**執行方式**

開發人員依 Code Review/Unit test rule.docx，在開發環境以 Debug 組態執行測試。驗收時，前後端測試須全數通過，且不得略過測試案例。下列命令排除標示為 Scale 的效能測試，該測試另行執行。

```
dotnet build JET.slnx -c Debug
tests/JET.Tests/bin/Debug/net10.0-windows/JET.Tests.exe --filter-not-trait "TestProfile=Scale"
node --test --test-concurrency=4 tests/frontend/
```

各模組的測試結果與涵蓋範圍詳閱 Code Review/Unit test Report.xlsx。

量測行涵蓋率時，在後端測試命令中加上下列參數。統計 Microsoft.Testing.Extensions.CodeCoverage 的結果時，排除建置過程自動產生的檔案，且同一檔案的同一行只計一次。

```
--coverage --coverage-output-format cobertura --coverage-output <輸出檔>
```

## 13. Build, CI/CD & Deployment

建置、CI/CD 與部署文件：請參閱下列檔案（路徑相對於上層文件資料夾）：.\Workflow.xlsx

| 項目 | 內容 |
|---|---|
| 建置環境 | Windows 11 x64、Visual Studio 2026 與 .NET 10 SDK。 |
| 發布前檢查 | 開發人員確認自動化測試全數通過，並核對第 5.2 節的套件弱點查詢結果。 |
| 發布檔案 | 開發人員以發布設定檔 FolderProfile 發布 Release 組態的 JET.exe，並核對 wwwroot 的網頁檔案與 Templates 的 8 個檔案。 |
| 版本核對 | 首次發布時，JET.exe 的檔案版本與產品版本均須為 1.0.0.0。 |
| 程式簽章 | 簽章憑證與簽章檢查結果==待填寫==。 |
| 安裝 | 安裝時，由資訊部門將其核准並發布的 win-x64 資料夾完整複製至指定位置。 |
| 更版與移除 | 更版或移除前，須先關閉 JET 並確認案件資料夾的位置。更版時擬由資訊部門以核准的整套發布檔取代原程式，移除時僅刪除程式檔案，案件及工作底稿均會保留。 |

開發人員可在 Visual Studio 2026 開啟 JET.slnx 建置與發布，或執行下列命令。

```
dotnet publish JET/JET.csproj -p:PublishProfile=FolderProfile
```

## 14. Operations, Monitoring & Troubleshooting

維運、監控與故障排除文件：請參閱下列檔案（路徑相對於上層文件資料夾）：.\Workflow.xlsx

| 紀錄 | 用途與位置 |
|---|---|
| 「訊息」區 | 顯示最近 30 則作業結果與耗時。JET 為每個案件保留最近 500 則，使用者可複製最近 100 則。 |
| 案件記錄 | JET 於每個案件的「案件記錄.txt」分段記錄 GL 與 TB 的匯入來源、欄位轉換、納入條件及筆數。使用者可依底稿檔名查得匯出日期、匯出人員及當時使用的 JET 版本。 |
| 支援日誌 | JET 於案件資料夾的 support-log/events.ndjson 記錄程式版本、請求結果、錯誤碼、耗時較長的作業及 SQL 執行情形，使用者可從「訊息」區匯出該日誌。 |
| 例外紀錄 | 未處理的例外會寫入 `%LOCALAPPDATA%\JET\logs`，供開發人員查閱。 |

| 常見情況 | 處理方式 |
|---|---|
| 報告無法寫入 | 關閉正在使用報告的程式，確認檔案可寫入後再匯出。 |
| 案件已開啟 | 先在原視窗離開案件，再重新開啟。 |
| 作業中斷或結果過期 | 重新執行受影響的作業，若需復原整個案件，依第 9 節將備份放回案件根資料夾。 |
| WebView2 中止 | 重新開啟 JET，確認最後一項作業的結果。 |
| 回報問題 | 附上操作步驟、錯誤訊息、「訊息」區紀錄與支援日誌，供開發人員以合成測試資料重現問題。 |

## 15. Source Code Change Log

原始碼修訂紀錄：請參閱下列資料夾（路徑相對於上層文件資料夾）：.\程式修訂紀錄

| 項目 | 內容 |
|---|---|
| 日期 | ==待填寫== |
| Commit | 首次 commit 為 JET 1.0.0.0，涵蓋全部原始碼。 |
| 變更內容 | 首次發布的功能見第 2 節，第三方元件見第 5.1 節，修訂紀錄詳閱 git_code_changes_log.txt。 |
| 測試佐證 | Code Review/Unit test Report.xlsx |

## 16. Release Notes

版本發行說明：請參閱下列檔案（路徑相對於上層文件資料夾）：.\版本更新紀錄.xlsx

| 項目 | 內容 |
|---|---|
| 版本 | 1.0.0.0，首次發布。 |
| 新功能 | 六個操作步驟的功能見第 2 節。 |
| 已知問題 | 見第 17 節。 |

## 17. Known Issues, Technical Debt & References

**限制**

| 事項 | 現況 |
|---|---|
| 案件資料夾名稱 | 案件資料夾與案件的名稱不符時，JET 無法開啟該案件，錯誤訊息也未指出原因。 |
| 報告清單上限 | 每個案件的報告清單最多 4,096 筆，清單檔上限為 4 MiB。匯出時若超過上限，JET 會先從清單移除已不在案件資料夾內的底稿，仍超過上限時保留原清單並取消本次匯出。 |

**替代處理方式**

報告清單超過上限時，使用者可將用不到的舊工作底稿移出案件資料夾，再重新匯出。JET 會將移出的底稿從報告清單移除，其匯出紀錄仍保留於「案件記錄.txt」。

JET 從報告清單移除底稿前，會先於「案件記錄.txt」補上缺少的底稿匯出紀錄，無法補上時保留原清單並取消本次匯出。若該檔案正由其他程式開啟，使用者須關閉檔案後重新匯出。若畫面顯示無法讀取該檔案的內容，使用者須將其移出案件資料夾再重新匯出，由 JET 建立新的「案件記錄.txt」。

**未解決風險**

| 事項 | 現況 |
|---|---|
| 使用者全名的查詢 | 自動化測試未涵蓋向 Windows 查詢使用者全名的步驟。 |
| JSON 訊息的來源 | WebView2 僅允許開啟本機頁面，後端未另行檢查 JSON 訊息的來源網址。 |
| 不分大小寫的比對 | 程式與 SQL 採用不同的比對方式，但英文字母的比對結果相同。 |

**詞彙表**

| 用語 | 說明 |
|---|---|
| GL | 總帳。欄位配對確認後，指納入測試的標準化分錄。 |
| TB | 試算表。欄位配對確認後，指標準化的試算表。 |
| 欄位配對 | 使用者確認的 GL、TB 來源欄位對應。 |
| 資料驗證 | 「資料驗證與測試」步驟的完整性測試、借貸不平測試、資料缺漏輔助檢視與資料可靠性測試。 |
| 預篩選 | 「資料驗證與測試」步驟的標準化初步篩選程序。 |
| 資料可靠性測試 | 抽樣核對攸關資料元素是否可靠的測試。 |
| 篩選情境 | 使用者儲存的一組篩選條件，附名稱與動機。 |
| 工作底稿 | 「匯出底稿」步驟匯出的正式底稿。 |
| 建案者 | 建立案件的使用者，JET 於建立案件時記錄其姓名或帳號短名。 |
| 帳號短名 | Windows 登入帳號中，網域或電腦名稱之後的帳號名稱。 |

**相關規格與佐證參考資料**

相關規格詳閱 Design Principle.docx、Code Review/Code review rule.docx 與 Code Review/Unit test rule.docx。

- [ADSI WinNT 提供者](https://learn.microsoft.com/en-us/windows/win32/adsi/adsi-winnt-provider)
- [Apache ECharts 弱點公告](https://security.apache.org/projects/echarts/)
- [Microsoft 程式碼涵蓋率](https://learn.microsoft.com/dotnet/core/testing/microsoft-testing-platform-code-coverage)
- [NuGet 套件弱點查詢](https://learn.microsoft.com/dotnet/core/tools/dotnet-package-list)
- [CVE Program 弱點記錄](https://www.cve.org/CVERecord?id=CVE-2026-154740)
- [SQLite 原廠對弱點通報的說明與修正清單](https://www.sqlite.org/cves.html)
- [SQLite 發布紀錄](https://www.sqlite.org/chronology.html)
- [SQLite 套件弱點公告](https://github.com/advisories/GHSA-2m69-gcr7-jv3q)
- [SQLite 授權](https://www.sqlite.org/copyright.html)
- [WebView2 SDK 授權](https://www.nuget.org/packages/Microsoft.Web.WebView2/1.0.4402.50/License)
- [WebView2 Runtime 的發布方式](https://learn.microsoft.com/en-us/microsoft-edge/webview2/concepts/distribution)
- [WebView2 安全建議](https://learn.microsoft.com/en-us/microsoft-edge/webview2/concepts/security)
