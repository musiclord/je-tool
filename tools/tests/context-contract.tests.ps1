#requires -Version 7.4
[CmdletBinding()]
param([string] $RepositoryRoot = ([IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../..'))))

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$module = Import-Module (Join-Path $RepositoryRoot 'tools/harness/JetHarness.psm1') -Force -PassThru
$fixture = Join-Path $RepositoryRoot ('artifacts/harness/context-tests/' + [Guid]::NewGuid().ToString('N'))
$count = 0
function Check([bool] $Condition, [string] $Message) {
    $script:count++
    if (-not $Condition) { throw $Message }
}
function Put([string] $Relative, [string] $Value) {
    $path = Join-Path $fixture $Relative
    [void][IO.Directory]::CreateDirectory((Split-Path -Parent $path))
    [IO.File]::WriteAllText($path, $Value, [Text.UTF8Encoding]::new($false))
}
function Context {
    param([string] $TeamJson = '')
    & $module { param($root, $contextScript, $team); . $contextScript; Get-JetContext -RepositoryRoot $root -TeamJson $team } `
        $fixture (Join-Path $RepositoryRoot 'tools/harness/JetContext.ps1') $TeamJson
}
try {
    & $module {
        $script:contextGitMissing = $false
        $script:contextStatusReadOnly = $false
        $script:extraChanges = @()
        function script:Invoke-JetGitLines {
            param([string] $RepositoryRoot, [string[]] $Arguments)
            if ($script:contextGitMissing) { throw 'simulated missing git' }
            $operation = $Arguments[0]
            if ($operation -ceq '--no-optional-locks') {
                $script:contextStatusReadOnly = $true
                $script:contextStatusArguments = $Arguments
                $operation = $Arguments[1]
            }
            $lines = switch ($operation) {
                'branch' { 'main' }
                'rev-parse' { 'synthetic-head' }
                'status' { ' M src/JET/JET/Example.cs'; 'M  docs/guide.md'; $script:extraChanges }
                'ls-files' { 'tools/harness/NewExample.ps1' }
            }
            [pscustomobject]@{ ExitCode = 0; Lines = @($lines) }
        }
    }
    $active = "## 目前大型計畫`n[現行](specs/current.md)`n## 歷史`n[舊版](specs/old.md)"
    Put 'docs/development-status.md' $active
    Put 'docs/specs/current.md' "# 計畫`n<!-- jet-context:start -->`n現行：固定 6 位，繼續 AST 修正。`n<!-- jet-context:end -->`n## 歷史`n舊提案：動態尾零。"
    Put 'data/test-case/sentinel.txt' 'SYNTHETIC_PRIVATE_CONTENT_MUST_NOT_APPEAR'
    Put 'docs/rulings.md' (@(
            '# 裁定總表', '', '## 怎麼讀', '', '| 欄位 | 寫什麼 |', '|:---|:---|', '| 編號 | 日期加序號 |', '',
            '## 案件與匯入', '', '| 編號 | 裁定 | 原話 | 原文出處 | 落實位置 |', '|:---|:---|:---|:---|:---|',
            '| 2026-01-01-01 | 合成裁定一 | 原話 | 計畫 | docs/a.md |',
            '| 2026-01-01-02 | 合成裁定二。待使用者確認 | 只有摘要：原話 \| 含直線 | 計畫 |  |', '',
            '## 已被取代的裁定', '', '| 編號 | 原本的裁定 | 由哪一則取代 | 原文出處 |', '|:---|:---|:---|:---|',
            '| 2025-12-01-01 | 舊裁定 | 2026-01-01-01 | 計畫 |', '',
            '## Agent 定的做法', '', '| 編號 | 做法 | 來源 | 使用者看過的經過 | 落實位置 |', '|:---|:---|:---|:---|:---|',
            '|  | 合成做法 | 計畫 | 看過 |  |', '') -join "`n")
    Put 'docs/glossary.md' (@(
            '# 名詞表', '', '## 資料集', '', '| 概念 | 意思 | 畫面與報告 | 各層現在的名稱 | 確認的改法 | 依據 |', '|:---|:---|:---|:---|:---|:---|',
            '| 甲 | 意思 | 甲 | 程式：A | 照舊 | 確認頁 |', '| 乙 | 意思 | 乙 | 程式：B | 待使用者確認：另取名稱 | 確認頁 |', '',
            '## 資料庫表名', '', '| 現在的表名 | 確認的表名 | 概念 |', '|:---|:---|:---|', '| a | 待使用者確認 | 甲 |', '') -join "`n")
    $before =@(Get-ChildItem $fixture -Recurse -File | ForEach-Object { (Get-FileHash $_.FullName).Hash }) -join ','
    $result = Context
    $after = @(Get-ChildItem $fixture -Recurse -File | ForEach-Object { (Get-FileHash $_.FullName).Hash }) -join ','
    Check ($result.status -ceq 'observed' -and $result.readOnly) 'Context is observation, never a test pass.'
    Check ($result.plan.path -ceq 'docs/specs/current.md') 'Use the active section, not history links.'
    Check ($result.plan.text.Contains('固定 6 位') -and -not $result.plan.text.Contains('動態尾零')) 'The brief must exclude superseded history.'
    Check ($result.plan['source'] -ceq 'marked') 'A handoff must distinguish a selected brief from a fallback excerpt.'
    Check ($result.workspace.counts.product -eq 1 -and $result.workspace.counts.harness -eq 1 -and $result.workspace.counts.docs -eq 1) 'Include untracked tools and distinguish changed areas.'
    Check ($before -ceq $after -and -not (Test-Path (Join-Path $fixture 'artifacts'))) 'Observation must not write receipts or change sources.'
    Check (& $module { $script:contextStatusReadOnly }) 'Git status must disable optional index refresh writes.'
    Check ($result['checksToReview'] -contains 'Public' -and $result['checksToReview'] -contains 'Contract') 'Every host must see the changes requiring a check.'
    Check ($null -eq $result['team']) 'Ordinary Context needs no assignment record.'
    Check (-not (($result | ConvertTo-Json -Depth 15).Contains('SYNTHETIC_PRIVATE_CONTENT'))) 'Do not read private fixtures.'
    $rulings = $result.references.rulings
    Check ($rulings.path -ceq 'docs/rulings.md' -and $rulings.rulings -eq 2 -and $rulings.pendingConfirmation -eq 1 -and
        $rulings.superseded -eq 1 -and $rulings.agentPractices -eq 1) 'Count rulings by table, including the ones still waiting for the user.'
    Check ($result.references.glossary.concepts -eq 2 -and $result.references.glossary.pendingConfirmation -eq 1) 'Count glossary concepts, not the table of database names.'
    Check ($result.notices.Count -eq 0 -and $result.navigation -ccontains 'docs/rulings.md' -and $result.navigation -ccontains 'docs/glossary.md') 'Point to the rulings and the glossary without raising notices.'

    Put 'docs/specs/current.md' "# 計畫`n## 當前工作`n新的決定`n## 歷史`n舊決定"
    $result = Context
    Check ($result.plan.text -ceq '新的決定') 'An unmarked plan remains usable without a formatting gate or cache.'
    Check ($result.plan['source'] -ceq 'excerpt' -and $result.notices.Count -gt 0) 'Do not present the first section as the current handoff.'
    Put 'docs/specs/current.md' ('# Plan' + "`n" + ('x' * 7100))
    $result = Context
    Check ($result.plan.truncated -and $result.plan.text.Length -eq 7000) 'Bound large excerpts and disclose truncation.'

    Put 'docs/development-status.md' "## 目前大型計畫`n[一](specs/current.md) [二](specs/other.md)"
    $result = Context
    Check ($null -eq $result.plan -and $result.notices.Count -gt 0 -and $result.workspace.available) 'Ambiguity must not choose a plan silently or stop other observations.'
    Put 'docs/development-status.md' "## 目前大型計畫`n[來源](specs/../../data/test-case/sentinel.md)"
    Put 'data/test-case/sentinel.md' 'SYNTHETIC_PRIVATE_CONTENT_MUST_NOT_APPEAR'
    $result = Context
    Check ($null -eq $result.plan -and -not (($result | ConvertTo-Json -Depth 15).Contains('SYNTHETIC_PRIVATE_CONTENT'))) 'A plan link must not expand reads into case data.'

    Put 'docs/development-status.md' $active
    $prefix = 'artifacts/harness/runs/'
    $failure = '20260918-020000000-11111111111111111111111111111111'
    $pass = '20260918-010000000-22222222222222222222222222222222'
    Put ($prefix + $failure + '/receipt.json') '{"command":"Focused","status":"failed","configuration":"Debug","filter":"ExampleTests","partial":false,"repository":{"head":"synthetic-head"},"completedUtc":"2026-09-18T02:00:00Z","raw":"SYNTHETIC_PRIVATE_CONTENT"}'
    Put ($prefix + $pass + '/receipt.json') '{"command":"Public","status":"passed","configuration":"Debug","filter":null,"partial":false,"repository":{"head":"synthetic-head"},"completedUtc":"2026-09-18T01:00:00Z"}'
    Put ($prefix + '20260918-030000000-33333333333333333333333333333333/receipt.json') '{broken'
    $result = Context
    Check ($result.recentEvidence.Count -eq 2 -and $result.recentEvidence[0].status -ceq 'failed') 'Keep the latest failure alongside earlier passes, skipping only unreadable receipts.'
    Check ($result.recentEvidence[1].appliesToCurrentTree -ceq 'not_verified') 'A matching HEAD must not certify a dirty tree.'
    Check (-not (($result | ConvertTo-Json -Depth 15).Contains('SYNTHETIC_PRIVATE_CONTENT'))) 'Receipt raw content must not escape into the brief.'

    & $module { $script:contextGitMissing = $true }
    $result = Context
    Check (-not $result.workspace.available -and $null -ne $result.plan -and $result.recentEvidence.Count -eq 2) 'Missing Git must not block plan and evidence retrieval.'
    Put 'docs/development-status.md' 'No active project section.'
    $result = Context
    Check ($result.status -ceq 'observed' -and $result.availableChecks -contains 'Focused') 'Missing context remains an observation, not a failed development gate.'
    & $module { function script:Read-JetRegistry { throw 'simulated unavailable registry' } }
    $result = Context
    Check ($result.status -ceq 'observed' -and $result.availableChecks.Count -eq 0 -and $result.recentEvidence.Count -eq 2) 'A broken test registry should not hide the remaining context.'

    # Repeated documentation runs must not crowd out the latest product failure.
    # Keep different test selections separate, and never replace a failure with an older pass.
    Put ($prefix + '20260918-040000000-44444444444444444444444444444444/receipt.json') '{"command":"Public","status":"failed","configuration":"Debug","filter":null,"partial":true,"repository":{"head":"synthetic-head"},"completedUtc":"2026-09-18T04:00:00Z"}'
    foreach ($hour in 5..14) {
        $run = '20260918-{0:00}0000000-55555555555555555555555555555555' -f $hour
        Put ($prefix + $run + '/receipt.json') '{"command":"Documentation","status":"passed","configuration":"Debug","filter":null,"partial":false,"repository":{"head":"synthetic-head"},"completedUtc":"2026-09-18T05:00:00Z"}'
    }
    Put ($prefix + '20260918-150000000-66666666666666666666666666666666/receipt.json') '{"command":"Focused","status":"passed","configuration":"Debug","filter":"OtherTests","partial":false,"repository":{"head":"synthetic-head"},"completedUtc":"2026-09-18T15:00:00Z"}'
    $result = Context
    Check (@($result.recentEvidence | Where-Object command -CEQ 'Documentation').Count -eq 1) 'Show only the latest receipt for a repeated selection.'
    $public = @($result.recentEvidence | Where-Object command -CEQ 'Public')
    Check ($public.Count -eq 1 -and $public[0].status -ceq 'failed' -and $public[0].partial) 'Keep the latest partial failure, not the earlier successful Public run.'
    Check (@($result.recentEvidence | Where-Object command -CEQ 'Focused').Count -eq 2) 'Different focused test selections must remain visible.'
    Check ($result.recentEvidence[0].filter -ceq 'OtherTests') 'Summaries retain newest-first ordering.'
    foreach ($case in @(@('17', 'Context'), @('18', 'FrontendMapping'))) {
        $run = '20260918-' + $case[0] + '0000000-77777777777777777777777777777777'
        Put ($prefix + $run + '/receipt.json') ('{"command":"Contract","status":"passed","configuration":"Debug","filter":null,"contractScenario":"' + $case[1] + '","partial":false,"repository":{"head":"synthetic-head"},"completedUtc":"2026-09-18T17:00:00Z"}')
    }
    $result = Context
    $contracts = @($result.recentEvidence | Where-Object command -CEQ 'Contract')
    Check ($contracts.Count -eq 2 -and $contracts[0].contractScenario -ceq 'FrontendMapping' -and $contracts[1].contractScenario -ceq 'Context') 'Different contract scenarios stay identifiable and are not deduplicated together.'
    Check ($contracts[0].partial -and $contracts[1].partial) 'Old single-scenario receipts must count as diagnostics even if partial was false.'
    Check (@($result.recentEvidence | Where-Object { $_.command -ceq 'Focused' -and $_.partial }).Count -eq 2) 'Focused is a diagnostic, including older receipts.'
    foreach ($case in @(@('19','GlProjectionGuard','failed'), @('20','MoneyScaling','passed'))) {
        $run = '20260918-' + $case[0] + '0000000-88888888888888888888888888888888'
        Put ($prefix + $run + '/receipt.json') (@{
            command = 'Mutation'; configuration = 'Release'; status = $case[2]; filter = $null; partial = $false
            mutation = @{ scope = @{ name = $case[1] } }; repository = @{ head = 'synthetic-head' }
            completedUtc = '2026-09-18T' + $case[0] + ':00:00Z'
        } | ConvertTo-Json -Depth 5)
    }
    $mutations = @((Context).recentEvidence | Where-Object command -CEQ 'Mutation')
    Check ($mutations.Count -eq 2 -and $mutations[0].mutationScope -ceq 'MoneyScaling' -and
        $mutations[1].mutationScope -ceq 'GlProjectionGuard' -and $mutations[1].status -ceq 'failed') 'A different mutation scope cannot hide a failure.'

    # Agent adapters affect a handoff even when no product file changed.
    & $module { $script:contextGitMissing = $false }
    $result = Context
    $arguments = & $module { $script:contextStatusArguments }
    Check ($arguments -ccontains 'CLAUDE.md' -and $arguments -ccontains '.claude' -and $arguments -ccontains '.github/copilot-instructions.md') 'Include cross-agent adapters in the observed working tree.'
    Check ($arguments -ccontains '.codex' -and $arguments -ccontains '.agents') 'Include Codex settings and shared agent hooks in the observed working tree.'

    # Run the real hooks against synthetic Git replies, paths and timestamps, without touching the working tree.
    [Console]::OutputEncoding = [Text.UTF8Encoding]::new($false)
    Put 'tools/verify.ps1' ''
    Put 'tools/harness/documentation-check.json' '{"files":["AGENTS.md"]}'
    Put 'hook-fixture.ps1' @'
param($ScriptPath, $SimulateFailure)
$env:CLAUDE_PROJECT_DIR = $PSScriptRoot
function git {
    $global:LASTEXITCODE = 0
    if ($args -contains '--show-toplevel') { return $PSScriptRoot }
    if ($args -contains 'status') {
        if ($SimulateFailure -eq 'yes') { $global:LASTEXITCODE = 1; return }
        return ' M src/example.cs', ' M AGENTS.md', ' M tools/example.ps1', ' M .agents/hooks/session-context.ps1'
    }
    if ($args -contains '@{upstream}') { $global:LASTEXITCODE = 1; return }
    if ($args -contains '--abbrev-ref') { return 'main' }
    if ($args -contains 'rev-parse') { return 'synthetic-head' }
    throw 'Unexpected Git request.'
}
& $ScriptPath
'@
    $OutputEncoding = [Text.UTF8Encoding]::new($false)
    function Invoke-SyntheticHook([string]$Hook, [string]$FailStatus = 'no', [string]$Payload = '{}') {
        $scriptPath = Join-Path $RepositoryRoot ".agents/hooks/$Hook.ps1"
        $output = $Payload | & ([Environment]::ProcessPath) -NoProfile -NonInteractive -File (Join-Path $fixture 'hook-fixture.ps1') $scriptPath $FailStatus
        Check ($LASTEXITCODE -eq 0) 'Hooks are advisory.'
        if ($output) { return (ConvertFrom-Json -InputObject ($output -join '')) }
    }
    function Add-HookRun([int]$Minute, [string]$Command, [string]$Status, [string]$Scenario = '',
        [string]$Head = 'synthetic-head', [string]$StartHead = $Head) {
        $stamp = [datetime]::new(2026,9,18,21,$Minute,0,[DateTimeKind]::Utc)
        $run = $stamp.ToString('yyyyMMdd-HHmmssfff') + '-' + ('9' * 32)
        Put ($prefix + $run + '/receipt.json') (@{
            command = $Command; status = $Status; contractScenario = $Scenario; partial = $false
            repository = @{ head = $Head; startHead = $StartHead }; startedUtc = $stamp; completedUtc = $stamp.AddSeconds(45)
        } | ConvertTo-Json)
    }
    foreach ($path in 'src/example.cs', 'AGENTS.md', 'tools/example.ps1', '.agents/hooks/session-context.ps1') {
        Put $path ''
        [IO.File]::SetLastWriteTimeUtc((Join-Path $fixture $path), [datetime]::new(2026,9,18,21,0,30,[DateTimeKind]::Utc))
    }
    Add-HookRun 0 Public passed
    Add-HookRun 1 Documentation passed
    Add-HookRun 2 Contract passed Normal
    Add-HookRun 3 Contract failed Context
    # 平台用標準輸入傳 UTF-8 的 JSON。主控台預設編碼是 Big5 時，中文也不能讓提醒消失。
    foreach ($text in 'plain', '查', '查核期') {
        $edit = @{ tool_input = @{ file_path = (Join-Path $fixture 'AGENTS.md'); new_string = $text } } | ConvertTo-Json -Compress
        $notice = Invoke-SyntheticHook managed-doc-notice -Payload $edit
        Check ($null -ne $notice -and $notice.hookSpecificOutput.additionalContext.Contains('AGENTS.md')) "The managed document notice must read UTF-8 input: $text"
    }
    $opening = (Invoke-SyntheticHook session-context).hookSpecificOutput.additionalContext
    Check ($opening -match 'Normal' -and $opening -match 'Context.*failed' -and $opening -notmatch 'SYNTHETIC_PRIVATE_CONTENT') 'Show a newer failed diagnostic independently from the default probe.'
    Check ($opening -match 'Focused.*failed' -and $opening -match 'Focused.*passed' -and
        $opening -notmatch 'ExampleTests|OtherTests') 'A different filter cannot erase failures or expose the filter text.'
    $unknown = (Invoke-SyntheticHook session-context yes).hookSpecificOutput.additionalContext
    Check ($unknown -match '無法|未能' -and $unknown -notmatch '乾淨') 'A failed status query cannot mean a clean tree.'
    Add-HookRun 4 Contract failed Normal
    $diagnostic = Invoke-SyntheticHook verification-debt
    Check ($null -ne $diagnostic -and $diagnostic.systemMessage -match 'Context') 'Hook changes require the Context scenario, not just a basic probe.'
    Add-HookRun 5 Contract passed Context
    Add-HookRun 6 ReleaseCandidate passed '' 'other-head'
    $reminder = Invoke-SyntheticHook verification-debt
    Check ($null -ne $reminder -and $reminder.systemMessage -match 'Public' -and $reminder.systemMessage -match 'Contract' -and
        $reminder.systemMessage -notmatch 'Documentation|Context') 'Mid-run edits, stale snapshots and a newer failure are not covered by older passes or a diagnostic.'
    Add-HookRun 7 Public passed
    Add-HookRun 8 Contract passed Normal
    Check ($null -eq (Invoke-SyntheticHook verification-debt)) 'Fresh passes should clear the reminder.'
    Add-HookRun 9 Public passed '' 'synthetic-head' 'previous-head'
    $changedHead = Invoke-SyntheticHook verification-debt
    Check ($null -ne $changedHead -and $changedHead.systemMessage -match 'Public') 'A change of HEAD during verification must keep the reminder.'
    Add-HookRun 10 Public passed
    Remove-Item -LiteralPath (Join-Path $fixture 'src/example.cs')
    Check ((Invoke-SyntheticHook verification-debt).systemMessage -match 'Public') 'A missing file has no reliable edit timestamp.'

    # The 40-path display limit must never hide a changed adapter or a conflicting assignment.
    & $module { $script:extraChanges = @(1..40 | ForEach-Object { " M docs/guide$_.md" }) + ' M .codex/hooks.json' }
    $many = Context
    Check ($many.workspace.truncated -and $many.checksToReview -contains 'Contract -ContractScenario Context') 'Check adapter changes beyond the display window.'
    $existing = (Context '{"phase":"plan","members":[{"id":"hooks","writes":[".codex/hooks.json"]}]}').team
    Check ($existing.findings.Count -gt 0 -and $existing.findings.code -contains 'existing_change') 'Alert the coordinator before assigning an already changed file outside the display window.'
    & $module { $script:extraChanges = @(' M AGENTS.md', ' M "src/With Space.cs"') }
    Put 'tools/harness/documentation-check.json' '{'
    $unknown = Context
    Check ($unknown.checksToReview -contains 'Documentation') 'A broken policy cannot dismiss document checks.'
    Check ($unknown.workspace.paths.path -contains 'src/With Space.cs') 'Match quoted Git paths with assignment paths.'
    Put 'tools/harness/documentation-check.json' '{"files":["AGENTS.md"]}'
    & $module { $script:extraChanges = @() }
    $writer = @{id='backend'; writes=@('src/JET/JET/Example.cs')}
    $reader = @{id='review'; writes=@(); uses=@('src/JET/JET/Example.cs')}
    $group = @{phase='plan'; members=@($writer, $reader)}
    function Check-Team { (Context ($group | ConvertTo-Json -Depth 6 -Compress)).team }
    $pair = Check-Team
    Check ($pair.findings.code -contains 'shared_dependency') 'A consumer of a changing contract must recheck it.'
    $reader.writes = @('SRC\JET\JET\Example.cs')
    Check ((Check-Team).findings.code -contains 'write_conflict') 'Windows path aliases must have one writer.'
    $reader.writes = @()
    $reader.uses = @()
    $group.phase = 'integrate'
    $reader.changed = @('docs/guide.md')
    $reader.result = 'not_run'
    $incomplete = Check-Team
    Check ($incomplete.findings.code -contains 'unassigned_write' -and $incomplete.findings.code -contains 'missing_report') 'Read-only writes and incomplete reports need follow-up.'
    $writer.changed = @('src/JET/JET/Example.cs','tools/harness/NewExample.ps1')
    $writer.result = 'failed'
    $reader.changed = @()
    $gap = Check-Team
    Check ($gap.findings.code -contains 'unassigned_write' -and $gap.findings.code -contains 'failed' -and
        $gap.findings.code -contains 'unreported_change') 'Compare the plan, reports and workspace without attributing other changes.'
    $writer.writes = @('src/JET/JET/Example.cs','tools/harness/NewExample.ps1','docs/guide.md')
    $writer.changed = $writer.writes
    $writer.result = 'passed'
    $reader.result = 'passed'
    $group.phase = 'precommit'
    $group.review = @{by='backend'; diff=$true; plan=$true; results=$true}
    $self = Check-Team
    Check ($self.findings.code -contains 'review_not_independent' -and $self.findings.code -contains 'review_incomplete') 'A writer cannot confirm their own pre-commit review or omit untested scope.'
    $group.review.by = 'review'
    $group.review.notRun = $true
    $complete = Check-Team
    Check ($complete.findings.Count -eq 0 -and $complete.status -ceq 'observed') 'Aligned reports remain observations, never a test pass.'
    $writer.writes = @('../data/test-case/SYNTHETIC_PRIVATE_CONTENT')
    $unsafe = Check-Team
    Check ($unsafe.status -ceq 'invalid' -and ($unsafe | ConvertTo-Json -Depth 6) -notmatch 'SYNTHETIC_PRIVATE_CONTENT') 'Invalid paths must never be read or echoed.'
    Check ((Context '{').team.status -ceq 'invalid') 'Malformed input must not hide ordinary context.'
    Check ((Context '{"phase":"plan","members":[{"id":"a","writes":["src/../private"]}]}').team.status -ceq 'invalid') 'Reject traversal within a permitted root.'
    Check ((Context '{"phase":"plan","members":[{"id":"a","writes":[]},{"id":"A","writes":[]}]}').team.status -ceq 'invalid') 'Identity aliases cannot indicate independence.'
    & $module { $script:contextGitMissing = $true }
    $offline = Context '{"phase":"integrate","members":[{"id":"review","writes":[],"changed":[],"result":"not_run"}]}'
    Check ($null -eq $offline.checksToReview -and $offline.team.findings.code -contains 'workspace_unknown' -and
        $offline.team.findings.code -contains 'not_run') 'A missing workspace or skipped test is not a clean review.'
    & $module { $script:contextGitMissing = $false }
    . (Join-Path $PSScriptRoot 'agent-settings.tests.ps1')
    Invoke-JetAgentSettingsTests $RepositoryRoot

    Remove-Item -LiteralPath (Join-Path $fixture 'docs/glossary.md') -Force
    $result = Context
    Check ($result.status -ceq 'observed' -and $null -eq $result.references.glossary -and $null -ne $result.references.rulings -and
        @($result.notices | Where-Object { $_.Contains('docs/glossary.md') }).Count -eq 1) 'A missing glossary is a notice, not a failed observation.'
    [Console]::Out.WriteLine((@{ status = 'passed'; assertions = $count } | ConvertTo-Json -Compress))
}
finally {
    $expectedParent = [IO.Path]::GetFullPath((Join-Path $RepositoryRoot 'artifacts/harness/context-tests')) + [IO.Path]::DirectorySeparatorChar
    $resolved = [IO.Path]::GetFullPath($fixture)
    if ($resolved.StartsWith($expectedParent, [StringComparison]::OrdinalIgnoreCase) -and (Test-Path -LiteralPath $resolved)) {
        Remove-Item -LiteralPath $resolved -Recurse -Force
    }
}
