# JET Copilot repository adapter

開始修改前，先讀取並遵守 [`AGENTS.md`](../AGENTS.md)。它是 GitHub Copilot、Claude Code、Codex、VS Code AI Agent、
Gemini CLI 與 Google Antigravity 的共用規則權威；本檔只是 Copilot 與 VS Code 的入口，不建立第二套架構或工作流程。
`docs/standards.md` 依主題列出現行標準，每項只寫摘要並指回寫規則全文的文件。

若目前 Copilot 介面沒有自動載入連結內容，至少先遵守下列安全摘要，再開啟 `AGENTS.md` 核對完整規則：

- 回覆使用者，以及交給子代理或其他工作階段的指示，一律用繁體中文。
- 未經使用者明確授權，不 stage、commit、push、變更 remote，也不主動提議這些操作。
- 使用者說要提交時，提交後一併推送，只推這個儲存庫。發布副本 je-tool-clean 暫停同步，等使用者指示時才用
  `tools/harness/release-copy/JetReleaseCopy.ps1` 同步，步驟見 `tools/harness/release-copy/README.md`。
- 禁止 `git add -A`、`git add --all`、`git add -u`、`git add .` 與 `git write-tree`；獲准後只加入明確路徑。
- Commit、PR 與同步說明不得自行加入 `Co-Authored-By`、`Generated with` 或其他 AI 署名。
- `AGENTS.md` 所列的本機私人資料目錄只能在本機讀取，用來核對業務邏輯；不寫入、不複製進儲存庫、不上傳、不記錄，
  也不送進聊天或外部服務。驗證命令與測試只用合成資料，不讀取真實案件，平常工作也不順便搜尋這些目錄。
- 正式驗證只使用 `pwsh -NoProfile -File tools/verify.ps1` 進入，不用直接 `dotnet test` 取代收據、鎖與清理。
- 測試、量測效能、截圖與診斷都不在使用者的桌面開 JET 視窗，沿用 `Gui` 另開 Windows 桌面的做法。
- 文件與程式碼不寫驗證收據的編號，也不用自己編的代號統稱事項，例如「B1」「第二組」，要寫事項本身是什麼。
- `src/JET` 的註解只寫程式現在做什麼、為什麼這樣做，不寫裁定編號、測試收據、開發日期、計畫與階段、Agent，
  也不寫 `docs/`、`tools/` 這些其他目錄的路徑。
- Commit 與 PR 內文保持精簡，只寫主要變更與必要原因，避免詳細描述實作過程、驗證細節與逐項修改內容。

專案目的與公司環境限制見 [`docs/project-context.md`](../docs/project-context.md)；跨 session 開發先讀
[`docs/development-status.md`](../docs/development-status.md) 的現行計畫，再依
[`.agents/harness/development-workflow.md`](../.agents/harness/development-workflow.md) 核對實際工作樹。
