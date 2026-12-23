# JET 架構與流程圖

首次 SAT 的現行 SQLite 架構請看 [Technical Document](<../SAT/Technical Document.docx>) 第 6 節，實體關聯圖、類別圖、元件圖、部署圖與活動圖在 [Diagrams](../SAT/Diagrams/) 資料夾。
放大不會模糊的版本是 [系統架構圖](system-architecture.svg)、[元件圖](component.svg)、[部署圖](deployment.svg)與[循序圖](validation-sequence.svg)。
四張圖都可以用 draw.io 開啟 [architecture.drawio](architecture.drawio) 編輯，產生方式見[產生工具的說明](../../tools/harness/sat-documents/README.md#架構圖)。

## 資料驗證循序圖

![按下「執行驗證」之後各元件的執行順序](validation-sequence.png)

- 圖上畫的是一次成功的資料驗證。第 5、6、8、12、14、16、17、19 步的回覆省略不畫。
- 第 14 步之後失敗時，已經存好的驗證結果仍會保留。
- 第 11 步是 `ValidateRunHandler` 先交給資料存取元件的回呼。
- 第 19 步由 Bridge 透過 Domain 定義的介面呼叫，所以元件圖上沒有從 Bridge 直接連到 `Persistence、Sql` 的線。
- 第 20 步之後，前端會接著要求產生驗證報告與科目配對範本，不在這張圖的範圍。

## 依程式快照繪製的詳細圖表

下列詳細圖表依固定的程式快照繪製，快照之後的修改不在圖上；快照的版本記在 [manifest.json](diagrams/manifest.json)。
入口分成 7 組，共 25 張 Archify 圖與 10 個 LikeC4 視圖。

開啟[圖表入口](diagrams/index.html)，即可在本機查看，不需要安裝繪圖工具或啟動 JET。

| 想了解什麼 | 從哪裡開始 |
|:---|:---|
| JET 做什麼，資料放在哪裡 | 入口的「先認識 JET」 |
| 匯入、篩選與底稿匯出怎麼進行 | 「看操作怎麼進行」與「看資料如何流動」 |
| 程式怎麼處理，資料表如何連接 | 「追查處理順序」、「查程式分工」與「查資料表」 |
| 電腦需要什麼，案件如何移轉 | 「準備部署與維護」 |

每張圖下方的「查閱這張圖的依據」可展開程式位置與摘錄。圖表範圍、線條意義與圖表來源見[閱讀說明](diagrams/README.md)。完整文字規格見[系統規格](../jet-guide.md)。

## 還沒有涵蓋的內容

目前仍缺完整分層資料流圖、所有 action 的追溯，以及正式部署與維護手冊。
