# Claude Code 的入口

@AGENTS.md

上面那一行匯入所有 AI 編碼工具共用的規則。這份檔案只寫 Claude Code 才需要知道的事，不重抄規則。

- 開始大型開發前，先讀 `docs/development-status.md` 指向的現行計畫。專案方向與正式環境限制見 `docs/project-context.md`。
- 內建的 Explore 與 Plan 子代理不會載入這份檔案與 `AGENTS.md`。用它們查 JET 時，交辦內容要寫明先讀 `AGENTS.md`、不執行 Git 命令、
  不搜尋 `data/` 底下的私人資料目錄，並用繁體中文回報。
- 使用者輸入 `/jet-converge` 時才展開收斂訪談。`.claude/skills/` 的檔案只是入口，內容在 `.agents/skills/` 的同名正本。
- 使用者要求前端設計或畫面註解時，依 `.agents/harness/frontend-design-mode.md` 續接，Claude Design 的交接界線也寫在那裡。
  Preview 的啟動設定在 `.claude/launch.json`，使用前先確認合成素材有效。
- 自動記憶只留這台電腦的路徑、工具的陷阱，以及使用者沒有選擇寫進儲存庫的偏好。使用者訂的標準要寫回儲存庫，
  做法見 `.agents/harness/convergence-and-memory.md`。記憶和儲存庫不一致時，以儲存庫為準。
- 命令攔截、hook 與它們擋不到的情形，見 `.agents/harness/agent-compatibility.md`。
