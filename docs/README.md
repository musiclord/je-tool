# JET 文件導覽

這裡放給人讀的現行文件：專案背景、規格、操作、開發與驗證入口。給 AI 編碼工具讀的流程文件在 `../.agents/`，
過去的設計書、證據與已結束的計畫在 [`history/`](history/README.md)，舊系統的對照來源在 [`../legacy/`](../legacy/README.md)。
一般閱讀先看現行文件；只有要追查設計來源時才進歷史。

## 從哪裡開始

| 想知道什麼 | 請看 |
|:---|:---|
| 首次 SAT 評估的文件怎麼產生與維護 | [`../tools/harness/sat-documents/README.md`](../tools/harness/sat-documents/README.md) |
| JET 為什麼存在、目前先服務什麼、正式環境有何限制 | [`project-context.md`](project-context.md) |
| KCT 小組怎麼整理總帳與試算表、用舊版 JE tool 設定哪些條件 | [`kct-gl-workflow.md`](kct-gl-workflow.md) |
| JET 是什麼、資料怎麼流動、各層怎麼分工 | [`jet-guide.md`](jet-guide.md) |
| 用圖表查看架構、資料流程、類別介面與部署 | [架構圖表](architecture/README.md) |
| 畫面結構、六個操作步驟與畫面用語 | [`jet-frontend-description.md`](jet-frontend-description.md) |
| 前端與 C# 之間的 action 通道 | [`action-contract-manifest.md`](action-contract-manifest.md) |
| 現在做到哪裡、哪些事已裁定不做、延後或決定擱置 | [`development-status.md`](development-status.md) |
| security-audit 的安全檢查紀錄放在哪裡、怎麼閱讀 | [`security/README.md`](security/README.md) |
| 在測試環境試用這一版前要知道的事 | [`test-environment-notes.md`](test-environment-notes.md) |
| 開發環境、建置、發佈與開發用的預覽工具 | [`development-guide.md`](development-guide.md) |
| 驗證命令、結束碼與各條驗證路線 | [`../tools/README.md`](../tools/README.md) |
| CaseWare IDEA 的替代範圍與完成條件 | [`idea-replacement-scope.md`](idea-replacement-scope.md) |
| `data/` 工作簿、程式隨附範本、`legacy/` 與來源專案 | [`data-and-legacy.md`](data-and-legacy.md) |
| 讀寫 Excel 檔的方法、上限與微軟官方依據 | [`excel-conventions.md`](excel-conventions.md)；逐項核對表在 [`excel-conventions-reference.md`](excel-conventions-reference.md) |
| 業務邏輯從哪裡來、衝突時如何裁決 | [`business-logic-provenance.md`](business-logic-provenance.md) |
| 依主題列出的現行標準，以及各自寫在哪裡 | [`standards.md`](standards.md) |
| 使用者裁定了什麼、原話在哪裡 | [`rulings.md`](rulings.md) |
| 每個業務概念在畫面、程式與資料庫各叫什麼 | [`glossary.md`](glossary.md) |
| 程式、資料夾、資料庫、action 與測試怎麼取名，程式結構怎麼對應審計流程 | [`naming-conventions.md`](naming-conventions.md) |
| SQL Server 封存的延後事項、已知安全缺口與暫緩期間的修改 | [`history/2026-10-20-sqlserver-archive.md`](history/2026-10-20-sqlserver-archive.md) |

## 計畫

`specs/` 放進行中的大型計畫，以及已經建檔、等現行計畫結案才開始的下一份計畫；
目前是哪一份，以 `development-status.md` 的「目前大型計畫」為準，接手先讀那一節。
已結束的計畫在 `history/specs/`，清單與歸屬見 [`history/README.md`](history/README.md)；
還在等使用者驗收的，列在 `development-status.md` 的「已結束、待使用者驗收的計畫」。

## 文件權威

- 精確程式行為以 `src/` 與仍有效的測試為準；現行文件只描述現在，不承接舊專案的驗證結論。
- 需要精確規則或遷移差異時，依 `business-logic-provenance.md` 的順序使用現行程式、測試、歷史副本與 legacy 證據。
- `history/` 與 `legacy/` 已按目前檔名正規化，能解釋來歷，但不是逐位原文；哪些地方改過寫在 `history/README.md`。
- `jet-template-v1.html` 與 `jet-template-v2.html` 是保留下來的早期前端原型，不參與一般文件重寫。
  當初保留它們的決定，裁定總表與歷史文件都查不到出處。
- 使用者裁定了什麼以 [`rulings.md`](rulings.md) 為準，每則附原話與出處；業務概念在各層叫什麼以
  [`glossary.md`](glossary.md) 為準，新的名稱先寫進名詞表；取名的方法以 [`naming-conventions.md`](naming-conventions.md) 為準。
  哪些名稱要等使用者確認，照 [`../AGENTS.md`](../AGENTS.md) 的「名稱」。

## 寫作規範

寫給人的文字有哪些規則，以 [`../AGENTS.md`](../AGENTS.md) 的「寫給人的文字」與「事實保真」為準，這裡不重抄。
整段改寫的步驟、檢查表與範例見 [`../.agents/skills/jet-readable-docs/SKILL.md`](../.agents/skills/jet-readable-docs/SKILL.md)。
下面只寫 `docs/` 文件自己的規定。

- 每份文件只處理一個主要用途。現況、操作方法、技術參考、歷史與執行紀錄分開，同一資訊只維護一處；
  不把舊專案的通過結果、逐次數字或對話紀錄當成現況。
- 驗證框架的工作用語可以留在 `../tools/README.md` 這類技術參考。其他文件、計畫與 commit 訊息照 `AGENTS.md`
  改說收據、檢查、路線、通過、失敗。
- 舊句子不自然時可以整段重寫；但現況必須有程式、測試、決策或本次執行紀錄支持。
- 新名詞的准入條件：程式、UI、資料結構或外部標準本來就存在的名稱，或確實會反覆使用且能用一句白話定義的概念。
  其他情況直接用普通中文說清楚它是什麼。要用在畫面、程式或資料庫的新名稱，照 `AGENTS.md` 的「名稱」先寫進名詞表。
- 每一份受文件檢查的檔案，長度上限都是 2,048 KiB，也就是 2 MB（裁定 2026-12-08-66）；歷史文件不設上限。
  超過上限時文件檢查失敗（裁定 2026-11-02-04），要先精簡或把已結束的內容移到歷史文件。

## 文件完成前

1. 執行 `pwsh -NoProfile -File tools/verify.ps1 -Command Documentation`。它會檢查缺檔、失效的相對連結與錨點、
   必要的指向、已確認過時的說法、超過長度上限的文件，以及裁定總表寫的落實位置是否存在，並對不自然的用語給提醒。
2. 把本次改動的段落完整讀一次。每一條提醒都要有結論：改掉，或說明為什麼保留。命令通過不代表文句自然，
   也不代表沒有形近錯字。
3. 確認現況與歷史沒有混寫；歷史副本要標示已正規化，不宣稱與來源逐位相同。
4. 確認範本與參考工作簿的名稱與 `data/`、程式隨附範本的實際名稱一致；JET 匯出的報告檔名另有規定，見 `jet-guide.md` 第 7 節。
5. 改寫前後要保留數字、條件、例外、不確定性、正式名稱、schema、UI 行為與使用者裁定；資料不足就標為待確認。
6. 不修改兩份已保留的 HTML 模板。
7. 大型文件改動要讓沒參與這輪的人能用自己的話說明目的、理由與下一步。
