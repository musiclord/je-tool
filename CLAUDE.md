# Claude Code repository adapter

@AGENTS.md

`AGENTS.md` 是 Claude Code、GitHub Copilot、Codex、VS Code AI Agent、Gemini CLI 與 Google Antigravity 的共用權威。本檔只使用 Claude Code
原生的 `@AGENTS.md` 語法匯入它，不複製 harness、profile、Git、隱私或命令規則。使用者明確呼叫
`$jet-converge` 時，`.claude/skills/jet-converge/SKILL.md` 只負責轉讀 `.agents/` 下的共用正本。

開始大型開發前，另讀 `docs/development-status.md` 指向的現行計畫；專案方向與正式環境限制見
`docs/project-context.md`。Claude 的 auto memory 不是儲存庫證據，不能取代現行文件、測試或本次驗證的收據。
使用者的標準如果只記在 auto memory，其他工具讀不到，要寫回儲存庫，做法見 `.agents/harness/convergence-and-memory.md`。

使用者要求前端設計或畫面註解時，依 `.agents/harness/frontend-design-mode.md` 續接。
Code 本機 Preview 使用 `.claude/launch.json`，先確認合成素材有效；Claude Design 的交接界線見 `.agents/harness/frontend-design-mode.md`。
