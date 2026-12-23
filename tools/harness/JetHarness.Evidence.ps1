using namespace System.IO

# 驗證入口、Context 與共用 hook 都用這個判斷。舊收據的 partial 可能只標記單一 Gui 情境。
function Test-JetPartialRun {
    param([Collections.IDictionary] $Receipt)

    return [bool]$Receipt['partial'] -or $Receipt['command'] -ceq 'Focused' -or
        -not [string]::IsNullOrWhiteSpace($Receipt['filter']) -or
        -not [string]::IsNullOrWhiteSpace($Receipt['guiScenario']) -or
        ($Receipt['command'] -ceq 'Contract' -and $Receipt['contractScenario'] -cne 'Normal')
}

function Get-JetMutationScopeName {
    param([Collections.IDictionary] $Receipt)

    if ($Receipt['command'] -cne 'Mutation') { return $null }
    $name = $Receipt['mutationScope'] ?? $Receipt['mutation']?['scope']?['name']
    if ($name -cmatch '^[A-Za-z][A-Za-z0-9]{0,63}$') { return [string]$name }
    return $null
}

function Get-JetRunSelectionKey {
    param([Collections.IDictionary] $Receipt)

    # 識別用的篩選值只留在比對鍵內。開場摘要另依狀態彙整，避免列出所有測試名稱。
    return ConvertTo-Json -Compress -InputObject @(
        $Receipt['command'], $Receipt['configuration'], $Receipt['filter'],
        $Receipt['contractScenario'], $Receipt['guiScenario'], (Get-JetMutationScopeName $Receipt)
    )
}

function Get-JetRecentReceipts {
    param([string] $Root)

    $runs = $Root
    foreach ($dirName in 'artifacts','harness','runs') {
        $runs = Join-Path $runs $dirName
        $folder = Get-Item -LiteralPath $runs -ErrorAction SilentlyContinue
        if ($null -eq $folder -or ($folder.Attributes -band [IO.FileAttributes]::ReparsePoint)) { return }
    }
    $recent = Get-ChildItem -LiteralPath $runs -Directory -Attributes !ReparsePoint |
        Where-Object { $_.Name -cmatch '^\d{8}-\d{9}-[a-f0-9]{32}$' } |
        Sort-Object Name -Descending | Select-Object -First 120
    foreach ($dir in $recent) {
        try {
            $file = Get-Item -LiteralPath (Join-Path $dir.FullName 'receipt.json')
            if ($file.Attributes -band [IO.FileAttributes]::ReparsePoint -or $file.Length -gt 2MB) { continue }
            $receipt = Get-Content -LiteralPath $file.FullName -Raw -Encoding utf8 | ConvertFrom-Json -AsHashtable -Depth 30
            if ($receipt -is [Collections.IDictionary]) { $receipt }
        } catch { continue }
    }
}

# 由 Context 和收尾腳本共用。只指出需要人再核對的命令，不能證明測試涵蓋了改動。
function Get-JetChecksToReview {
    param([string] $Root, [string[]] $Changed, [string] $Head)
    $policyPath = Join-Path $root 'tools/harness/documentation-check.json'
    $areas = @{}
    try {
        $policy = Get-Content -LiteralPath $policyPath -Raw -Encoding utf8 -ErrorAction Stop | ConvertFrom-Json -ErrorAction Stop
        if ($policy.files -isnot [array] -or $policy.files.Count -eq 0) { throw 'Missing document list.' }
        $managedDocs = $policy.files
    } catch {
        $managedDocs = @()
        $areas['Documentation'] = [datetime]::MaxValue
    }

    # 只提醒各範圍對應的檢查。Contract Normal 只測基本執行，交接相關的腳本另有 Context 情境。
    $contextCheck = 'Contract -ContractScenario Context'
    foreach ($path in $changed) {
        if ($managedDocs -contains $path) { $check = 'Documentation' }
        elseif ($path -in @('.agents/hooks/session-context.ps1', '.agents/hooks/verification-debt.ps1', '.agents/hooks/hook-common.ps1', '.agents/hooks/managed-doc-notice.ps1',
                        'tools/harness/JetContext.ps1', 'tools/harness/JetHarness.Evidence.ps1', 'tools/harness/JetHarness.Team.ps1',
                        'tools/tests/context-contract.tests.ps1', 'tools/tests/agent-settings.tests.ps1',
                        '.codex/config.toml', '.codex/hooks.json', '.codex/rules/jet.rules', '.claude/settings.json')) { $check = $contextCheck }
        elseif ($path -in @('tools/harness/JetDocumentationCheck.ps1', 'tools/harness/documentation-check.json')) { $check = 'Documentation' }
        elseif ($path.StartsWith('src/') -or $path.StartsWith('tools/harness/development-repository-tests/')) { $check = 'Public' }
        elseif ($path.StartsWith('tools/')) { $check = 'Contract' }
        else { continue }
        $file = $null
        if ($path -notmatch '(^|/)\.\.(/|$)|:|^[/\\]') {
            $file = Get-Item -LiteralPath (Join-Path $root $path) -ErrorAction SilentlyContinue
        }
        # 刪除或無法辨認的檔案沒有可信的修改時間，保留提醒。
        $stamp = if ($file -is [IO.FileInfo]) { $file.LastWriteTimeUtc } else { [datetime]::MaxValue }
        if (-not $areas.ContainsKey($check) -or $stamp -gt $areas[$check]) { $areas[$check] = $stamp }
    }

    $latest = @{}
    if ($areas.Count -gt 0 -and $head) {
        foreach ($receipt in Get-JetRecentReceipts $root) {
            if ($receipt['repository']?['head'] -cne $head) { continue }
            $command = $receipt['command']
            if ($command -ceq 'Contract' -and $receipt['contractScenario'] -ceq 'Context') {
                $check = $contextCheck
            } elseif ((Test-JetPartialRun $receipt) -or $command -ceq 'ReleaseCandidate') {
                # 候選版只驗證獨立快照，無法證明目前未提交的檔案也經過檢查。
                continue
            } else {
                $check = $command
            }
            if ($check -and $areas.ContainsKey($check) -and -not $latest.ContainsKey($check)) {
                $latest[$check] = $receipt
                if ($latest.Count -eq $areas.Count) { break }
            }
        }
    }
    foreach ($check in $areas.Keys) {
        $run = $latest[$check]
        if (-not $run -or $run['status'] -cne 'passed' -or $run['repository']?['startHead'] -cne $head -or
            $run['startedUtc'] -isnot [datetime] -or
            $run['startedUtc'].ToUniversalTime() -le $areas[$check]) {
            $check
        }
    }
}
