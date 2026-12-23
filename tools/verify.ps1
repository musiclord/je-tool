#requires -Version 7.4

<#
.SYNOPSIS
    JET 儲存庫唯一的公開驗證入口。

.DESCRIPTION
    提供驗證框架自身檢查、文件用語檢查、Restore、Build、Focused／Public 產品測試、Package
    驗證、隔離的 GUI 情境、五份合成報告與科目配對工作檔的原生 Excel 往返檢查，以及在一次性
    候選快照中依序執行公開必要檢查的 ReleaseCandidate，以及需要時才執行的 Mutation 變異檢查。
#>

[CmdletBinding()]
param(
    [string] $Command = 'Help',
    [string] $TeamJson = '',
    [string] $Configuration = 'Debug',
    [switch] $NoRestore,
    [switch] $CollectCoverage,
    [string] $Filter = '',
    [string] $MutationScope = '',
    [string] $MaxThreads = '',
    [string] $WaitSeconds = '0',
    [string] $TimeoutSeconds = '1800',
    [string] $EvidenceRoot = 'artifacts/harness/runs',
    [string] $ContractScenario = 'Normal',
    [string] $ProbeSeconds = '8',
    [string] $GuiScenario = ''
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$utf8 = [Text.UTF8Encoding]::new($false, $true)
[Console]::OutputEncoding = $utf8
$OutputEncoding = $utf8

try {
    Import-Module (Join-Path $PSScriptRoot 'harness/JetHarness.psm1') -Force -ErrorAction Stop
    $repositoryRoot = Split-Path -Parent $PSScriptRoot
    $exitCode = Invoke-JetHarness `
        -RepositoryRoot $repositoryRoot `
        -Command $Command `
        -TeamJson $TeamJson `
        -Configuration $Configuration `
        -NoRestore:$NoRestore `
        -CollectCoverage:$CollectCoverage `
        -Filter $Filter `
        -MutationScope $MutationScope `
        -MaxThreads $MaxThreads `
        -WaitSeconds $WaitSeconds `
        -TimeoutSeconds $TimeoutSeconds `
        -EvidenceRoot $EvidenceRoot `
        -ContractScenario $ContractScenario `
        -ProbeSeconds $ProbeSeconds `
        -GuiScenario $GuiScenario
    exit $exitCode
}
catch {
    $repositoryRoot = Split-Path -Parent $PSScriptRoot
    $safeMessage = $_.Exception.Message.Replace($repositoryRoot, '<repo>', [StringComparison]::OrdinalIgnoreCase)
    $fallback = [ordered]@{
        schemaVersion = 1
        ok = $false
        status = 'infrastructure_error'
        exitCode = 4
        error = [ordered]@{
            code = 'runner_bootstrap_failed'
            type = $_.Exception.GetType().Name
            message = $safeMessage
        }
        privateData = [ordered]@{
            pathInspected = $false
        }
    }
    [Console]::Out.WriteLine(($fallback | ConvertTo-Json -Depth 8 -Compress))
    exit 4
}
