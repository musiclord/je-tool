# Gemini CLI 與 Google Antigravity 的入口

@./AGENTS.md

`AGENTS.md` 是所有 AI 編碼工具共用的規則，本檔不另寫規則。Gemini CLI 預設只讀 `GEMINI.md`，
上面那一行是 Gemini CLI 的匯入寫法，把 `AGENTS.md` 的內容接進來。Google Antigravity 本來就會讀工作資料夾的
`AGENTS.md` 與 `GEMINI.md`，那一行在 Antigravity 只會換成檔案的完整路徑，不會把同一份規則再載入一次。
這兩件事是照 2026-12-08 查到的官方說明寫的，還沒有在這台電腦實際載入確認，依據見 `.agents/harness/agent-compatibility.md`。

這兩個工具沒有 Claude Code 與 Codex 那樣的開場脈絡、命令攔截與收尾提醒，差異見
`.agents/harness/agent-compatibility.md`。因為開場時不會自動整理脈絡，開工時可以自己執行唯讀的
`pwsh -NoProfile -File tools/verify.ps1 -Command Context`，取得現行計畫、工作樹與近期驗證。
開始大型開發前，另讀 `docs/development-status.md` 指向的現行計畫，專案方向與正式環境限制見 `docs/project-context.md`。
