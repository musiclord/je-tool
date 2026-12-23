#requires -Version 7.4

<#
.SYNOPSIS
    SessionStart hook：把儲存庫的實際狀態放進新 session 的開場脈絡。

.DESCRIPTION
    `AGENTS.md` 要求接手時直接查 Git，不能只依長期文件判斷 branch、HEAD 與工作樹。這個 hook 把那次
    查詢自動化，並附上最近一次各命令的驗證收據，讓新 session 一開始就知道現況與上一個續接點。

    Claude Code 與 Codex 都註冊同一份腳本，讀的是同一個 `artifacts/harness/runs/`。
    只讀取 Git 中繼資料與收據。不讀取任何私人案件目錄，也不輸出檔案內容。
    任何一步失敗都靜默略過，不讓 hook 影響 session 啟動。
#>

. (Join-Path $PSScriptRoot 'hook-common.ps1')

try {
    $payload = Read-JetHookPayload
    $root = Resolve-JetHookRoot -Payload $payload
    if ($null -eq $root) { exit 0 }

    $lines = [Collections.Generic.List[string]]::new()
    $lines.Add('## JET 儲存庫現況（由 SessionStart hook 於本次 session 實際查得）')
    $lines.Add('')

    # ---- Git 狀態 ----------------------------------------------------------
    $branch = (& git -C $root rev-parse --abbrev-ref HEAD 2>$null)
    $head = (& git -C $root rev-parse --short HEAD 2>$null)
    if ($LASTEXITCODE -ne 0 -or [string]::IsNullOrWhiteSpace($branch)) {
        Write-JetHookContext -EventName 'SessionStart' -Context '無法讀取 Git 狀態，接手前請自行以 git 指令核對 branch、HEAD 與工作樹。'
        exit 0
    }

    $porcelain = @(& git -C $root --no-optional-locks status --porcelain 2>$null)
    $statusKnown = $LASTEXITCODE -eq 0
    $modified = @($porcelain | Where-Object { $_ -notmatch '^\?\?' }).Count
    $untracked = $porcelain.Count - $modified

    $upstream = (& git -C $root rev-parse --abbrev-ref '@{upstream}' 2>$null)
    $sync = '沒有追蹤的遠端分支'
    if ($LASTEXITCODE -eq 0 -and -not [string]::IsNullOrWhiteSpace($upstream)) {
        $counts = (& git -C $root rev-list --left-right --count "$upstream...HEAD" 2>$null)
        if ($LASTEXITCODE -eq 0 -and $counts -match '^(\d+)\s+(\d+)$') {
            $behind = [int]$Matches[1]
            $ahead = [int]$Matches[2]
            $sync = if ($behind -eq 0 -and $ahead -eq 0) { "與 $upstream 同步" }
                    else { "相對 $upstream 領先 $ahead、落後 $behind" }
        }
    }

    $treeState = if (-not $statusKnown) {
        '無法讀取，請另查 git status'
    } elseif ($modified -eq 0 -and $untracked -eq 0) {
        '乾淨'
    } else {
        "$modified 個已追蹤檔案有改動、$untracked 個未追蹤項目"
    }

    $lines.Add("- Branch ``$branch``，HEAD ``$head``，$sync。")
    $lines.Add("- 工作樹：$treeState。")

    # 依實際範圍顯示最新一次結果。篩選文字與原始紀錄不送進開場脈絡。
    . (Join-Path $PSScriptRoot '../../tools/harness/JetHarness.Evidence.ps1')
    $currentHead = (& git -C $root rev-parse HEAD 2>$null)
    $seen = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
    $focused = [ordered]@{}
    $lines.Add('- 最近 120 個執行目錄內各範圍最新的可讀結果。單項診斷只代表該項，同一 HEAD 也不能證明目前的修改已驗證。')
    foreach ($receipt in Get-JetRecentReceipts $root) {
        $command = [string]$receipt['command']
        if ($command -cnotin @('Build','Contract','Documentation','Excel','Focused','Gui','Mutation','Package','Public','ReleaseCandidate','Restore')) { continue }
        $status = [string]$receipt['status']
        if ($status -cnotmatch '^[a-z_]{1,32}$') { continue }
        if (-not $seen.Add((Get-JetRunSelectionKey $receipt))) { continue }
        $label = $command
        if ($command -ceq 'Contract') {
            $scenario = [string]$receipt['contractScenario']
            if ($scenario -cnotmatch '^[A-Za-z0-9_-]{1,64}$') { $scenario = '情境不明' }
            $label = "Contract $scenario"
            if ($scenario -ceq 'Normal') { $label += '（基本檢查）' }
        } elseif ($command -ceq 'Mutation') {
            $label = 'Mutation ' + ((Get-JetMutationScopeName $receipt) ?? '範圍不明')
        } elseif ($command -ceq 'Gui' -and $receipt['guiScenario'] -cmatch '^[A-Za-z0-9_-]{1,100}$') {
            $label += ' ' + $receipt['guiScenario']
        }
        if ($receipt['configuration'] -cmatch '^[A-Za-z0-9_-]{1,32}$') { $label += ' ' + $receipt['configuration'] }
        if (Test-JetPartialRun $receipt) { $label += '（單項診斷）' }
        $when = '時間不明'
        if ($receipt['completedUtc'] -is [datetime]) { $when = $receipt.completedUtc.ToUniversalTime().ToString('yyyy-MM-dd') }
        $runHead = $receipt['repository']?['head']
        $startHead = $receipt['repository']?['startHead']
        $match = if (-not $runHead -or -not $currentHead) { 'HEAD 不明' }
            elseif ($startHead -and $startHead -cne $runHead) { '執行時 HEAD 變動' }
            elseif ($runHead -cne $currentHead) { '不同 HEAD' }
            elseif (-not $startHead) { '開始時 HEAD 不明' }
            else { '同一 HEAD' }
        if ($command -ceq 'Focused') {
            $group = "$label : $status（$match）"
            $focused[$group] = 1 + [int]$focused[$group]
        } else {
            $lines.Add("  - $label : $status（$when，$match）")
        }
    }
    foreach ($group in $focused.Keys) { $lines.Add("  - $group 共 $($focused[$group]) 個篩選條件") }
    if ($seen.Count -eq 0) { $lines.Add('  - 查無可讀的本機驗證結果。') }

    $lines.Add('')
    $lines.Add('接續大型開發前，先讀 `docs/development-status.md` 的「目前大型計畫」與「已知但延後的事項」，')
    $lines.Add('再依 `.agents/harness/development-workflow.md` 核對上一個續接點。上面的收據是本機執行證據，不是專案記憶；')
    $lines.Add('`artifacts/` 由 Git 忽略，換機或 fresh clone 後不會存在。')

    Write-JetHookContext -EventName 'SessionStart' -Context ($lines -join "`n")
    exit 0
}
catch {
    exit 0
}
