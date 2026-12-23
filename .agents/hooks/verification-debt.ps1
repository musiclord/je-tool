#requires -Version 7.4

<#
.SYNOPSIS
    Stop hook：收尾時提醒還沒重跑的驗證與測試斷言變動。只提醒，不擋住結束。

.DESCRIPTION
    `AGENTS.md` 的收尾規則要求回報實際驗證與未能確認的項目。這個 hook 把兩件事機械化，結果以一行提醒交給
    使用者，讓人判斷 agent 的收尾回報有沒有漏：

    1. 比較同一 HEAD 上最近一次相符的驗證結果與改檔時間。驗證進行中修改的檔案仍需確認。

    2. 測試斷言變動。`src/JET/tests/` 或 `tools/harness/development-repository-tests/` 有改動時，
       比對 HEAD 與工作樹，數出移除的 `Assert.`、移除的
       `[Fact]` 或 `[Theory]`，以及新增的 `Skip =`。對應 `AGENTS.md`「測試」邊界。

    2026-10-02 起依使用者裁定不再擋住結束：先前「第一次擋一次」的做法以 session 為單位記狀態，
    長時間工作每改一批就被擋，新開的 session（包含唯讀的）結束時也會再被擋一次，摩擦大於幫助。
    現在兩個平台都只收到 `systemMessage`。這個 hook 只讀 Git 中繼資料與收據，不讀取私人案件目錄，
    不替任何命令背書；任何一步失敗都靜默結束。
#>

. (Join-Path $PSScriptRoot 'hook-common.ps1')

try {
    $payload = Read-JetHookPayload
    $root = Resolve-JetHookRoot -Payload $payload
    if ($null -eq $root) { exit 0 }

    $porcelain = @(& git -C $root --no-optional-locks -c core.quotepath=false status --porcelain --no-renames -uall 2>$null)
    if ($LASTEXITCODE -ne 0 -or $porcelain.Count -eq 0) { exit 0 }

    $changed = [Collections.Generic.List[string]]::new()
    foreach ($line in $porcelain) {
        if ($line.Length -le 3) { continue }
        $path = $line.Substring(3).Trim('"')
        $path = $path.Replace('\', '/')
        if ([string]::IsNullOrWhiteSpace($path)) { continue }
        $changed.Add($path)
    }
    if ($changed.Count -eq 0) { exit 0 }

    . (Join-Path $PSScriptRoot '../../tools/harness/JetHarness.Evidence.ps1')
    $head = & git -C $root rev-parse --verify HEAD 2>$null
    if ($LASTEXITCODE -ne 0) { $head = $null }
    $outstanding = @(Get-JetChecksToReview -Root $root -Changed $changed -Head $head)

    # ---- 2. 測試斷言變動 ---------------------------------------------------
    $driftNote = $null
    if (@($changed | Where-Object { $_.StartsWith('src/JET/tests/') -or
                $_.StartsWith('tools/harness/development-repository-tests/') }).Count -gt 0) {
        $diff = @(& git -C $root diff HEAD --unified=0 --no-color -- src/JET/tests tools/harness/development-repository-tests 2>$null)
        if ($LASTEXITCODE -eq 0) {
            $assertRemoved = 0; $factRemoved = 0; $skipAdded = 0
            foreach ($line in $diff) {
                if ($line.StartsWith('---') -or $line.StartsWith('+++') -or $line.StartsWith('@@') -or
                    $line.StartsWith('diff ') -or $line.StartsWith('index ')) { continue }
                if ($line.StartsWith('-')) {
                    if ([regex]::IsMatch($line, '\bAssert\.')) { $assertRemoved++ }
                    if ([regex]::IsMatch($line, '\[\s*(Fact|Theory)\b')) { $factRemoved++ }
                }
                elseif ($line.StartsWith('+')) {
                    if ([regex]::IsMatch($line, '\bSkip\s*=')) { $skipAdded++ }
                }
            }
            if ($assertRemoved -gt 0 -or $factRemoved -gt 0 -or $skipAdded -gt 0) {
                $facts = @(
                    if ($assertRemoved -gt 0) { "移除 Assert $assertRemoved 行" }
                    if ($factRemoved -gt 0) { "移除 [Fact] 或 [Theory] $factRemoved 個" }
                    if ($skipAdded -gt 0) { "新增 Skip $skipAdded 個" }
                )
                $driftNote = "測試和上一個提交相比，$($facts -join '、')，回報時請寫明原因"
            }
        }
    }

    if ($outstanding.Count -eq 0 -and $null -eq $driftNote) { exit 0 }

    $parts = [Collections.Generic.List[string]]::new()
    if ($outstanding.Count -gt 0) {
        $parts.Add("請核對改動後的驗證範圍與結果：$($outstanding -join '、')（時間或版本無法比對時也會提醒）")
    }
    if ($null -ne $driftNote) { $parts.Add($driftNote) }
    $result = [ordered]@{ systemMessage = "JET 收尾提醒`n$($parts -join "`n")" }
    [Console]::Out.WriteLine(($result | ConvertTo-Json -Depth 4 -Compress))
    exit 0
}
catch {
    exit 0
}
