# JET 的 AI Agent 相容方式

更新日期：2026-12-23

Codex、Claude Code、VS Code、Gemini CLI 與 Google Antigravity 共用根目錄 `AGENTS.md`、現行規格和 `tools/verify.ps1`。平台設定只負責載入與執行既有規則，不另定產品方向。
本次核對儲存庫設定、共用 hook 原始碼與下列官方文件；沒有重跑各平台的 session 載入測試。官方支援、設定存在與本機實際生效要分開判斷。

使用者 2026-09-30 的分工要求：

> 請你確保相容 codex 及 vscode 的前提，開始進行整理，我需要這個專案可以相容於 codex, claude, vscode 這三個平台上的 agent 來開發，並且不得互相干擾運作機制，但他們應當共用同一套 harness 紀錄，但可以分別設置最適合的 harness 機制，比如 codex 和 claude 對於 harness 的定義和約束會不太一樣，但總體而言整個專案 `je-tool` 的開發方向應該是一致的。

## 共用與各自設定的分界

| 用途 | 共用來源 | 平台入口 |
|:---|:---|:---|
| 規則與方向 | `AGENTS.md`、`docs/` 現行文件與唯一現行計畫 | `CLAUDE.md` 透過 `@AGENTS.md` 匯入；`.github/copilot-instructions.md` 提供轉接；`GEMINI.md` 用 Gemini CLI 的匯入寫法接 `AGENTS.md` |
| 正式驗證 | `tools/verify.ps1`；收據在 `artifacts/harness/runs/` | 所有平台用同一入口 |
| Skill | `.agents/skills/` 正本 | Codex 另讀 `agents/openai.yaml`；Claude 用 `.claude/skills/` 的薄入口；Gemini CLI 與 Antigravity 直接讀正本 |
| Hook | `.agents/hooks/` 共用腳本 | `.claude/settings.json` 與 `.codex/hooks.json` 各自註冊；Gemini CLI 與 Antigravity 沒有註冊 |
| 命令攔截 | `AGENTS.md` 已有禁令 | Claude 用 permissions；Codex 用 `.codex/rules/jet.rules`；Copilot、Gemini CLI 與 Antigravity 沒有儲存庫層的攔截 |

改規則先改 `AGENTS.md`，再同步對應設定。任何規則、驗收條件或架構判斷都不以某個平台的攔截或 hook 為前提，因為其他平台看不到它們。

## 各平台會讀到哪些專案檔

下表只列 Codex、Claude Code 與 VS Code。Gemini CLI 與 Google Antigravity 見下一節。

| 專案檔 | Codex | Claude Code | VS Code 的 Local 與 Copilot |
|:---|:---|:---|:---|
| `AGENTS.md` | 沿目錄載入 | 由 `CLAUDE.md` 的 `@AGENTS.md` 匯入 | Local 依 `chat.useAgentsMdFile` 讀取 |
| `CLAUDE.md` | 不讀 | 讀 | Local 依 `chat.useClaudeMdFile` 讀取 |
| `.github/copilot-instructions.md` | 不讀 | 不讀 | Copilot 讀；Local 依 `github.copilot.chat.codeGeneration.useInstructionFiles` 讀取 |
| `.agents/skills/` | 讀 | 不讀 | 讀 |
| `.claude/skills/` | 不讀 | 讀 | 讀 |
| `.claude/settings.json` | 不讀 | 讀 language、env、attribution、permissions 與 hooks | 只有開啟 `chat.useClaudeHooks` 才讀 hooks，預設關閉 |
| `.codex/hooks.json` 與 `.codex/rules/` | 只在信任本專案時讀 | 不讀 | 不讀 |
| `.codex/config.toml` | 信任本專案時提供子代理的預設值 | 不讀 | 不讀 |

Claude Code v2.1.277 起可以在沒有 `CLAUDE.md` 時直接讀 `AGENTS.md`；有 `CLAUDE.md` 時預設只讀 `CLAUDE.md`。
JET 保留 `CLAUDE.md` 轉接檔，所以仍經由匯入讀到同一份 `AGENTS.md`，行為不因這項新支援而改變。

VS Code 可在同一個視窗選 Local、Copilot、Claude 或 Codex 的 agent harness。上表最右欄只描述 Local 與 Copilot；
選 Claude 或 Codex 時由該 harness 依自己的方式載入，不能只憑在同一個 VS Code 視窗就視為與 CLI 相同。
Copilot 各介面支援的指示檔也不同，不能把 VS Code 的支援推論到 Visual Studio 或網頁 Chat。

VS Code 的技能目錄包含 `.github/skills/`、`.claude/skills/` 與 `.agents/skills/`。JET 的 Claude 薄入口與正本同名，
VS Code 會看到兩個項目，兩者指向同一份內容；不要把重複顯示當成兩套規則。實驗性的 Codex 整合也能發現 `.github/skills/`，JET 不另複製一份。

Codex 對未信任的專案會略過整個專案層 `.codex/`。非受管理的 hook 還要逐一信任，信任依該 hook 目前內容的雜湊記錄；
`.codex/hooks.json` 改動後，改過的 hook 會被略過，直到重新信任。CLI 可用 `/hooks` 查看。2026-09-30 這台電腦的 `~/.codex/config.toml` 把 je-tool 設為 trusted；
2026-10-16 在該檔已查不到這筆設定，信任狀態以 Codex 實際顯示為準。換機後要重新信任本專案，專案層 hook 與規則才會生效。
本次沒有修改使用者信任狀態或全域設定。

Codex 子代理的預設值寫在 [專案設定](../../.codex/config.toml) 的 `[agents]`，只設定 `default_subagent_model` 和
`default_subagent_reasoning_effort`。模型與推理強度見 `AGENTS.md`「誰決定什麼」。依 [Codex 子代理說明](https://learn.chatgpt.com/docs/agent-configuration/subagents)，
指派時明示的值優先。主對話的模型與其他專案維持原設定。

Claude Code 子代理的預設值寫在 `.claude/settings.json` 的 `env`，用 `CLAUDE_CODE_SUBAGENT_MODEL` 和 `CLAUDE_CODE_SUBAGENT_EFFORT`
把模型固定成 Opus 5.6，推理強度預設 high（裁定 2026-12-22-15、2026-12-23-17）。主工作階段可以依工作難度另外指定強度。原本只在規則裡寫模型名稱，`opus` 這個簡稱改成指向新版後，部分子代理就跟著換了版本。
設定要重新開啟工作階段才生效，指派時明示的值優先。內建的 Explore 與 Plan 子代理不看 `CLAUDE_CODE_SUBAGENT_MODEL`，所以不會跟著改用 Opus 5.6。
Codex 不讀這個檔案，兩邊的設定互不影響。

Claude Code 內建的 Explore 與 Plan 子代理不載入 `CLAUDE.md` 與 `AGENTS.md`，其他子代理會載入。用這兩種子代理時，主工作階段要把適用的規則寫進交辦內容。
這兩段依據 2026-12-22 查閱的 [Claude Code 子代理說明](https://code.claude.com/docs/en/sub-agents)與[環境變數說明](https://code.claude.com/docs/en/env-vars)。

所有工具都能由主工作階段執行 `Context` 查看 `checksToReview`，多人分工時可以附 `-TeamJson` 核對，見 [`tools/README.md`](../../tools/README.md)。
子代理接收主工作階段整理的結果，不自行執行會查 Git 的命令。沒有共用腳本的工具也照此方式核對。

## Gemini CLI 與 Google Antigravity

這個月有工作階段用 Antigravity 處理 je-tool 與 je-tool-clean，所以補上這兩個工具。下面照 2026-12-08 查到的官方說明寫，
沒有在這台電腦開這兩個工具實際載入一次。

| 專案檔 | Gemini CLI | Google Antigravity |
|:---|:---|:---|
| `GEMINI.md` | 預設的情境檔。從工作資料夾往上層找，工具讀到某個子資料夾的檔案時，也從那裡往上找 | 讀工作資料夾到儲存庫根目錄每一層的 `GEMINI.md` |
| `AGENTS.md` | 預設不讀。JET 的 `GEMINI.md` 用 `@` 加相對路徑的匯入寫法把它接進來 | 讀工作資料夾到儲存庫根目錄每一層的 `AGENTS.md`，和 `GEMINI.md` 的內容合在一起 |
| `.agents/skills/` | 讀，它是 `.gemini/skills/` 的別名 | 讀 |
| `.agents/rules/*.md` 與 `.agents/AGENTS.md` | 說明沒有提到 | 讀，JET 沒有這兩種檔 |
| `CLAUDE.md`、`.github/copilot-instructions.md`、`.claude/`、`.codex/` | 說明沒有提到 | 說明沒有提到 |

Gemini CLI 的匯入寫法在程式碼區塊與行內程式碼裡不生效，所以 `GEMINI.md` 的匯入要單獨寫成一行純文字。
Antigravity 的 `@檔名` 只把路徑換成工作資料夾的完整路徑，不把內容接進來，所以 `AGENTS.md` 不會被讀兩次。
Gemini CLI 也能在設定檔的 `context.fileName` 把 `AGENTS.md` 列成情境檔。JET 沒有用這個做法，因為那要在專案放 `.gemini/settings.json`。

和 Claude Code、Codex 比，這兩個工具在 JET 少了下面幾項：

- 開場脈絡：沒有註冊 `session-context.ps1`。Gemini CLI 支援 SessionStart、BeforeTool 等 hook，設定放在專案的 `.gemini/settings.json`，
  JET 沒有這個檔。Antigravity 的規則與權限說明都沒有提到 hook。接手時自己執行 `tools/verify.ps1 -Command Context`。
- 命令攔截：Gemini CLI 的官方說明寫明，放在工作區 `.gemini/policies/` 的政策檔不會生效，要用使用者層或管理層的政策。
  Antigravity 的說明寫 CLI 的允許、詢問與拒絕清單存在使用者的全域設定，App 的設定在畫面上調整，都沒有提到儲存庫層的設定檔。所以 `AGENTS.md` 的 Git 與 `dotnet test` 禁令，
  在這兩個工具只靠 Agent 遵守，以及使用者在工具裡設的核准。
- 收尾提醒：沒有 `verification-debt.ps1` 與 `managed-doc-notice.ps1`。改過受管文件後自己執行 `Documentation`，收尾時自己依改動選擇驗證，
  並說明沒有執行的項目。
- 只能明示呼叫的技能：兩個工具的技能說明只列 `name` 與 `description`，沒有對應 `disable-model-invocation` 或 `allow_implicit_invocation` 的欄位，
  工具依描述判斷要不要用。`jet-converge` 的描述寫明只在使用者明確呼叫時使用，在這兩個工具只能靠這段描述避免誤用。

發布副本不帶 `GEMINI.md` 與 `.gemini/`，同步工具的樣式已經把它們列為不帶的路徑。Antigravity 在專案裡會建立哪些資料夾，官方說明沒有寫，待確認。
說明只提到舊的規則位置是單數的 `.agent/rules/`。

依據，2026-12-08 查閱：[Gemini CLI 的 GEMINI.md](https://geminicli.com/docs/cli/gemini-md/)、[Gemini CLI 的匯入](https://geminicli.com/docs/reference/memport/)、
[Gemini CLI hooks](https://geminicli.com/docs/hooks/)、[Gemini CLI 政策](https://geminicli.com/docs/reference/policy-engine/)、
[Gemini CLI skills](https://geminicli.com/docs/cli/skills/)、[Antigravity 規則](https://antigravity.google/docs/rules)、
[Antigravity 技能](https://antigravity.google/docs/skills)、[Antigravity 權限](https://antigravity.google/docs/permissions)。

## Repo-scoped skills

| Skill | 用途 | 啟動方式 |
|:---|:---|:---|
| `jet-converge` | 收斂跨 session 的需求與裁定 | 只有使用者明示呼叫；Codex 的 `allow_implicit_invocation: false`，Claude 與 VS Code 的 `disable-model-invocation: true` |
| `jet-readable-docs` | 寫清楚面向人的繁體中文，保留原有事實 | 可依任務自動使用 |
| `security-audit` | 使用 Cloudflare 的流程檢查程式安全性 | 安全問題可依任務使用；完整稽核或報告須有明確要求，紀錄位置見 [docs/security/README.md](../../docs/security/README.md) |
| `jet-frontend-design` | 延續已接受的視覺方向，設計與檢查前端，以及寫畫面文字與盲讀檢查。JET 前端先用它，通用的 frontend-design 或 impeccable 和它不同時，以它為準 | 可依任務自動使用；來源與詳細檢查按需讀 references |

正本都在 `.agents/skills/`；`.claude/skills/` 只轉讀正本，不放第二份內容。沒有自動技能能力的工具仍能從 `AGENTS.md` 讀同一文件。
是否提供 `$skill` 或 `/skill` 命令依工具判斷，不把某一平台的命令名稱寫成共同前提。

技能通常先載入名稱與描述，用到時再讀正文和參考檔。描述只寫何時使用與用途，不塞進完整規則；正文只保留執行需要的方向。
Codex 的專案指示預設合計上限為 32 KiB，包含其他目錄層，不能只量本儲存庫就宣稱未超限。

依據：[Codex skills](https://learn.chatgpt.com/docs/build-skills)、[Claude skills](https://code.claude.com/docs/en/skills)、
[VS Code skills](https://code.visualstudio.com/docs/agent-customization/agent-skills)。

## 命令攔截

`AGENTS.md` 與 `CLAUDE.md` 是 context，不是強制層。真正在執行前攔截的是各平台自己的權限機制，所以 JET 把 `AGENTS.md`
已有的禁令分別轉成兩個平台的設定，內容不超出 `AGENTS.md`。Claude 擋下修改兩份 HTML 範本是例外，見下表。

### Claude Code

`.claude/settings.json` 的 `permissions` 對每條命令規則都同時寫 `Bash(...)` 與 `PowerShell(...)` 兩種：

| 規則類型 | 涵蓋範圍 | 對應的 `AGENTS.md` 條文 |
|:---|:---|:---|
| `deny` | 直接 `dotnet test` | 正式測試一律從 `tools/verify.ps1` 進入 |
| `deny` | `git add -A`、`--all`、`-u`、`--update`、`.`，`git write-tree`，`git stash --all` 與 `-a`。git 後面先接全域選項的寫法另寫成 `git * add -A *` 與 `git * add -A` 這類規則 | 只能加入使用者確認的明確路徑 |
| `deny` | 用 Edit 寫入六個本機私人資料目錄：`data/test-case`、`data/temporary-test-case`、`data/legacy-parity-work`、`data/private`、`data/real-case`、`data/customer-data` | 私人資料可在本機讀取核對，不得寫入、複製進儲存庫或送出 |
| `deny` | 修改 `docs/jet-template-v1.html` 與 `docs/jet-template-v2.html` | `AGENTS.md` 沒有這一條。`docs/README.md` 寫這兩份不參與一般文件重寫，裁定總表查不到出處 |
| `ask` | `git commit`、`push`、`remote`、`reset`、`checkout`、`restore`、`clean`、`stash`、`add`。git 後面先接全域選項的寫法另寫成 `git * commit *` 與 `git * commit` 這類規則 | 沒有明確指令時不執行 |
| `ask` | `git stage`、`switch`、`rm`、`update-index`、`merge`、`rebase`、`pull`、`cherry-pick`、`revert`，效果和上一列的命令相近 | 沒有明確指令時不執行 |
| `ask` | `mcp__computer-use__*`，也就是操作實體滑鼠與鍵盤的工具。沒有實際觸發過 | 使用者當次要求時才用 |
| `ask` | 執行 `JetReleaseCopy.ps1` 時帶 `-CommitMessageFile` 或 `-Push`。規則寫成 `*JetReleaseCopy.ps1* -C*` 這類，`-C`、`-c`、`-P`、`-p` 開頭的參數各一條，所以參數寫成縮寫或小寫也算 | 沒有明確指令時不執行，發布副本的提交與推送也一樣 |

規則依 `deny`、`ask`、`allow` 的順序比對，先比對到的決定結果，所以 `deny` 壓過 `allow`。`ask` 不是永久封鎖，只是強制在執行前問過人。
`git add --update` 是 `-u` 的完整寫法，2026-10-16 起兩個平台都直接封鎖。

規則裡的 `*` 可以放在開頭、中間或結尾，代表任何文字，包括空白。所以 `git * commit *` 比對得到 `git -C <路徑> commit -m <訊息>`。
結尾是空白加 `*` 的規則，只有在這個 `*` 是規則裡唯一的萬用字元時，才比對得到後面沒有參數的命令。
所以 `git push *` 比對得到 `git push`，`git * push *` 卻比對不到 `git -C <路徑> push`。
git 後面先接全域選項的每一條規則因此各多寫一條結尾不帶 `*` 的寫法，例如 `git * push`、`git * add -A` 與 `git * stash --all`。
這樣 `git -C <路徑> push` 會先問，`git -C <路徑> add -A` 會直接擋下。
規則比對的是整段命令文字。照這一點推斷，提交訊息裡剛好有「 add -A 」這類字時，整個 `git commit` 命令也會被擋下，這時改寫訊息。這一點沒有實際試過。

官方說明寫 PowerShell 規則比對時不分大小寫。Bash 規則照寫法比對，說明沒有提到大小寫，
所以用 Bash 執行同步工具時，腳本名稱照 `JetReleaseCopy.ps1` 的大小寫寫。

編輯 `docs/history/**` 原本也列在 `ask`。2026-12-03 使用者把它刪掉，原話是：「這期間發生有許多額外需要由我確認允許的選項，
請你優化 "自動模式" 的策略，讓 docs/history 不需要我額外手動允許你也能自動繼續處理工作」。
Agent 依規定要在 `docs/history/test-change-records.md` 補紀錄，也要把結束的計畫移進 `docs/history/`，每次都等人按允許，
使用者不在時整個工作就停住。歷史文件仍是引用的原文來源，改寫已有內容時照 `AGENTS.md`「事實保真」的規定。

這一層只擋 Claude Code 自己發出的命令與內建工具。Edit 的路徑規則擋 Claude 的檔案工具，也擋 Claude Code 看得懂的 shell 命令裡的
重新導向目標，以及 `sed`、`tee` 這類它認得的檔案命令。Python 或 Node 腳本這類子程序自行開檔，不受這一層影響。
私人目錄的讀取不攔截，由 `AGENTS.md` 的「可讀不可寫、不送出」約束
（使用者 2026-10-02 裁定改為常設的本機唯讀授權）。被 Git 忽略的 `.claude/settings.local.json` 可另加 allow，屬於個人設定。

`.claude/settings.json` 另把 `attribution` 的 `commit` 與 `pr` 設成空字串，Claude Code 就不在提交訊息與 PR 內文自動加上署名，
對應 `AGENTS.md` 的「不加 `Co-Authored-By`、`Generated with` 等 AI 署名」（裁定 2026-11-26-17）。
`attribution.sessionUrl` 設成 `false`，從其他裝置接續的工作階段才不會在提交訊息加上工作階段的連結。`language` 固定用繁體中文回覆，交辦子代理時仍要寫明。
Codex 的設定說明查不到署名設定；Copilot coding agent 的提交作者是 Copilot，說明沒寫能不能關掉。這兩個平台仍只靠 `AGENTS.md`。
依據：[Claude Code settings](https://code.claude.com/docs/en/settings-reference)。萬用字元與大小寫的比對方式，以及 Edit 規則涵蓋的範圍，
依據 2026-12-08 查閱的 [Claude Code permissions](https://code.claude.com/docs/en/permissions)。

### Codex

`.codex/rules/jet.rules` 用 `prefix_rule` 對應上表的命令部分。`forbidden` 對應 Claude 的 `deny`，`prompt` 對應 `ask`；
同一命令命中多條規則時，Codex 採用最嚴格的決定。

| 決定 | 涵蓋範圍 |
|:---|:---|
| `forbidden` | `git add -A`、`--all`、`-u`、`--update` 或 `.`，`git write-tree`，`git stash --all` 或 `-a`，直接 `dotnet test` |
| `prompt` | `git commit`、`push`、`remote`、`reset`、`checkout`、`restore`、`clean`、`stash`、`add` |
| `prompt` | git 後面先接 `-C`、`-c`、`--git-dir` 或 `--work-tree` 的命令，不論後面是哪個子命令，連唯讀的 `git -C <路徑> status` 也算 |
| `prompt` | 用 `pwsh`、`powershell` 或加上 `.exe` 的寫法，以 `-File`、`-NoProfile -File` 或 `-NoProfile -NonInteractive -File` 執行 `JetReleaseCopy.ps1`，以及直接執行這個腳本，不論帶哪些參數 |

`prefix_rule` 只比對命令開頭，看不到全域選項後面的子命令，也分不出同步工具後面有沒有 `-CommitMessageFile` 或 `-Push`，
所以這兩類命令一律先問，執行同步工具時帶 `-SkipTests` 也一樣。Claude 直接擋下的 `git -C <路徑> add -A` 這類寫法，在 Codex 是先問。
`--git-dir=<路徑>` 這種把值和選項寫在同一個詞裡的寫法，規則比對不到。
同步工具的路徑只認 `tools/harness/release-copy/JetReleaseCopy.ps1`、開頭加 `./` 的寫法，以及這兩種改用反斜線的寫法。

規則只比對命令，不涵蓋讀檔、`apply_patch` 修改檔案、私人資料目錄與兩份 HTML 範本，這幾項在 Codex 只靠 `AGENTS.md`
與架構測試。官方說明只拆解部分 shell 包裝；不推論任意 `pwsh -Command` 都會拆解。
檢查命令可用 `codex execpolicy check --rules .codex/rules/jet.rules -- <命令>`，這只檢查規則判斷，不執行該命令。
依據：[Codex rules](https://learn.chatgpt.com/docs/agent-configuration/rules)。

### VS Code 的 Local 與 Copilot

不新增儲存庫層的攔截，安全底線是 `AGENTS.md`、`.github/copilot-instructions.md` 的安全摘要和 VS Code 自己的工具核准。
`chat.useClaudeHooks` 維持預設的關閉：開啟後 VS Code 會讀 `.claude/settings.json` 的 hooks，但忽略 matcher，
每個事件的全部命令都會執行，例如只該在編輯後出聲的 `managed-doc-notice.ps1` 會在每次使用工具後都執行。
JET 也沒有 VS Code 原生的 `.github/hooks/`。

## 共用 hook

| 腳本 | Claude | Codex | 現行作用 |
|:---|:---|:---|:---|
| `session-context.ps1` | SessionStart | SessionStart，matcher 只含 `startup` 與 `resume` | 讀 Git 狀態及近期收據，注入開場脈絡 |
| `managed-doc-notice.ps1` | PostToolUse，僅 Edit 與 Write | 未註冊 | 改受管文件後用一行字提醒 Documentation 與重讀 |
| `verification-debt.ps1` | Stop | Stop | 核對版本、驗證範圍與開始時間，提醒需要確認的結果與測試斷言變動 |
| `hook-common.ps1` | 由上述腳本載入 | 由上述腳本載入 | 解析輸入、尋找根目錄與輸出脈絡 |

Codex 的 SessionStart 只在新開與恢復 session 時執行，壓縮上下文之後不會重新注入；需要時改執行
`pwsh -NoProfile -File tools/verify.ps1 -Command Context`。VS Code 的 Local 與 Copilot 沒有這個 hook，接手時同樣用 `Context`。
`managed-doc-notice.ps1` 只讀 Claude Edit 與 Write 的 `file_path`，Codex 改檔的輸入格式不同，所以不註冊。用 shell 或 Python 腳本改文件時也不會觸發，仍要自己執行 `Documentation`。

兩個平台的開場與收尾都查最近 120 個執行目錄，依 `tools/harness/JetHarness.Evidence.ps1` 判斷單項診斷。
開場依組態、情境和變異測試範圍分列結果。`Focused` 先取各篩選條件最近的結果，再依狀態列出數量，保留不同條件的失敗。
查不到工作樹狀態時會說明。查不到的驗證結果也不能當成已通過。
收尾按改動範圍查看在目前 HEAD 結束的最近一次相符結果。開始時版本不同或不明、檔案在驗證開始後才改動、
檔案已刪除或最近一次失敗時，都會保留提醒。`ReleaseCandidate` 只檢查獨立快照，不能抵銷工作樹的提醒。
時間比較無法證明涵蓋範圍。Agent 仍須按實際差異選擇驗證，並說明未執行項目。

共用腳本不讀私人案件。Stop 只輸出 `systemMessage`，不阻止結束（使用者 2026-10-02 裁定）。
`Contract -ContractScenario Context` 用合成資料測試開場與收尾，另核對目前格式的事件、執行命令、禁令和子代理預設值。
`Documentation` 檢查兩個匯入行與 Copilot 連結。`tools/tests/verify-contract.tests.ps1` 另外核對兩個平台的註冊、
Codex 的命令禁令及 `jet-converge` 的明示呼叫設定。這些檢查無法確認使用者的工具實際載入了哪些設定。

`hook-common.ps1` 固定用 UTF-8 讀取輸入。繁體中文 Windows 的主控台預設用 Big5，沿用主控台的編碼會讓含中文的 JSON 解析失敗，提醒就不會出現。
`hook-common.ps1` 依序從 `CLAUDE_PROJECT_DIR`、輸入的 `cwd` 與程序工作目錄找 Git 根目錄，確認有 `tools/verify.ps1`。
注入脈絡使用 `hookSpecificOutput.additionalContext`。Codex 註冊命令另用 `git rev-parse --show-toplevel` 找腳本。
來源是上述四份腳本、兩個平台的設定，以及 [Claude hooks](https://code.claude.com/docs/en/hooks) 與 [Codex hooks](https://learn.chatgpt.com/docs/hooks)。

## 前端設計與瀏覽器相容性

各工具依 [`frontend-design-mode.md`](frontend-design-mode.md) 選合成預覽或正式後端的瀏覽器主機。
Codex 桌面版有內建瀏覽器，Codex CLI 與 IDE 擴充套件沒有；Claude Desktop 的 Code 本機 session 使用 `.claude/launch.json` 的 Preview。
雲端 session 不因此取得這台 Windows 的 repo、localhost 或桌面能力。

| 連接埠 | 用途 |
|:---|:---|
| 4243 | 固定素材的合成預覽 |
| 4244 | 使用者在 Codex 檢查畫面的主機，由 Codex 用命令啟動。Claude 不連線、不重啟也不清除，任何 Agent 清除或重建它的案件前先問使用者 |
| 4245 | 使用者操作的瀏覽器主機 |
| 4246 | Agent 無頭檢查用的瀏覽器主機 |

`.claude/launch.json` 列 4243、4245、4246，以及預覽架構圖表用的 4248。不列 4244，避免在 Claude 誤開 Codex 用的主機（裁定 2026-12-22-16）。
啟動設定名稱保留 Claude，只是既有名稱，不是操作權限。Preview 預設開 `localhost`，JET 預覽只接受 `127.0.0.1` 的主機標頭，
所以每個設定的 `port`、`url` 與 `env.PORT` 一致，並以 `autoPort: false` 避免暗中換埠。服務占用先確認來源，不關閉不明程序。
依據：[OpenAI Browser](https://learn.chatgpt.com/docs/browser)、[Claude Desktop Preview](https://code.claude.com/docs/en/desktop#configure-preview-servers)。

Claude Design 可另作視覺方案；既有研究入口保留為 [Design 入門](https://support.claude.com/en/articles/14604416-get-started-with-claude-design)
與 [原型及 UX 交接](https://academy.claude.com/tutorials/using-claude-design-for-prototypes-and-ux)。本次沒有重新查核帳號權限、上傳或測試交接。
採用下載內容前仍要對照正式前端、契約與使用者裁定；不把設計包變成第二份產品。

## 本機 memory

Codex 與 Claude 的本機 memory 可協助找回舊 session，但不是 JET 的事實來源；規則、目前計畫、裁定與延後事項仍寫在
`AGENTS.md`、現行文件和測試。不手工編輯 Codex 生成的 memory 來代替專案文件，也不把私人案件內容放進 memory。
使用者的標準只記在某個工具的 memory 時，其他工具讀不到，要寫回儲存庫。收斂方式見 [`convergence-and-memory.md`](convergence-and-memory.md)。

## 如何確認實際生效

- VS Code：先確認所選 harness，再用 Chat: Open Customizations、References 與 Developer: Open Agent Debug Logs 核對實際載入。
- Claude Code：檢查記憶與技能清單是否包含專案入口，並看 session 開場是否出現 SessionStart hook 注入的「JET 儲存庫現況」。
- Codex：直接詢問 Codex 目前載入哪些指示，或依官方說明開啟記錄後查看 session 紀錄；hook 狀態用 `/hooks` 查看。
  `codex debug prompt-input` 曾於 2026-09-30 用於本機診斷，官方頁面沒有列出，不保證所有版本都有。
- Gemini CLI：`/memory show` 顯示目前合併後的情境內容，`/memory reload` 重新讀取各層的 `GEMINI.md`。
- Antigravity：怎麼查看已載入的規則，這次在官方說明沒有查到，待確認。

只看到檔案存在不足以證明載入。沒有 hook 或缺少診斷工具時，可執行唯讀的 `tools/verify.ps1 -Command Context`，
再讀本次任務相關的現行來源。它提供導覽，不是開工門檻，也不取代必要的實際 Git 查詢。

## 換模型或上下文壓縮後如何續接

正式驗證、判定與清理見 [`harness.md`](harness.md) 和 [`tools/README.md`](../../tools/README.md)。
跨 session 的範圍、裁定與下一動作依 [`development-workflow.md`](development-workflow.md) 和 [`convergence-and-memory.md`](convergence-and-memory.md)。
只讀與任務有關的資料，不因壓縮上下文就重跑已通過且未受影響的測試或結束尚未完成的工作。

## 不由儲存庫檔案保證的事情

- 使用者層或組織層指示可能有更高優先順序；遇到衝突要回報，不能假裝 repo 規則已生效。
- repo 文件不能技術上阻止外部 Agent 執行 Git 或上傳資料。實際權限、sandbox 與人工審閱仍然必要。
- Agent 是否使用某個模型、能否上網或有沒有子 Agent，不是產品執行條件，也不寫進 JET 的 runtime 設定。
  指派子代理時要指定的模型是開發時的做法，寫在 `AGENTS.md` 的「誰決定什麼」（裁定 2026-12-16-01、2026-12-23-17）。
  工具選不到這個模型時，在回報裡寫明實際用了哪個模型，見 [`development-workflow.md`](development-workflow.md) 的「子代理與分工」（裁定 2026-12-08-34）。

## 依據

下列官方資料於 2026-10-16 查核：[Codex 指示載入](https://learn.chatgpt.com/docs/agent-configuration/agents-md)、
[Codex 設定層](https://learn.chatgpt.com/docs/config-file/config-basic)、[Codex hooks](https://learn.chatgpt.com/docs/hooks)、
[Claude 記憶與 AGENTS.md](https://code.claude.com/docs/en/memory)、[VS Code 指示](https://code.visualstudio.com/docs/agent-customization/custom-instructions)、
[VS Code harness](https://code.visualstudio.com/docs/agents/run/agent-harnesses)、[VS Code hooks](https://code.visualstudio.com/docs/agent-customization/hooks)。
Copilot 各介面的[指示檔支援矩陣](https://docs.github.com/en/copilot/reference/custom-instructions-support)於 2026-09-18 查核。
平台支援改變時，只更新本文件與各平台的轉換設定，不複製一套新的 JET 規則。
