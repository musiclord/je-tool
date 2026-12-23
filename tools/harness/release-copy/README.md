# 發布副本的同步工具

這個資料夾的工具把這個儲存庫的產品程式、送審文件與範例工作簿整理成「發布副本」，寫進和這個儲存庫並排的
`je-tool-clean` 資料夾。發布副本是交給 GD 測試環境與公司私有 GitHub repo 的程式庫。它不帶 AI 工具的設定、
驗證框架與開發紀錄，也不帶這台電腦的使用者名稱、帳號與信箱。

首次發布只用 `1.0.0.0`（裁定 2026-12-16-02）。私人提交識別碼只在 `je-tool` 用來指定來源，發布副本與 SAT 文件都不列出或解釋。
工具從送審專案的 `JET/JET/Directory.Build.props` 讀取版號，依 `manifest.json` 的 `productCommit` 取出指定提交的程式、前端、範本與合成測試。
現行工具仍要求產品版本附上來源提交的縮寫，單改版號會讓同步失敗。調整步驟見[首次發布只用版本號 1.0.0.0](../../../docs/specs/2026-11-30-next-release-feedback-plan.md#2026-12-16-首次發布只用版本號-1000)。

SAT 文件另依 `manifest.json` 的 `satFormatCommit` 取自 2026-11-25 的定稿，再帶入首次送審的版本說明與測試紀錄。
開發版繼續迭代。需要補充給審查人員的資料時，在這個儲存庫修改送審文件或交付設定，再用工具產生發布副本。
SAT 流程中要改用開發版較新的提交當首次送審版本時，照下面「改指定首次送審的版本」做。

2026-12-21 起，SAT 改以開發版為基礎，發布副本暫時停在原本送審的 `1.0.0+d05ab`，當作原本固定版本的參考。
使用者確認開發版符合 SAT 標準並指示同步之前，提交推送開發版時不執行這個工具（裁定 2026-12-21-06）。
使用者指示同步時，先照「改指定首次送審的版本」把來源改成當時的開發版提交，再照「提交推送時」同步。

## 檔案

| 檔案 | 用途 |
|:---|:---|
| `JetReleaseCopy.ps1` | 主程式。依序組成發布副本、掃描、建置與測試、鏡像到發布副本的資料夾，再依參數提交、加標籤與推送。 |
| `manifest.json` | 發布副本由哪些檔案組成、送審文件的記錄人員設定在哪裡、哪些舊版範本照舊，以及發布副本本機要忽略哪些檔。 |
| `submission-comments.json` | 依送審程式的檔名與行號列出註解原文和修改後的文字。 |
| `root-files/` | 只放在發布副本的檔案：根目錄的說明檔、`.gitignore`、`.gitattributes`、VS Code 設定、打包腳本 `JET/Package.ps1`，以及 `docs/` 底下的說明與安全檢查資料。說明檔的相對連結以發布副本的資料夾結構為準。 |
| `hooks/` | 裝進發布副本 `.git/hooks` 的提交與推送前檢查。`release-copy-patterns.ps1` 是主程式和檢查共用的樣式。 |
| `local-guide/` | 發布副本本機指引檔的範本（裁定 2026-12-08-47）。鏡像時 `AGENTS.template.md` 寫成發布副本根目錄的 `AGENTS.md`，`CLAUDE.template.md` 寫成 `CLAUDE.md`，`GEMINI.template.md` 寫成 `GEMINI.md`（裁定 2026-12-08-68）。範本不取這三個檔名，AI 工具在這個儲存庫工作時才不會把它們當成這個資料夾的規則。範本不在 `manifest.json` 的組成裡，不會進發布副本的追蹤檔案。 |
| `commits.md` | 兩個儲存庫提交的對應表，受這個儲存庫的 Git 追蹤，換機或重新 clone 之後也查得到（裁定 2026-12-08-48）。主程式提交發布副本後在這裡加一列。這個檔不在 `manifest.json` 的組成裡，不會帶進發布副本。 |

## 怎麼執行

命令都在這個儲存庫的根目錄執行，需要 PowerShell 7.4 以上。建置與測試用的 .NET SDK 與 Node.js 和平常開發相同。
沒有加 `-SkipTests` 的命令都會建置並執行 C# 與前端測試，占滿 CPU 幾分鐘，執行前先問使用者方不方便（裁定 2026-12-08-06）。

### 先看會帶哪些檔案

```powershell
pwsh -NoProfile -File tools/harness/release-copy/JetReleaseCopy.ps1 -Source WorkingTree -SkipTests
```

這個命令用工作樹組成發布副本並掃描，不建置、不測試，也不動發布副本的資料夾，大約半分鐘。
改了送審文件或交付設定時，可以用這個命令核對範圍。結果放在 `artifacts/release-copy/copy`。

發布副本在 GD 可能已有新的提交。工具依 `commits.md` 最後一筆發布副本提交，找出之後變動的 SAT 檔案，也檢查本機尚未提交的修改。
找不到對應提交時，改查所有既有 SAT 檔案。試跑和寫入前都會比對，遇到未核對的差異或已暫存的 SAT 修改就停止。

先把確認要保留的手改內容帶回首次送審定稿和來源。若發布副本與組出的檔案仍需不同，逐一核對後才在
`manifest.json` 的 `reviewedSatChanges` 記下兩份檔案的 SHA-256。兩邊都吻合才適用該筆決定。
例如技術文件可換成核准的修訂稿，複核活頁簿則設 `keepDestination`，保留 GD 原檔，略過寫入和暫存。

### 提交推送時

這一節只在使用者指示同步發布副本時照做。平常提交推送只推這個儲存庫（裁定 2026-12-21-06）。

1. 照 `AGENTS.md` 的 Git 規則提交並推送這個儲存庫。工具從已提交的檔案取送審補充，產品則固定取首次送審的提交。
2. 把發布副本的提交訊息寫進 `local/` 底下的 UTF-8 文字檔，檔名自訂，例如 `local/release-message.txt`。
   訊息只寫產品的變更，不寫開發過程、AI 工具與驗證的事。
3. 執行下面的命令。要加版本標籤時，另加 `-Tag` 與版本號，例如 `-Tag v1.0.0.0`。

```powershell
pwsh -NoProfile -File tools/harness/release-copy/JetReleaseCopy.ps1 -Mirror -CommitMessageFile local/release-message.txt -Push
```

這個命令會在發布副本提交並推送，和這個儲存庫的提交推送一樣，要等使用者明確指示才執行。
各 AI 工具在執行前怎麼先問使用者，見 `.agents/harness/agent-compatibility.md` 的「命令攔截」。
整個流程大約 4 分鐘。建置或測試沒通過時，工具停在那一步，發布副本的資料夾不會被改動。
推送前，發布副本本機的檢查會再看一次要推送的每個提交。
同步提交後，這個儲存庫會多一處 `commits.md` 的修改。這處修改不另外提交，原因與做法見「每一步做什麼」的第 6 步。

### 只想先看鏡像結果

```powershell
pwsh -NoProfile -File tools/harness/release-copy/JetReleaseCopy.ps1 -Source WorkingTree -Mirror
```

這個命令在建置與測試通過後，把首次送審版和工作樹上的送審補充寫進發布副本。可以在發布副本用 `git status` 核對變動，
正式提交時，照上一節從已提交的版本再做一次。

### 執行檔的封裝

平常同步只帶原始碼與文件，不另外封裝執行檔再同步（裁定 2026-12-08-21）。原因是公司環境取得發布副本後，
可以用 Visual Studio 或 VS Code 自行建置，而且封裝後的檔案容易超過 GitHub 的同步限制。

只有使用者當次要執行檔時，才在發布副本根目錄執行 `pwsh -NoProfile -File JET/Package.ps1` 封裝。
這個腳本把程式發布到空目錄，核對執行檔的產品版本後，寫入 `artifacts/packages/JET-win-x64.zip`。
發布副本的 `.gitignore` 排除 `artifacts/`，所以封裝檔只留在本機，不會進 Git。

## 改指定首次送審的版本

SAT 流程進行中，如果需要把開發版之後的修改或新功能帶進首次送審，就改指定送審版本（裁定 2026-12-08-20）。開發版照常開發與驗證，
確認沒有問題後，由使用者指定新的首次送審提交。Agent 不自行更換。改指定後仍是首次發布，版號維持 `1.0.0.0`。

這個流程會在這個儲存庫留下兩次提交，使用者 2026-12-08 已經接受（裁定 2026-12-08-49）。`manifest.json` 的 `productCommit` 要填一個已經存在的提交的完整雜湊，
所以第 2 步先提交開發版的程式與送審文件，第 6 步再提交第 3 到第 5 步的修改，也就是指向它的發布副本設定、首次送審文件與新的裁定。
第 6 步同步發布副本後，工具在 `commits.md` 加的那一列不另外提交，跟著下一次開發版的提交一起進 Git。
兩次提交推送都照 `AGENTS.md` 的 Git 規則，等使用者明確指示才做。
第 2 步的完整驗證與第 4 步的涵蓋率量測會占滿 CPU，執行前先問使用者方不方便（裁定 2026-12-08-06）。

發布副本現在還留著 2026-11-26 決定改名或刪除的測試，例如 `CompatibilityPathOwnershipTests`，因為首次送審版固定在較早的提交。
使用者 2026-12-08 決定接受，改指定送審版本之後，發布副本的測試換成新提交的版本，這些測試自然消失（裁定 2026-12-08-17）。

使用者說出要改用的提交後，Agent 照下面的順序做。任何一步沒有通過時，就停在那一步回報使用者，問題處理好再從那一步接著做。

1. **先在開發版收尾。** 列出上一個送審版本到新提交之間改過的 `src/JET` 註解，照 `AGENTS.md` 對 `src/JET` 註解的規定逐段檢查，
   不只靠自動檢查。要改的註解改在開發版，不放進 `submission-comments.json`。接著用 `tools/harness/sat-documents/` 的腳本，
   依目前的程式重新產生 `docs/SAT/`。新增的功能要寫進 Technical Document。寫法照 `.agents/harness/sat-documents.md`，
   首次送審和通則不同的規定見 `.agents/harness/sat-first-submission.md`。
2. **在開發版跑完整驗證。** 依序跑 `Contract`、`Public`、`Package`、`Gui`、`Excel`，全部通過後提交推送。第 1 步有修改時，這個新提交才是實際的送審版本，
   產品程式和 `docs/SAT/` 都取自它。這個新提交不是使用者原本說的那一個，所以先告訴使用者，由使用者決定是否用它送審。
   送審版的程式和這個提交完全相同，所以這裡的桌面與 Excel 檢查也代表送審版。
3. **改發布副本的設定。** 這一步的修改在第 6 步一起提交。
   - `manifest.json` 的 `productCommit` 和 `satFormatCommit` 都改成第 2 步提交的完整 40 碼。
   - 依上方計畫調整同步工具後，核對 `root-files/JET/JET/Directory.Build.props` 的 `InformationalVersion` 和 `root-files/README.md` 都只寫 `1.0.0.0`。
   - `submission-comments.json` 是對舊送審版程式的註解修正，行號換了提交就對不上。改成不帶任何檔案的清單：
     `files` 留空，`sourceSha256` 與 `resultSha256` 都填空內容的 SHA-256 值
     `e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855`。
4. **重新產生首次送審文件。** 把第 2 步提交裡的 `docs/SAT/` 依[首次送審的 SAT 文件](../../../.agents/harness/sat-first-submission.md)的寫法改好，
   放進 `tools/harness/sat-documents/first-submission/`，取代舊檔。
   改寫用的來源 `tools/harness/sat-documents/first-submission-source/` 也換成新版本的來源（裁定 2026-12-08-57）。
   - 測試結果與涵蓋率在新提交上照 Technical Document 第 12 節的三行命令重新量測。
   - `git_code_changes_log.txt` 的第一行寫「首次提交：JET 1.0.0.0」（裁定 2026-12-16-02）。
   - Office 檔的敏感度標籤照目前首次送審文件的做法，從 2026-11-25 提交 `a941d9c` 的原檔搬回（裁定 2026-12-08-02）。
   - 改完用 `tools/harness/sat-documents/Update-WordFields.ps1` 更新 Word 的目錄與頁碼，再開啟每份文件核對。
5. **更新寫著舊送審版本的地方，並新增裁定。** 新增一則裁定，引用使用者指定新提交的原話，取代 2026-12-03-02 指定的 `d05abf29`。
   搜尋 `d05ab`，找出 `AGENTS.md`、這份說明、`tools/README.md`、`.agents/harness/sat-first-submission.md`、`docs/glossary.md`、
   `docs/standards.md`、`docs/project-context.md` 與 `docs/development-status.md` 裡的舊版本，改成新的版本。發布副本設定與首次送審文件裡的舊版本，第 3 步與第 4 步已經改過。
   裁定、計畫與歷史紀錄裡的舊版本照原樣保留，引用的使用者原話也照原樣保留。
   `docs/jet-guide.md` 第 8 節與 `docs/project-context.md` 也寫了送審版 `d05abf29` 建立的案件怎麼開啟。
   目前的案件都以這個版本建立與管理（裁定 2026-12-03-04），所以這類句子要先確認講的是哪個版本建立的案件，再決定要不要改。
   改到的段落也要重讀，例如「開發版的來源已經和送審版不同」這類句子，改指定之後就不成立。
   `tools/harness/sat-documents/README.md` 沒有寫 `d05ab`，但也有這句，要一起重讀。
6. **檢查、提交、同步。**
   1. 先用 `-Source WorkingTree -SkipTests` 確認發布副本的組成與掃描都通過，再跑 `tools/verify.ps1 -Command Documentation`。
   2. 照「提交推送時」提交推送這個儲存庫，再用 `-Mirror -CommitMessageFile -Push` 同步、提交並推送發布副本。
      同步時工具會建置送審版，核對 `JET.exe` 的產品版本與檔案版本，不符就停下。

## 參數

| 參數 | 說明 |
|:---|:---|
| `-Source` | 選擇送審文件、註解清單與交付設定的來源。預設的 `Head` 從同一個提交讀取這些檔案與 `manifest.json`。`WorkingTree` 從工作樹讀取。兩種做法都依 `productCommit` 指定的完整提交取出產品程式。 |
| `-Destination` | 發布副本的資料夾，預設是和這個儲存庫並排的 `je-tool-clean`。 |
| `-Mirror` | 建置與測試通過後，鏡像到發布副本的資料夾。 |
| `-SkipTests` | 只組成與掃描，不建置也不測試。不能和 `-Mirror` 一起用。 |
| `-CommitMessageFile` | 鏡像後在發布副本提交，提交訊息讀這個 UTF-8 檔。要搭配 `-Mirror`，而且 `-Source` 要是 `Head`。 |
| `-Tag` | 提交後加上附註標籤。要搭配 `-CommitMessageFile`。 |
| `-Push` | 把發布副本的 `main` 推送到它的 `origin`，有 `-Tag` 時一起推送標籤。要搭配 `-CommitMessageFile`。 |
| `-WaitSeconds` | 共享鎖正被別的驗證使用時，最多等幾秒。預設 0 是不等；上限和 `tools/verify.ps1` 相同，目前是 3600 秒。 |

## 每一步做什麼

工具開頭先檢查發布副本的資料夾、提交訊息與 `origin`。加 `-Mirror` 時，發布副本要是 Git 儲存庫的根目錄、
在 `main` 分支，而且和這個儲存庫不重疊。這些有問題時馬上停下，不必等建置與測試。

檢查通過後，工具拿 `tools/verify.ps1` 的共享鎖，到結束才放開。同步的建置與測試因此不會和別的驗證同時執行而互搶 CPU 與記憶體，
兩次同步也不會同時改寫工作資料夾。同步期間，別的需要共享鎖的驗證會被擋下，結束碼是 2，等同步結束再重跑。
鎖正被別的驗證使用時，工具立刻停下並寫出是哪個命令拿著鎖；加 `-WaitSeconds` 可以等它結束。

之後工具在 `artifacts/release-copy/` 底下工作，每次執行前清空，任何一步沒通過就停下並列出原因。

1. 依 `manifest.json` 在 `artifacts/release-copy/copy` 組成副本。`src/JET` 放到 `JET/`，`docs/SAT` 沿用原路徑。
   `data/` 只帶十份範例工作簿，`root-files/` 的內容放到根目錄。
   `manifest.json` 的 `firstSubmissionDocuments` 列出要從 `tools/harness/sat-documents/first-submission/` 帶入的文件。
   這些文件取代 11 月 25 日定稿裡的同名檔案。系統架構圖取自指定送審版本，同時放在
   `docs/architecture/system-architecture.png` 和 `docs/SAT/Diagrams/System Architecture.png`。
   SAT 附件中的架構圖須與技術文件第 6 節的圖相同。其他附件沿用 11 月 25 日定稿。
   `Format-SubmissionComments.ps1` 依清單逐段核對並替換註解。整批檔案的原文和修改結果都符合記錄的 SHA-256 雜湊值，工具才寫入副本。
   `Format-SubmissionTests.ps1` 隨後整理合成測試的命名空間與特殊空白的寫法，並修正型別標註與 xUnit 寫法造成的建置警告。
   測試資料、案例數、預期值與斷言條件保持不變。
2. 拿掉送審活頁簿記下的存檔資料夾。Excel 每次存檔都會在活頁簿裡記下存檔時所在的資料夾，這段文字會帶出這台電腦的使用者名稱。
   工具拿掉 `docs/SAT/` 底下活頁簿的這一段。
3. 掃描。逐檔檢查下列項目，結果只寫類別與位置，不寫出找到的名稱。
   - 發布副本不帶的路徑：AI 工具的設定與指引檔，例如 `AGENTS.md`、`.claude/` 與 `.github/copilot-instructions.md`；
     這個儲存庫才有的資料夾，例如 `tools/`、`local/`、`docs/specs/` 與 `docs/history/`；建置與測試的輸出；資料庫與記錄檔。
     `.github` 底下只擋 AI 工具的指引檔，Dependabot 設定與 workflow 可以放。
   - 文字裡的 AI 工具名稱、驗證框架的名稱、開發紀錄的寫法，以及看不見的字元。開發紀錄的寫法指裁定編號、測試執行的編號與開發文件的檔名；
     看不見的字元指不換行空白、零寬字元與改變文字方向的控制字元等。
   - 這台電腦的識別資訊：Windows 使用者名稱、電腦名稱、使用者資料夾、Git 的姓名與信箱、GitHub 帳號與 Office 的使用者名稱。
     送審文件的記錄人員是使用者指定的值（裁定 2026-11-25-05），不算在內。
   - Office 檔的文件屬性。作者與上次儲存者要是空的；送審文件可以是 `tools/harness/sat-documents/source/document-properties.json`
     指定的值。公司、主管、超連結基底、自訂屬性、存檔資料夾、指向本機或網路磁碟的連結、印表機設定、外部活頁簿連結與註解都不能有。
     送審 Office 檔裡由公司 Office 加上的敏感度標籤存在 `docMetadata/LabelInfo.xml`，照裁定 2026-12-08-02 保留。
     掃描沒有針對這個標籤的檢查項目，它和其他 XML 部件一樣，只檢查文字與這台電腦的識別資訊。
   - PNG 圖檔裡的文字與拍攝資訊，以及 PDF 的作者屬性。
   - 說明檔的相對連結要指到發布副本裡的檔案。

   程式隨附的 Excel 範本與 `data/` 的範例工作簿來自舊版範本，舊版留下的作者、上次儲存者、公司欄位、印表機設定、
   外部連結與超連結都照舊（裁定 2026-11-26-05）。掃描用 `manifest.json` 記的檔案雜湊認出這些檔，只檢查文字與識別資訊。
   檔案改過之後雜湊對不上，掃描會要求重新確認；確認沒有問題後，更新 `manifest.json` 裡那個檔的雜湊。
4. 建置與測試。在組成的資料夾建置 `JET/JET.slnx`，再執行 C# 測試與前端測試。C# 測試的排除條件、順序種子與要移除的環境變數，
   和 `tools/verify.ps1 -Command Public` 讀同一份 `tools/harness/lanes.json`。移除環境變數是為了不讓測試讀到這台電腦實際的案件資料夾。
   完整輸出寫在 `artifacts/release-copy/logs/`。
5. 鏡像，加 `-Mirror` 時才做。Git 看得到、但這次發布副本沒有的檔會刪掉，新增與改過的檔會寫入；
   Git 忽略的檔與 `.git` 的內容不動。同時做四件事：
   - 把發布副本本機的提交身分，設成和這個儲存庫提交時用的姓名與信箱相同（裁定 2026-11-26-06）。
   - 在發布副本的 `.git/info/exclude` 補上 AI 工具的設定檔與 `/local/`，在發布副本用 AI 工具時產生的檔才不會被加入 Git。
   - 把 `local-guide/` 的範本寫到發布副本的根目錄，成為本機的指引檔 `AGENTS.md`、`CLAUDE.md` 與 `GEMINI.md`（裁定 2026-12-08-47、2026-12-08-68）。
     `AGENTS.md` 說明這個資料夾是發布副本，規則寫在開發版 je-tool 的 `AGENTS.md`。`CLAUDE.md` 只有一行 `@AGENTS.md`，`GEMINI.md` 只有一行 `@./AGENTS.md`，
     讓 Claude Code 與 Gemini CLI 讀同一份指引。寫入前，工具確認 `.git/info/exclude` 列了這三個檔名，而且 Git 確實忽略它們，
     否則停下並報錯，這三個檔才不會進發布副本的提交。同名檔已存在而且內容和範本不同時，工具停下，不蓋掉使用者自己寫的檔。
   - 把 `hooks/` 的檢查裝進發布副本的 `.git/hooks`。
6. 提交、標籤與推送，加 `-CommitMessageFile` 時才做。工具只暫存這次發布副本的檔案，確認暫存的內容和發布副本完全相同才提交，
   並在這個資料夾的 `commits.md` 加一列，記下時間、兩邊的提交與標籤（裁定 2026-12-08-48）。
   內容和上次提交相同時不提交，也不加這一列，照樣加標籤與推送，所以推送失敗後可以直接重跑。標籤名稱已經用在別的提交上時停下。

   `commits.md` 受這個儲存庫的 Git 追蹤。這個儲存庫要先提交，發布副本的提交才會產生，所以每次同步提交後，
   這一列會在這個儲存庫留下一處未提交的修改。這處修改不另外提交，下一次這個儲存庫提交時，
   把 `tools/harness/release-copy/commits.md` 列進要暫存的路徑，和其他修改一起進 Git。

## 發布副本本機的檢查

同步工具裝在發布副本 `.git/hooks` 的三個檢查，只在這台電腦的發布副本有效。clone 不會帶走 hook，GD 測試環境不需要它們。

| 檢查 | 什麼時候執行 | 檢查什麼 |
|:---|:---|:---|
| `commit-msg` | 寫好提交訊息後 | 不能有 AI 工具的署名，例如 `Co-Authored-By` 行、`Agent-Logs-Url` 行、`Generated with` 字樣與機器人表情符號；也不能有 AI 工具與驗證框架的名稱、開發紀錄的寫法與看不見的字元。 |
| `pre-commit` | 提交前 | 作者與提交者要是發布副本本機設定的姓名與信箱，暫存的檔案不能有發布副本不帶的路徑。 |
| `pre-push` | 推送前 | 要推送的每個提交照前兩項再檢查一次，附註標籤的標記者也要是本機設定的身分。 |

沒通過時，檢查列出原因並停止提交或推送，訊息不寫出姓名與信箱。改了 `hooks/` 之後要再鏡像一次，發布副本本機的檢查才會換成新版。

`release-copy-patterns.ps1` 裡 AI 工具名稱、驗證框架名稱與看不見字元的樣式，和開發專用測試
`tools/harness/development-repository-tests/Architecture/SourceCommentPolicyTests.cs` 的同類樣式相同，改一邊時另一邊一起改。
出現新的 AI 工具時，也要把它的設定檔加進樣式的「發布副本不帶的路徑」與 `manifest.json` 的 `localExclude`。

## GD 測試環境與公司 GitHub

GD 測試環境從個人 GitHub 上的發布副本取得程式，再推到公司的私有 GitHub repo（裁定 2026-11-26-02）。
一般由 GD 轉送。若使用者另在 GD 提交 SAT 文件，先核對手改內容再同步。下面的 `<個人帳號>`、`<發布副本的 repo>` 與 `<公司 repo 的網址>` 要換成實際的值。

第一次在 GD 取得程式並推到公司 repo：

```powershell
git clone https://github.com/<個人帳號>/<發布副本的 repo>.git je-tool-clean
cd je-tool-clean
git remote add company <公司 repo 的網址>
git push company main
git push company --tags
```

之後每次更新：

```powershell
git pull --ff-only origin main
git fetch --tags origin
git push company main
git push company --tags
```

`--ff-only` 只接受快轉。GD 上不小心多了自己的提交時，`git pull` 會停下，不會自動合併出新的提交。

### GD 連不上 GitHub 時

可以改用 Git 的 bundle 檔轉送。bundle 把提交與標籤打包成一個檔案，送進 GD 的方式照公司的規定。

1. 在這台電腦的發布副本資料夾建立 bundle：`git bundle create <bundle 檔的路徑> main --tags`。
2. 第一次在 GD 用 bundle 檔 clone：`git clone -b main <bundle 檔的路徑> je-tool-clean`。clone 時 Git 會檢查 bundle 是否完整。
   之後照上一節加上 `company` 並推送。
3. 之後每次更新，把新的 bundle 檔放到同一個路徑。先在 GD 的發布副本執行 `git bundle verify <bundle 檔的路徑>` 確認完整，
   再執行 `git pull --ff-only` 與 `git fetch --tags`，最後推到公司 repo。`git bundle verify` 要在 Git 儲存庫裡執行。

## 公司 repo 的 GitHub 安全功能

下面是 2026-11-26 讀到的 GitHub 官方說明。方案與功能常調整，開啟前以官方頁面為準。

- 私有 repo 的程式碼掃描要有 GitHub Code Security，秘密掃描要有 GitHub Secret Protection。這兩個產品要在 GitHub Team
  或 GitHub Enterprise 方案下購買。Dependabot alerts 與相依套件圖，所有方案都有。
- CodeQL 的預設設定（default setup）對 C# 用不需要建置的 `none` 模式。開啟的位置是 repo 的 Settings，
  側欄「Security and quality」底下的 Advanced Security。在「Code Security」區段「CodeQL analysis」那一列的 Set up 選 Default，
  再按 Enable CodeQL。前提是已經啟用 GitHub Code Security 與 GitHub Actions，開啟的步驟不需要在 repo 加檔案。
- `none` 模式不分析建置時才產生的程式碼。官方把它的準確度評為 Good，自己寫建置步驟的 `manual` 模式評為 Best。
- CodeQL CLI 2.24.0 起對 .NET 10 有基本支援，也支援 `.slnx` 方案檔，但 C# 14 新增的語法還沒有完整支援。
- 相依套件圖讀 NuGet 的 `.csproj` 時，列不出間接的相依套件。要列出時，可以在 repo 開啟自動相依提交（automatic dependency submission）；
  它用 GitHub Actions 執行，會用到 Actions 的使用分鐘數。支援表在 NuGet 列的檔案是 `.csproj`、`.vbproj`、`.nuspec`、
  `.vcxproj`、`.fsproj` 與 `packages.config`，沒有列出 `packages.lock.json`。

發布副本目前沒有放 GitHub 的設定檔。以後要放 `.github/dependabot.yml` 或 workflow 時，放進 `root-files/.github/`，掃描允許這些檔。

出處：

- [About GitHub Advanced Security](https://docs.github.com/en/get-started/learning-about-github/about-github-advanced-security)
- [GitHub Advanced Security 的計費](https://docs.github.com/en/billing/concepts/product-billing/github-advanced-security)
- [Configuring default setup for code scanning](https://docs.github.com/en/code-security/how-tos/find-and-fix-code-vulnerabilities/configure-code-scanning/configuring-default-setup-for-code-scanning)
- [CodeQL code scanning for compiled languages](https://docs.github.com/en/code-security/code-scanning/creating-an-advanced-setup-for-code-scanning/codeql-code-scanning-for-compiled-languages)
- [CodeQL CLI 2.24.0 的變更紀錄](https://codeql.github.com/docs/codeql-overview/codeql-changelog/codeql-cli-2.24.0/)
- [Dependency graph data](https://docs.github.com/en/code-security/concepts/supply-chain-security/dependency-graph-data)
- [Dependency graph supported package ecosystems](https://docs.github.com/en/code-security/reference/supply-chain-security/dependency-graph-supported-package-ecosystems)
- [git-bundle](https://git-scm.com/docs/git-bundle)
