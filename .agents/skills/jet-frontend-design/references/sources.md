# 來源、授權與查核日期

只有追查設計來由或維護本 skill 時才需要讀這份。各節保留原研究的查核日期，不代表 2026-10-16 全部重新研究過。
本 skill 只吸收下列來源的原則，用自己的話針對 JET 改寫，沒有複製原文；引用的樣式名稱與偵測規則名稱只用來對照。
研究過程的完整筆記在本機 `artifacts/research/2026-10-08-frontend-design-research.md`，不進 Git。

## 使用者指定的方向與原話

- MindBridge 的 [KPMG 合作頁](https://www.mindbridge.ai/partner-program/kpmg-mindbridge/) 是使用者 2026-10-10 指定的參考。
  原話與樣張在 KCT 需求計畫（歷史文件）的
  「整體介面大改版：研究與方向（2026-10-10）」一節，總表條目是 2026-10-10-03。
  後續保留的是商業工具的結構與部分元件分工，暖紙、石板藍和淺色標題列依使用者後續裁定；不能直接恢復參考網站的深藍漸層。
- KCT 需求計畫的「介面色系、材質與標誌調整（2026-10-11）」「依 Apple 設計理念重新調整外觀（2026-10-11）」
  「整體的 Liquid Glass 質感（2026-10-12）」「動態的完整度、流程欄與訊息區（2026-10-12）」
  「第三步切換閃動與整體動態重新設計（2026-10-12）」與「加快淡入淡出、補齊展開收合與移除前的晃動（2026-10-13）」保留原話，
  總表條目是 2026-10-11-07、2026-10-11-14、2026-10-12-01、2026-10-12-02、2026-10-12-03、2026-10-13-10、2026-10-13-11 與 2026-10-13-13。
  現行結果見 [前端說明](../../../../docs/jet-frontend-description.md)。
- 介面動態與驗證循環整理計畫（歷史文件）保存動態速度、玻璃彈性與檢查時機的後續裁定，總表條目是 2026-10-15-05 與 2026-10-15-08。
  使用者否定的是標籤的拋物線，不能轉述為禁止所有回彈。
- 2026-10-16 技能整理改為「正文放有效指示、參考檔保存來源」，沒有重新採用已被後續裁定取代的樣張。
  表格表頭、「傳票符合的條件」的代號表頭與 200 筆分頁依裁定 2026-10-16-01、2026-10-16-02 與 2026-10-16-03，原話在
  資料表分頁計畫（歷史文件）；程式數值與完成狀態分別查現行來源和計畫。

下列版本、實測數字與日期都是當時研究紀錄。它們說明設計由來，不用來宣稱目前外部套件版本、帳號能力或畫面測量結果。

## 本 skill 的底稿

- Anthropic `frontend-design` skill 第三版：anthropics/skills 的提交 `41bbe19`，2026-09-03。
  https://github.com/anthropics/skills/tree/main/skills/frontend-design 。授權是 Apache License 2.0。
  採用的原則：先界定主題與受眾、先寫設計計畫再對照預設樣式自審、把大膽只用在一個地方、邊做邊截圖檢查、
  五種 AI 常見風格的分類，以及介面文案寫法。拿掉的部分：網頁首屏、行銷頁的字體冒險與裝飾動畫。
- 這台電腦的 Claude 環境另外載入同名 skill 的 2025 年第一版，要求選擇大膽極端的美學；
  它不適合 JET，本 skill 取代它在 JET 前端的角色。

## 官方提示文件

- Anthropic〈Prompting Claude Opus 5.5〉的 Frontend design defaults 一節：
  https://platform.claude.com/docs/en/build-with-claude/prompt-engineering/prompting-claude-opus-5-5 。
  點名奶油或米白底、標題斜體強調字、01／02／03 編號、等寬小標、膠囊按鈕；建議逐項點名並逐輪擴充清單。
- Anthropic〈Prompting Claude Opus 4.8〉的 Design and frontend defaults 一節：
  https://platform.claude.com/docs/en/build-with-claude/prompt-engineering/prompting-claude-opus-4-8 。
  說明暖奶油色預設不適合儀表板、金融與企業應用；建議指定具體替代方案，或先提出四個方向讓使用者選。

## 社群 skill 與工具

| 來源 | 版本與日期 | 授權 | 採用了什麼 |
|:---|:---|:---|:---|
| pbakaus/impeccable，https://github.com/pbakaus/impeccable | skill v4.5.0，2026-10-02；偵測引擎 engine-v0.1.12，2026-10-07 | Apache-2.0 | Operate 模式的原則、59 條偵測規則中的 AI 樣式名稱、狀態與錯誤訊息寫法。社群評價是適合收尾、不擅長從零設計 |
| Leonxlnx/taste-skill，https://github.com/Leonxlnx/taste-skill | 無版本號，最後提交 2026-10-07 | MIT | 禁用清單中的暖色底、陶土色與行銷文案；高密度時用細線分組。它自己說明不處理儀表板與後台 |
| nextlevelbuilder/ui-ux-pro-max-skill，https://github.com/nextlevelbuilder/ui-ux-pro-max-skill | skill.json 標示 2.13.0，最後提交 2026-10-08 | MIT | 無障礙、表單、圖表與數字格式的規則。它對金融與後台推薦的配色與字體本身就是常見預設，不採用 |
| vercel-labs/web-interface-guidelines，https://github.com/vercel-labs/web-interface-guidelines | 最後推送 2026-10-05 | MIT | 鍵盤、焦點、表單、數字與載入狀態的條目 |
| Dammyjay93/interface-design，https://github.com/Dammyjay93/interface-design | 最後推送 2026-06-20 | MIT | 只選一種深度策略、密度一致、每天上百次的操作不加動畫、瞇眼檢查 |
| garrytan/gstack 的 design-consultation、design-shotgun、design-review，https://github.com/garrytan/gstack | 最後推送 2026-10-08 | MIT | 讓非設計背景的使用者用選擇題決定方向、後台專屬的毛病清單 |
| anthropics/skills PR #1806，https://github.com/anthropics/skills/pull/1806 | 2026-09-23，尚未合併 | 不適用 | 點名禁止的實測數字；第二層預設是從它的樣本頁觀察，未經統計 |
| educlopez/ui-craft，https://github.com/educlopez/ui-craft | 無版本號；第三方介紹頁寫最後推送 2026-09-03 | MIT | 篩選控制不搶主要動作、相關的篩選分在一起。它把篩選鍵做成沒有框的按鈕，不採用 |
| abdiraimov-otabek/dashboard-design-skill，https://github.com/abdiraimov-otabek/dashboard-design-skill | README 標示 2.0，頁面沒有日期 | MIT | 一張卡用細線分組，勝過好幾張浮動卡。它把建議的篩選做成近似膠囊的晶片，不採用 |
| [edisonmbli/refactoring-ui-skill](https://github.com/edisonmbli/refactoring-ui-skill) | 2026-12-16 查閱 [技能原文](https://github.com/edisonmbli/refactoring-ui-skill/blob/main/skills/refactoring-ui/SKILL.md) | [MIT](https://github.com/edisonmbli/refactoring-ui-skill/blob/main/LICENSE)，不含原書 | 先查主次與分組，再查間距、字體與色彩。依對操作的影響排序，區分實際畫面和只讀程式的判斷。 |

2026-11-03 讀的是 [s0xDk 的同名專案](https://github.com/s0xDk/refactoring-ui-skill)。當時採用組外間距大於組內、降低其他元素來突顯重點的做法。
JET 的按鍵要看得出能按，因此保留按鍵外觀，未採用把第三級動作做成連結的建議。

## 使用者 2026-11-12 指定參考的 skill

使用者 2026-11-12 交辦做回自訂科目配對時，列了四個要參考的 skill，原話是「同時，也請務必參考以下專案 skill 來避免先前發生過的問題:」，
後面接下表的四個網址。使用者 2026-12-08 決定前端設計參考這四個 skill，來源清單照使用者給的儲存庫改正（裁定 2026-12-08-45）。
這裡只列來源與用途，沒有下載或安裝。和本 skill 衝突時，以本 skill 與使用者的裁定為準。

| 來源 | 用途 |
|:---|:---|
| blader/humanizer，https://github.com/blader/humanizer | 寫作指引，找出並改寫帶 AI 味的文字，例子以英文為主。畫面文字仍照本 skill 的「畫面文字」寫 |
| edisonmbli/refactoring-ui-skill，https://github.com/edisonmbli/refactoring-ui-skill | 用於檢查畫面，查核日期與授權見上表。 |
| Leonxlnx/taste-skill，https://github.com/Leonxlnx/taste-skill | 和上表同一個儲存庫，用途見上表 |
| DietrichGebert/ponytail，https://github.com/DietrichGebert/ponytail | 待查核，這次沒有讀它的內容 |

## 欄位條件分頁的重新設計

查核日期是 2026-11-03，用於使用者同日要求深入研究欄位條件分頁，缺少參考時上網找強化美學的 skills（裁定 2026-11-03-28）。
研究報告在本機 `artifacts/research/2026-11-03-field-picker-design-research.md`，不進 Git。

- Excel 的自動篩選、Linear、Airtable 與 Metabase，都是先選欄位，再依欄位型別出現該欄位的查法；Power BI 的篩選窗格是一個欄位一張卡。
  https://support.microsoft.com/en-us/office/filter-data-in-a-range-or-table-01832226-31b5-4568-8806-38c37dcc180e 、
  https://linear.app/docs/filters 、https://support.airtable.com/docs/filtering-records-using-conditions 、
  https://www.metabase.com/docs/latest/questions/query-builder/filters 、https://learn.microsoft.com/en-us/power-bi/create-reports/power-bi-report-filter 。
- GitHub Primer ActionList：分隔線只在幫助閱讀時才加，列尾的動作屬於次要。https://primer.style/product/components/action-list/guidelines/ 。
- 三個社群 skill 見上面「社群 skill 與工具」最後三列，用網頁讀過內容，沒有下載安裝。

採用的原則：一列只放一把按鍵，其他新增動作收進那把按鍵打開的選單；同一張紙用小標與細線分組；組外的間距大於組內。
沒有採用的部分與原因：把次要動作做成沒有框的文字、連結或晶片，和 JET 白底細框按鍵的裁定衝突；使用者裁定合併時以 JET 的規則為準
（裁定 2026-11-03-34）。收起時與打開後的樣子，是使用者從三份樣張中選的（裁定 2026-11-03-32）；選單改從按鍵打開，是使用者在內建瀏覽器試用兩種開法後選的
（裁定 2026-11-03-37）。兩者都不是從來源推得。

## 設計系統與排版規範

- IBM Carbon：data table 的樣式與使用、status indicator、empty states、notification。
  https://carbondesignsystem.com/components/data-table/usage/ 等頁。列高分級、狀態要用兩種以上線索、空狀態三分類。
- Microsoft Windows 應用程式設計：字體排印、版面間距、色彩。
  https://learn.microsoft.com/en-us/windows/apps/design/signature-experiences/typography 等頁。字級階層、只用 Regular 與 Semibold、間距數值。
- GitHub Primer data table：https://primer.style/product/components/data-table/ 。數字欄靠右與等寬數字。
- Atlassian dynamic table：https://atlassian.design/components/dynamic-table/usage 。選取不只靠反白、欄標題不放按鈕。
- W3C〈Requirements for Chinese Text Layout〉clreq：https://www.w3.org/TR/clreq/ 。正文不加字距、台灣標點多半不壓縮、強調不用斜體。
- W3C i18n〈Managing inline spaces in Chinese & Japanese〉：https://www.w3.org/International/articles/styling/inline-space 。
- MDN 相容性資料：`text-autospace` 的 `normal` 自 Chromium 140 起支援，預設不開；`text-spacing-trim` 自 Chromium 123 起支援。

## 2026 年 9 月之後的資料

查閱日期是 2026-12-01，用於使用者同日要求「使用網路上相關的最新資訊來補齊你可能過時的知識(務必更新2026年9月之後的知識，現在已經是12月了有很多大變化)」（裁定 2026-12-01-06）。
五位研究助手分別查資料表、畫面文字、設計品味、Windows 平台與排版，以及無障礙；Claude 另外重讀 MDN、英國工作及退休金部設計系統與兩頁 Microsoft 文件，核對日期與原文。
日期照來源頁面抄錄，頁面沒有寫的記為日期不明；早於 2026 年 9 月的另外註明，不當成新資料。多數頁面是用會先摘要內容的網頁讀取工具讀的，不是逐字讀全文。SAP 網站回 403，Fluent 2 的網址回 404。

### 資料表與截斷

- Elastic EUI 的資料格與浮出框說明：https://eui.elastic.co/docs/components/data-grid/cells-and-popovers/ ，日期不明。可以展開的格子取得焦點後，按 Enter 或 F2 開合浮出框，按 Esc 關閉。
- AG Grid 的提示說明：https://www.ag-grid.com/javascript-data-grid/tooltips.md ，標示版本 36.3.0，日期不明。提示可以設成只在內容被截斷時出現；改用瀏覽器原生的 `title` 提示時，延遲與只在截斷時出現這兩項設定都沒有作用。
- Chrome for Developers 的單行溢出指引：https://developer.chrome.com/docs/modern-web-guidance/guides/ui-atoms/single-line-overflow ，日期不明。用 CSS 截斷，完整文字留在頁面裡；比對 `scrollWidth` 與 `clientWidth` 判斷有沒有截斷，尺寸或文字改變時重新比對；完整內容在滑鼠移上與鍵盤聚焦時都要看得到。
- WCAG 2.1 的 1.4.13 說明頁：https://www.w3.org/WAI/WCAG21/Understanding/content-on-hover-or-focus ，頁面 2026-07-12 更新，早於 2026 年 9 月。提示不移動指標或焦點就能關閉，指標移到提示上時不消失；頁面的補充說明寫，滑鼠移上會出現的內容，鍵盤聚焦時也要能出現。
- W3C APG 的 grid 模式：https://www.w3.org/WAI/ARIA/apg/patterns/grid/ ，日期不明，頁尾只有 Copyright 2026。表格資料可以編輯或操作時，grid 模式特別適合；整個 grid 只占一個 Tab 停留點，一般 table 裡每個可聚焦的元素則各占一個。
- Microsoft TableView 控制項：https://learn.microsoft.com/en-us/windows/apps/develop/ui/controls/table-view ，頁面 2026-11-16。拖曳表頭邊緣調整欄寬，拖曳途中按 Esc 取消；控制項另有 Compact、Standard、Comfortable 三種密度設定。這個控制項仍是實驗性 API，Microsoft 不建議用在正式發行的應用程式。
- Microsoft 在 WinUI 顯示表格資料的說明：https://learn.microsoft.com/en-us/windows/apps/get-started/line-of-business/display-tabular-data ，頁面 2026-11-13。表頭與每一列用同一組明確欄寬，可能超出欄寬的值截斷並附完整值的提示，並在不同文字縮放與視窗寬度下測試。
- raw.studio 的資料表文章：https://raw.studio/blog/data-table-ux ，2026-09-22。截斷規則選定一種就一致套用，不讓單一長字串撐高整列；需要複製的值用點擊展開。

### 畫面文字

- 英國工作及退休金部設計系統的元件選擇指引：https://design-system.dwp.gov.uk/choose-a-component/how-to-choose-components ，頁面沒有日期，該設計系統的最新更新頁把這份指引列在 2026 年 11 月發布。依使用者能不能補救，把錯過的後果分成輕微、中等、嚴重，越嚴重越需要醒目；使用者會學著忽略一直很醒目的元件；內嵌說明、可展開說明與警示比較容易失去原本的意思。
- IBM Carbon 的提示使用規範：https://carbondesignsystem.com/components/tooltip/usage/ ，頁面 2026-09-30。滑鼠提示只放簡短、不能點的補充；完成工作必需的資訊不放在提示裡。
- Nielsen Norman Group 談說明圖示的文章：https://www.nngroup.com/articles/info-tips-bad/ ，2026-01-23，早於 2026 年 9 月。說明圖示不該拿來補救含糊的標籤或過密的版面，也不該把必要內容藏進去讓畫面看起來清爽；真正需要先看到的資訊要直接放在畫面上。
- Nielsen Norman Group 比較原始資料與整理後資料的文章：https://www.nngroup.com/articles/raw-data-vs-synthesized-data/ ，2026-11-20。只給 AI 原始使用者意見產生的設計，比給整理後研究結果的設計更常漏掉關鍵資訊，例如結帳流程每一步都該看得到的品項與總額。
- HackerNoon 上談 AI 替自己設計介面的文章：https://hackernoon.com/why-ai-agents-keep-designing-interfaces-for-themselves-instead-of-humans ，2026-11-11，個人實作經驗。AI 改過的畫面會累積它自己才需要的說明；只做外觀整理，字數不會變少。
- Pranav Desai 的個人部落格：https://godobject.dev/blog/10-tells-of-slop/ ，2026-09-27。點名每個大標題底下都配一行副標、永遠不會變的狀態標籤，以及從開發對話帶上畫面的字。
- Hacker News 討論串：https://news.ycombinator.com/item?id=49867038 ，頁面只寫 64 天前，依查閱日推算約 2026-09-28，屬使用者意見。點名重複文字、替畫面旁白的標籤與後端脈絡外洩。
- Built In 談 AI 設計同質化的文章：https://builtin.com/articles/ai-design-slop-era ，2026-11-25，作者 Tanya Donska。放進任何產品都說得通的空狀態與錯誤句，是 AI 產出的特徵。

### Windows 與排版

- Microsoft 業務應用程式的設計指引：https://learn.microsoft.com/en-us/windows/apps/get-started/line-of-business/design-for-lob ，頁面 2026-09-16。WinUI 沒有適合所有控制項的通用緊湊模式，要放更多資訊時先改善分組、篩選、漸進揭露與視窗調整；密集、常駐的資料不直接放在高度半透明的表面上。
- Microsoft 給 GitHub Copilot 用的業務應用程式 XAML skill 說明頁：https://learn.microsoft.com/en-us/windows/apps/get-started/line-of-business/windows-lob-xaml-skill ，頁面 2026-10-05。在 Windows 縮放 100%、150%、200%、250% 與較長的字串下檢查；同一塊畫面只讓一個容器負責捲動，避免捲動套著捲動。
- MDN 的 `text-autospace`：https://developer.mozilla.org/en-US/docs/Web/CSS/text-autospace ，頁面 2026-11-25 修改，初始值寫成 `normal`。WebView2 實際顯示時，預設會不會在中文與英數之間加空白，這次沒有查證。
- W3C《中文排版需求》的 Group Note 草案：https://www.w3.org/TR/2026/DNOTE-clreq-20261104/ ，2026-11-04。修訂記錄只列編輯、格式與翻譯的修正。

### 無障礙

- W3C WCAG 3.0 工作草案：https://www.w3.org/TR/WCAG30/ ，2026-09-10；WCAG 3 介紹頁：https://www.w3.org/WAI/WCAG3 ，頁面 2026-11-16 更新。WCAG 3 還要幾年才會成為正式標準，WCAG 2 仍是現行標準；介紹頁建議現在先符合 WCAG 2.2。
- W3C 的 2.5.7 拖曳動作說明頁：https://www.w3.org/WAI/WCAG22/Understanding/dragging-movements ，頁面 2026-08-10 更新，早於 2026 年 9 月。拖曳的功能要有不必拖曳、單一指標就能完成的方式，只有鍵盤替代不算。
- W3C 技術 C40：https://www.w3.org/WAI/WCAG22/Techniques/css/C40 ，頁面 2026-01-12 更新，早於 2026 年 9 月；焦點外觀說明頁：https://www.w3.org/WAI/WCAG22/Understanding/focus-appearance ，頁面 2026-10-04 更新。焦點外觀說明頁要求焦點框至少 2px 粗，這是 AAA 等級的準則；C40 指出瀏覽器在強制色彩模式下常把 box-shadow 拿掉，只用 box-shadow 畫的焦點框會看不見。
- WHATWG HTML 規格的 `title` 屬性說明：https://html.spec.whatwg.org/multipage/dom.html#the-title-attribute ，整份規格頁面標示 2026-12-01 更新。規格不鼓勵依賴 `title`，因為很多瀏覽器要用滑鼠這類指標裝置才叫得出提示，只用鍵盤或只用觸控的人看不到。

採用的原則：只有真的被截斷的格子才能點開；滑鼠提示只放簡短補充，不收納寫不出審計員需求的文字；改完畫面先做一輪只刪字的檢查，刪完核對必要資訊；不做全工具的密度切換；焦點框用 outline；無障礙以 WCAG 2.2 AA 為準。

沒有採用的部分與原因：

- IBM Carbon 的資料表規範 https://carbondesignsystem.com/building-blocks/core/components/data-table/guidelines （頁面 2026-09-30）讓欄標題先換成兩行再截斷，PatternFly 的截斷規範 https://www.patternfly.org/components/truncate/design-guidelines （日期不明）主張避免截斷表頭；JET 表頭維持單行，照裁定 2026-10-16-01。
- SAP Fiori 1.151 版的換行與截斷規範 https://www.sap.com/design-system/fiori-design-web/v1-151/foundations/writing-and-wording/ux-writing/wrapping-and-truncating-text （日期不明）建議不用滑鼠提示顯示全文，改用文字連結打開浮出框；JET 照裁定 2026-11-03-03 保留滑過看全文，也照裁定 2026-12-01-03 不在格子裡加按鈕、圖示或其他元素。SAP 網站回 403，這一條只讀到搜尋摘要。
- 同一份 Carbon 資料表規範建議列的滑鼠移上底色一律開啟，整列不能點時也一樣。這會改變使用者已接受的表格樣子，目前也沒有審計員遇到的問題支持，不採用。
- Microsoft TableView 讓拖曳欄寬的途中按 Esc 取消，欄寬回到開始拖曳前的寬度。JET 的欄寬功能在讀到這一條之前就做完了，這一項沒有實作，也沒有請使用者確認；要加時先寫測試，並請使用者確認。
- raw.studio 建議給進階使用者切換成緊湊的列高，Microsoft TableView 也有三種密度設定；Microsoft 的業務應用程式指引說不要套用全工具的密度覆寫，JET 照後者。
- Elastic EUI 的表格版面指引 https://eui.elastic.co/docs/components/tables/layout-guidelines/ （日期不明）主張數字、金額、布林值與短文字欄永不換行也不截斷，固定選項的欄要設最小寬度放得下最長的值。JET 的欄寬由審計員自己拖曳，照 `AGENTS.md` 的「預設審計員可信」，不另加限制。
- dev.to 一篇年份不明的文章 https://dev.to/thekitbase/saas-dashboard-design-trends-in-2026-with-examples-121m 主張深色優先，Fuselab 的文章 https://fuselabcreative.com/ui-ux-design-trends-2026-modern-ui-trends-ux-trends-guide/ （頁面 2026-10-23 更新）則建議深色只當使用者要求時才提供的切換選項，兩者互相衝突；JET 維持暖紙色系與淺色標題列，照裁定 2026-10-11-07 與 2026-10-11-10。
- MDN 的 interest invokers 說明 https://developer.mozilla.org/en-US/docs/Web/API/Popover_API/Using_interest_invokers （頁面 2025-12-09 修改，早於 2026 年 9 月）寫 `interestfor` 只能掛在連結、按鈕與 `area` 上，格子不能直接觸發。HTML 的 `focusgroup` 從 Chrome 150 開始支援（https://developer.chrome.com/blog/new-in-chrome-150 ，2026-06-30，早於 2026 年 9 月），二維的格狀導覽延後處理（Adrian Roselli 的測試文章 https://adrianroselli.com/2026/07/focusgroup-tests.html ，2026-07-05，早於 2026 年 9 月）。JET 實際使用的 WebView2 版本沒有確認，這兩項都不採用。
- 2026 年 9 月之後談 AI 介面特徵的文章多是個人部落格與社群討論，只用來找出要刪的字，不當成規則的唯一依據。
- 使用者 2026-12-02 決定：固定表頭改成不透明底色（裁定 2026-12-02-08）；拖曳欄寬不另加不必拖曳的方法，被截斷的格子只用滑鼠開合（裁定 2026-12-02-07）；
  表格框內和頁面同時捲動這件事，使用者 2026-12-22 決定維持現在的做法，不採用只有頁面捲動的設計（裁定 2026-12-22-11）。

查不到的資料：

- Microsoft Fluent 2 的表格規範，兩個網址都回 404；Atlassian 與 Material 3 在 2026 年也查不到表格截斷、欄寬或密度的規範。
- Nielsen Norman Group 在 2026 年 9 月到 11 月專講說明文字、滑鼠提示、空狀態或錯誤訊息的文章；GOV.UK 核心設計系統、Microsoft、Apple 與 Atlassian 的寫作指南，在這段期間也查不到有日期的更新。
- 主要設計系統在 2026 年 9 月之後，針對「格子裡不放按鈕或圖示時怎麼看全文」的明確規範，以及比較滑鼠提示、就地展開與側欄三種做法的實證研究。
- AI 產生的介面多出多少說明文字的量化研究。
- WebView2 Runtime 156 與 159 的發行說明，以及 Edge 153 到 158 的網頁平台發行說明裡，和色彩主題、字型或中文排版有關的變更。
- 2026 年 9 月之後 WCAG 2.2 的規範性修改，以及 W3C APG 給可調整欄寬表頭的專門模式。

## Apple 的設計理念與 Liquid Glass

查核日期是 2026-10-11，用於使用者同日要求「借用蘋果在設計的思路，長年下來到現在最新的改動之後的理念和表達」的調整。
兩份研究筆記在本機 `artifacts/research/2026-10-11-apple-design-research.md`，不進 Git。HIG 頁面是 JavaScript 產生的，
直接抓網頁只拿到標題，要改抓 `https://developer.apple.com/tutorials/data/design/human-interface-guidelines/<頁名>.json`。

- Human Interface Guidelines：Design principles（2026-06-08 新增）、Materials、Toolbars、Sidebars、Scroll views、Layout、Color、
  Branding、Motion、Buttons、Pointing devices、Focus and selection、Designing for macOS。
  https://developer.apple.com/design/human-interface-guidelines/ 。
- WWDC 逐字稿，網址是 `https://developer.apple.com/videos/play/<年份>/<編號>/`：
  2018 年 803「Designing Fluid Interfaces」；2020 年 10640「Design for the iPadOS pointer」；
  2023 年 10072「Principles of spatial design」與 10076「Design for spatial user interfaces」；
  2025 年 219「Meet Liquid Glass」、356「Get to know the new design system」、310「Build an AppKit app with the new design」、
  323「Build a SwiftUI app with the new design」與 102 Platforms State of the Union；
  2026 年 101 主題演講、102 Platforms State of the Union、289「Modernize your AppKit app」、269 與 250「Principles of great design」。
- Apple Newsroom 2025-06-09 的新設計發表稿；Apple 支援文章 123075 與 122868，記載 26.1 起的 Clear 與 Tinted 外觀選項。
- 第三方：Nielsen Norman Group〈Liquid Glass Is Cracked, and Usability Suffers in iOS 26〉，2025-10-10，https://www.nngroup.com/articles/liquid-glass/ 。

採用的原則：內容層與操作層分開，玻璃只用在操作層、不疊玻璃；層級靠版面與分組，不靠裝飾；內容捲到浮動元素下面時才出現分界，
Mac 與表頭用清楚的分界；巢狀形狀同心；顏色只給主要動作與狀態；按下時立刻回饋、材質從裡面亮起；換狀態時元素從原處移動過去，
預設不回彈；降級設定要讓玻璃變成不透明。也採用 2026 年 Mac 介面的修正方向：頂端一條一致的工具列、側欄貼齊視窗邊緣、
側欄圖示帶顏色、選取的導覽項目用半粗體、玻璃更霧更好讀。

2026-10-11 第三次調整再從同一批來源採用：元素在兩個狀態之間變形而不是消失再出現（WWDC25 219 的 morphing 與 materialization，
用在條件飛進條件組與新的一列浮現）；可以拿起來的東西在指標移上去時浮起一點（WWDC20 10640 的 lift，JET 只加長影子、不放大）；
無框按鈕用 tint 色表示能按、一般文字不上色（人機介面指引 Buttons）；展開的內容從標題長出來，維持空間一致性（WWDC18 803）。
頂部改回橫跨整個視窗的一條標題列，是使用者從兩種樣張中選定的（裁定 2026-10-11-10），不是從 Apple 來源推得。

2026-10-12 使用者認為條件飛進條件組的做法像廉價的套版，所以變形只用在起點與落點：標籤大小不變地帶過去，
只在落點讓字疊在同樣的標題上再交接，途中不變形；移動原本用 Core Animation 的 ease-in-ease-out，同一天稍後改用下一節的彈簧。
加入、移除、清除與換掉的東西一律從原處長出來或收回去，這是同一個空間一致性的原則套到整個 JE Tool，
不是新的 Apple 來源。流程欄的選取同樣大小平移，是使用者的要求（裁定 2026-10-12-02），不是從來源推得。

沒有採用的部分與原因：玻璃的折射，因為 CSS 只能模糊、做不出折射，而且 JET 的控制項底下多半是平的紙面，折射也看不出來；
固定在畫面底部、內容從下面經過的玻璃操作列，因為它會蓋住條件列，Gui 測試用真實滑鼠點擊時也會被擋住；
跟著指標的高光，因為它在 iPadOS 是用來顯示被吸附的指標真正的位置，Windows 的指標不會被吸附；膠囊形按鈕，
因為 Apple 在密集的 Mac 版面也只給大尺寸控制項用膠囊，JET 的按鈕形狀又是使用者核准過的 6px。

## Apple 的動態與跨平台一致性

查核日期是 2026-10-12，用於使用者同日要求「先完整的研究近年來蘋果的設計哲學」再重做動態。三份研究筆記在本機
`artifacts/research/2026-10-12-apple-motion.md`、`2026-10-12-apple-consistency.md` 與 `2026-10-12-web-spring-motion.md`，不進 Git。

- Apple 的彈簧：WWDC23 10158「Animate with springs」與 10156「Explore SwiftUI animation」，WWDC24 10145「Enhance your UI animations and transitions」，
  SwiftUI `Spring` 文件 https://developer.apple.com/documentation/swiftui/spring 。彈簧只用 duration 與 bounce 描述，duration 是看起來完成的時間；
  stiffness 是 (2π ÷ duration)²，阻尼比是 1 − bounce；彈簧被打斷時保留速度。公式用文件的兩個範例數字驗算過。
  WWDC23 投影片上的阻尼寫法照字面算單位不對，Apple 開發者論壇 thread 739811 的修正版和文件範例一致。
- 人機介面指引 Motion（2025-09-09 更新）與 Accessibility：回饋要簡短精準，一般 App 不替頻繁的互動加動態，動畫要能取消；
  Liquid Glass 對觸控的反應比較明顯，對觸控板比較收斂；降低動態時把移動改成淡入淡出。整頁沒有給任何毫秒數。
- 跨平台的一致性：上一節列的 WWDC25 219、356、310 與 WWDC26 250、289，另讀人機介面指引 Layout 2026-09-09 版。
  同一套元件構造在各平台只調整密度、尺寸與擺放；空間大小只決定露出多少功能；看起來一樣的東西，行為也要一樣。
- 網頁實作：Chrome for Developers 的〈CSS linear() easing function〉、〈Animate to height: auto〉與〈Hardware-accelerated animations〉，
  MDN 的 `linear()` 與 `Animation.commitStyles()`，以及 Lighthouse 12.6.1 的 non-composited-animations 原始碼。
  第三方工具 https://www.kvin.me/css-springs 取樣出來的曲線，和用上面公式算的一致。

採用的原則：全部的動態用同一組 Apple 的彈簧參數，被打斷時帶著速度接著走；CSS 的 `linear()` 只能取樣固定的曲線，轉場被打斷時從零速重來，
所以會被連續操作打斷的動態改由 `app.js` 用公式解播放。時間比 Apple 預設的 0.5 秒短一點，依據是人機介面指引說 Liquid Glass 用觸控板操作時的反應比直接觸控收斂，用滑鼠操作的 JET 跟著收斂；
0.34、0.4 與 0.32 秒這些數字是 Claude 依此判斷，不是 Apple 給的；2026-10-15 同比例縮短成 0.28、0.22 與 0.3 秒，
也是 Claude 依「不回彈的彈簧形狀相同、只差時間長短」所做的判斷，沒有另查新的來源。同一份筆記整理的建議是選單 0.25 到 0.3 秒、
選取與清單插入 0.3 秒、面板收合 0.3 秒；收起的 0.22 秒比收合建議短，理由是收起時字先淡出，要拿掉的東西不需要看清去向。原地改變的東西在兩個狀態之間變形，不消失再出現（WWDC25 219）；
內容差很多的整塊先淡掉舊的、再淡入新的，是 Claude 看過逐格截圖後的判斷，Apple 文件沒有規定先後順序。降低動態時直接換。

沒有採用的部分與原因：View Transitions，因為新的轉場會讓前一個直接跳到終點、不保留速度，連續操作時會跳；
`composite: 'add'` 這類疊加的動畫，因為 Chromium 不能在合成層播放它。研究也沒有找到要推翻已裁定外觀的理由，所以這次不重做外觀。

## Liquid Glass 與動態性格的重新查核

查核日期是 2026-10-15。使用者同日指出 2026-10-13 的「goofy」是指拋物線軌跡、不是回彈（裁定 2026-10-13-12、2026-10-15-05），要求完整確認 Apple 現行的
Liquid Glass 設計元素與理念，避免拆東牆補西牆。這次由 Claude 直接讀原文，不經研究助手轉述；筆記在本機
`artifacts/research/2026-10-15-apple-liquid-glass-recheck.md`，不進 Git。

- 人機介面指引共 44 頁，重點是 Design principles（2026-06-08 加入）、Materials、Motion、Color、Buttons、Toolbars、
  Segmented controls、Scroll views、Accessibility、Windows 與 Designing for macOS。
  網址是 https://developer.apple.com/design/human-interface-guidelines/ 加上頁名，例如 `motion`、`materials`、`windows`。
- 技術文件：Liquid Glass 總覽與 Adopting Liquid Glass（https://developer.apple.com/documentation/technologyoverviews/liquid-glass ），
  SwiftUI 的 Applying Liquid Glass to custom views、`Spring` 與 `Animation.snappy`、`smooth`、`bouncy`。
- WWDC：2025 年 219、356、310、323、284 與 102；2026 年 250、289、278、269 與 102；2023 年 10158；2024 年 10145；2018 年 803。

查到的事實：

- WWDC25 219：玻璃在互動時立刻彎曲、帶著像凝膠的彈性；元件互動時可以暫時浮起成玻璃；出現與消失不是淡入淡出，
  而是逐步調整折射與模糊。開啟「減少動態效果」會關掉玻璃的彈性；人機介面指引 Accessibility 對這個設定的做法第一條是收緊彈簧、減少回彈。
- 人機介面指引 Motion：Liquid Glass 對觸控板的反應比直接觸控收斂；回饋要簡短精準；頻繁的互動不另加動態；不要讓人等動畫跑完。
- WWDC26 289：macOS 27 給控制項、按鈕與互動控制項的容器加上被點擊時的輕微回彈，原文提醒「A little goes a long way」。
- WWDC23 10158：先用 duration 定節奏，再用 bounce 定性格。bounce 約 0.15 時「doesn't feel very bouncy yet」，但收尾比較俐落；
  約 0.3 開始明顯；0.4 以上對介面太誇張；拿不定時用 0。
- 人機介面指引 Windows：不在作用中的視窗不使用 vibrancy，看起來比較收斂、離得比較遠。
- WWDC26 250：Craft 包含「responsive animations」；按了按鈕要等才有反應，會讓軟體顯得脆弱。

採用的原則：分層、材質與色系維持 2026-10-11、12 的裁定，和上面的事實一致。動態分成兩種性格：玻璃層被操作的東西用 bounce 0.15，
內容層的版面改變維持 bounce 0；Claude 計算同樣的 duration 下，bounce 0.15 走完 95% 的時間從 0.755 倍提早到 0.59 倍，
最多只超過目標 0.6%。選單和對話框用同一種浮現，從稍小、稍霧變清楚；視窗不在前景時玻璃改成不透明。使用者同日選「直接照建議改」（裁定 2026-10-15-05）。
帶過去的標籤維持直線，因為使用者不喜歡的是拋物線軌跡。2026-10-15 第五步實測，從按下到第一個畫格都在 56 到 64 毫秒，
慢的主因是動態的長度與不回彈的長尾巴，不是畫面重繪。

沒有採用的部分與原因：流程欄與底線頁籤的選取不回彈，因為它們是導覽與內容層的標記，不是浮起的玻璃；
帶過去的標籤與中欄的捲動不跟著彈簧超出目標，因為字要剛好疊在標題上，中欄也不能捲過頭。

## Skill 格式

2026-10-16 重新查核格式入口，載入行為以 [agent-compatibility.md](../../../harness/agent-compatibility.md) 為準。

- [Claude Code skills](https://code.claude.com/docs/en/skills)：專案技能放在 `.claude/skills/`；正文之外的參考檔按需讀取。
- [Codex skills](https://learn.chatgpt.com/docs/build-skills)：正本使用 `.agents/skills/`，`agents/openai.yaml` 可設定 `allow_implicit_invocation`。
- [VS Code skills](https://code.visualstudio.com/docs/agent-customization/agent-skills)：技能位置與可選欄位依所選 harness 判斷。
