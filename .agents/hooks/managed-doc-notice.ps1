#requires -Version 7.4

<#
.SYNOPSIS
    PostToolUse hook：改到受管文件時，提醒還沒完成的文件收尾步驟。

.DESCRIPTION
    `AGENTS.md` 與 `docs/README.md` 要求修改現行文件後執行 `tools/verify.ps1 -Command Documentation`，
    再把改動的段落完整讀一次。自動檢查只擋缺漏與已確認錯誤的現況，取代不了人工閱讀。

    這個 hook 只在被編輯的檔案列在 `tools/harness/documentation-check.json` 時才出聲，其他檔案完全安靜。
    它只提醒，不阻擋；判斷仍由人與 agent 負責。目前只有 Claude Code 註冊，因為它依賴 Claude 的
    `Edit` 與 `Write` 工具輸入中的 `tool_input.file_path`。
#>

. (Join-Path $PSScriptRoot 'hook-common.ps1')

try {
    $payload = Read-JetHookPayload
    if ($null -eq $payload) { exit 0 }

    $root = Resolve-JetHookRoot -Payload $payload
    if ($null -eq $root) { exit 0 }

    $toolInput = Get-JetPayloadValue -Payload $payload -Name 'tool_input'
    $filePath = [string](Get-JetPayloadValue -Payload $toolInput -Name 'file_path')
    if ([string]::IsNullOrWhiteSpace($filePath)) { exit 0 }

    $rootFull = $root.TrimEnd('\', '/')
    try {
        $fileFull = (Resolve-Path -LiteralPath $filePath -ErrorAction Stop).Path
    } catch { exit 0 }

    if (-not $fileFull.StartsWith($rootFull, [StringComparison]::OrdinalIgnoreCase)) { exit 0 }
    $relative = $fileFull.Substring($rootFull.Length).TrimStart('\', '/').Replace('\', '/')

    $policyPath = Join-Path $root 'tools/harness/documentation-check.json'
    if (-not (Test-Path -LiteralPath $policyPath -PathType Leaf)) { exit 0 }
    $policy = Get-Content -LiteralPath $policyPath -Raw -Encoding utf8 | ConvertFrom-Json
    $managed = @($policy.files)

    if ($managed -notcontains $relative) { exit 0 }

    $context = "``$relative`` 是受管文件，收尾前執行一次 ``tools/verify.ps1 -Command Documentation``，並把改動的段落讀過一次。"

    Write-JetHookContext -EventName 'PostToolUse' -Context $context
    exit 0
}
catch {
    exit 0
}
