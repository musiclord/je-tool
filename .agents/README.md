# 給 AI 編碼工具的檔案

這個目錄放的是只有 AI 編碼工具（Claude Code、Codex、GitHub Copilot、VS Code 的 agent、Gemini CLI 與 Google Antigravity）
才需要讀的流程文件、技能與 hook 腳本。人類維護者看 `README.md`、`CONTRIBUTING.md` 與 `docs/` 就夠了；這裡的內容不另立規則，
規則的唯一正本是根目錄的 `AGENTS.md`。`docs/standards.md` 依主題列出現行標準，每項只寫摘要並指回寫規則全文的文件。

| 位置 | 內容 |
|:---|:---|
| `harness/harness.md` | 驗證框架負責什麼、怎麼判定通過、私人資料怎麼保護。命令與參數看 `tools/README.md` |
| `harness/development-workflow.md` | 需要跨多個步驟或工作階段的開發怎麼立案、續接與關閉，子代理怎麼分工，以及各工具的對話紀錄放在哪裡 |
| `harness/agent-compatibility.md` | 各平台讀哪些檔、權限攔截與 hook 怎麼註冊、怎麼確認已載入 |
| `harness/frontend-design-mode.md` | 用內建瀏覽器或 Preview 調整前端時的工作方式與正式整合順序 |
| `harness/convergence-and-memory.md` | 多個 session 的觀點與待辦如何收斂，什麼算專案記憶 |
| `harness/sat-documents.md` | SAT 送審文件以公司目錄為標準的對照、誰填什麼、寫作界線與交付前檢查 |
| `harness/sat-first-submission.md` | 首次送審的 SAT 文件和通則不同的規定，包括指定的版本與 commit ID、不留待填寫、敏感度標籤、定稿的位置，以及怎麼改指定送審版本 |
| [harness/architecture-documentation.md](harness/architecture-documentation.md) | RepoWise、Roslyn、LikeC4 與 Archify 的分工、來源證據，以及整併 diagram-design 後的設計、重繪與看圖方式 |
| `skills/jet-converge/` | 使用者明確呼叫 `$jet-converge` 時的收斂訪談 |
| `skills/jet-readable-docs/` | 把面向人的文字改成台灣日常中文的檢查表與範例 |
| [skills/security-audit/](skills/security-audit/SKILL.md) | Cloudflare 的安全檢查流程；紀錄位置見 [docs/security/README.md](../docs/security/README.md) |
| `skills/jet-frontend-design/` | 前端外觀的設計簡報、已裁定方向、AI 預設樣式禁止清單與無頭截圖檢查 |
| `hooks/` | Claude Code 與 Codex 共用的 SessionStart、PostToolUse 與 Stop hook 腳本 |

Claude Code 另有 `.claude/`，Codex 另有 `.codex/`，裡面只放各平台的註冊與薄入口，內容都指回這裡。
Gemini CLI 與 Google Antigravity 從根目錄的 `GEMINI.md` 與 `AGENTS.md` 進入，直接讀 `skills/`，沒有另外的設定資料夾。
