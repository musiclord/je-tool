# 安全檢查紀錄

這裡放 `security-audit` agent 的執行紀錄。使用方式見 [skill](../../.agents/skills/security-audit/SKILL.md)，安裝版本見 [來源](../../.agents/skills/security-audit/UPSTREAM.md)。

## 檢查一次改動

例如變更檔案匯出時，先查哪些輸入會影響寫入位置、哪些檔案可能受到影響，再核對原有保護與合成測試。
回報時說明實際查過的程式位置、成立條件、影響和可能推翻結論的證據。只有推測或缺少必要環境時，標成待驗證並寫出還要查什麼。
舊報告涉及的程式已改動時，重新核對受影響的路徑。只查一次改動時，結果直接回覆，不建立稽核目錄。

這個做法參考 [Cloudflare 的安全稽核技能](https://github.com/cloudflare/security-audit-skill)對檢查範圍與證據的區分。
本機仍依上面列出的固定版本執行。只有使用者明確要求完整稽核或相應報告時，才啟動完整流程。

## 完整稽核紀錄

每次完整稽核新增 `run-1/`、`run-2/` 這類目錄，使用下一個未使用的整數，保留先前紀錄。
開始前確認該次目錄已被 Git 忽略，例如執行 `git check-ignore docs/security/run-1/`。

- 先看該次的 `REPORT.md`，需要細節再看 `FINDINGS-DETAIL.md` 與 `NEEDS-VALIDATION.md`。
- JSON、各 agent 的紀錄與其他輸出直接沿用 skill 的格式，一起放在該次目錄。
- 說明用繁體中文，簡單寫出檢查範圍、發現、證據、尚未確認的事項與下一步。
- 內容遵守 [專案規則](../../AGENTS.md)，不記錄真實案件或機敏資料。

`run-*` 目錄已設為 Git 忽略；本說明保留在可納入版本控制的範圍。

SAT 做過限定範圍的原始碼檢視與套件漏洞查詢。這些檢查不是完整稽核，所以不登記為 run 紀錄。
結果寫在 [Technical Document](<../SAT/Technical Document.docx>)：套件與前端元件的弱點查詢在第 5.2 節，應用程式的安全控制在第 10.1 節，
已知限制在第 17 節。技術文件範本 2026-11-23 起從 19 節改成 17 節，這裡的節次照現行範本。

2026-11-10 移除的是送審文件 `Github Security Reports/` 資料夾裡另外整理的 `安全檢查摘要.docx`，
那個資料夾只放 GitHub 掃描產出的報告（裁定 2026-11-10-08）。套件弱點的查詢結果現在存成
`tools/harness/sat-documents/source/security-check.json`，更新套件後重新查詢的步驟見
[`../../tools/harness/sat-documents/README.md`](../../tools/harness/sat-documents/README.md)。

發布副本也有一份同名的 `docs/security/README.md`，用途和這一份不同：它說明技術文件第 5 節與第 10 節的安全佐證，
旁邊附元件清冊 `components.csv` 與安全檢查摘要 `security-check.json`。這三個檔案在
`tools/harness/release-copy/root-files/docs/security/` 維護，由同步工具帶進發布副本。
