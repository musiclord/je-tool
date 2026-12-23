#requires -Version 7.4

[CmdletBinding()]
param()

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false
$utf8 = [Text.UTF8Encoding]::new($false, $true)
[Console]::OutputEncoding = $utf8
$OutputEncoding = $utf8

$repositoryRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../..'))
$runnerPath = Join-Path $repositoryRoot 'tools/verify.ps1'
$harnessModulePath = Join-Path $repositoryRoot 'tools/harness/JetHarness.psm1'
# 驗證框架模組的函式依職責分在 JetHarness.psm1 與同目錄的 JetHarness.*.ps1，後者由 psm1 用點號載入。
# 檢查模組原文時看全部檔案；同一個檔案裡的函式維持原本的先後順序。2026-10-19 拆檔後，原本只讀 psm1 的三處檢查
# 找不到搬走的函式，第一次失敗是當時那一次執行的
# 「ReleaseCandidate must own, verify, and remove its short candidate workspace.」；檢查的內容沒有放寬。
$harnessModulePartPaths = @(
    Get-ChildItem -LiteralPath (Join-Path $repositoryRoot 'tools/harness') -Filter 'JetHarness.*.ps1' -File |
        Where-Object { $_.Extension -ceq '.ps1' } |
        Sort-Object Name |
        ForEach-Object FullName)
$harnessModuleSourcePaths = @($harnessModulePath) + $harnessModulePartPaths
$packageVerifierPath = Join-Path $repositoryRoot 'tools/harness/JetPackageVerifier.ps1'
$documentationVerifierPath = Join-Path $repositoryRoot 'tools/harness/JetDocumentationCheck.ps1'
$pwshPath = [Environment]::ProcessPath
$suiteId = '{0}-{1}' -f ([DateTime]::UtcNow.ToString('yyyyMMdd-HHmmssfff')), ([Guid]::NewGuid().ToString('N'))
$suiteRelativeRoot = "artifacts/harness/contract-tests/$suiteId"
$suiteRoot = Join-Path $repositoryRoot $suiteRelativeRoot
$runsRelativeRoot = "$suiteRelativeRoot/runs"
$controlRoot = Join-Path $repositoryRoot 'artifacts/harness/control'
$holderPath = Join-Path $controlRoot 'holder.json'
$assertionCount = 0
$scenarioNames = New-Object 'System.Collections.Generic.List[string]'
$startedUtc = [DateTime]::UtcNow

function Assert-Contract {
    param(
        [Parameter(Mandatory = $true)] [bool] $Condition,
        [Parameter(Mandatory = $true)] [string] $Message
    )

    $script:assertionCount++
    if (-not $Condition) {
        throw [InvalidOperationException]::new($Message)
    }
}

function Get-HarnessModuleSourceText {
    return @($harnessModuleSourcePaths | ForEach-Object { Get-Content -LiteralPath $_ -Raw -Encoding utf8 }) -join "`n"
}

function Invoke-Runner {
    param(
        [Parameter(Mandatory = $true)] [string[]] $Arguments,
        [Parameter(Mandatory = $true)] [string] $Label
    )

    $stderrPath = Join-Path $suiteRoot "$Label.runner.stderr.log"
    $stdoutLines = @(& $pwshPath -NoProfile -File $runnerPath @Arguments 2> $stderrPath)
    $nativeExitCode = $LASTEXITCODE
    $stderr = if (Test-Path -LiteralPath $stderrPath -PathType Leaf) {
        Get-Content -LiteralPath $stderrPath -Raw -Encoding utf8
    }
    else {
        ''
    }

    Assert-Contract -Condition ($stdoutLines.Count -eq 1) -Message "$Label must emit exactly one stdout envelope."
    $envelope = $stdoutLines[0] | ConvertFrom-Json -Depth 20
    return [pscustomobject]@{
        Label = $Label
        NativeExitCode = $nativeExitCode
        Envelope = $envelope
        Stderr = $stderr
    }
}

function Get-Receipt {
    param([Parameter(Mandatory = $true)] $Run)

    Assert-Contract -Condition (-not [string]::IsNullOrWhiteSpace([string]$Run.Envelope.receipt)) `
        -Message "$($Run.Label) must expose a receipt path."
    Assert-Contract -Condition (-not [IO.Path]::IsPathRooted([string]$Run.Envelope.receipt)) `
        -Message "$($Run.Label) receipt path must remain repository-relative."
    $receiptPath = Join-Path $repositoryRoot ([string]$Run.Envelope.receipt)
    Assert-Contract -Condition (Test-Path -LiteralPath $receiptPath -PathType Leaf) `
        -Message "$($Run.Label) receipt file is missing."
    return Get-Content -LiteralPath $receiptPath -Raw -Encoding utf8 | ConvertFrom-Json -Depth 20
}

function Invoke-PackagePreflight {
    param(
        [Parameter(Mandatory = $true)] [string] $SourceRoot,
        [Parameter(Mandatory = $true)] [string] $ManifestPath,
        [Parameter(Mandatory = $true)] [string] $Label
    )

    $stderrPath = Join-Path $suiteRoot "$Label.package.stderr.log"
    $stdoutLines = @(& $pwshPath -NoProfile -File $packageVerifierPath `
            -Mode SourcePreflight `
            -SourceRoot $SourceRoot `
            -ManifestPath $ManifestPath 2> $stderrPath)
    $nativeExitCode = $LASTEXITCODE
    $stderr = if (Test-Path -LiteralPath $stderrPath -PathType Leaf) {
        Get-Content -LiteralPath $stderrPath -Raw -Encoding utf8
    }
    else {
        ''
    }
    Assert-Contract -Condition ($stdoutLines.Count -eq 1) `
        -Message "$Label package preflight must emit one stdout envelope."
    return [pscustomobject]@{
        NativeExitCode = $nativeExitCode
        Envelope = $stdoutLines[0] | ConvertFrom-Json -Depth 20
        Stdout = [string]$stdoutLines[0]
        Stderr = $stderr
        Manifest = Get-Content -LiteralPath $ManifestPath -Raw -Encoding utf8 | ConvertFrom-Json -Depth 20
        ManifestText = Get-Content -LiteralPath $ManifestPath -Raw -Encoding utf8
    }
}

function Invoke-PackageVerificationFixture {
    param(
        [Parameter(Mandatory = $true)] [string] $SourceRoot,
        [Parameter(Mandatory = $true)] [string] $CandidateRoot,
        [Parameter(Mandatory = $true)] [string] $OwnedRoot,
        [Parameter(Mandatory = $true)] [string] $ManifestPath,
        [Parameter(Mandatory = $true)] [string] $Label
    )

    $stderrPath = Join-Path $suiteRoot "$Label.package.stderr.log"
    $stdoutLines = @(& $pwshPath -NoProfile -File $packageVerifierPath `
            -Mode Verify `
            -SourceRoot $SourceRoot `
            -ManifestPath $ManifestPath `
            -CandidatePath $CandidateRoot `
            -OwnedRoot $OwnedRoot `
            -RegistryPath (Join-Path $repositoryRoot 'tools/harness/lanes.json') 2> $stderrPath)
    $nativeExitCode = $LASTEXITCODE
    $stderr = if (Test-Path -LiteralPath $stderrPath -PathType Leaf) {
        Get-Content -LiteralPath $stderrPath -Raw -Encoding utf8
    }
    else {
        ''
    }
    Assert-Contract -Condition ($stdoutLines.Count -eq 1) `
        -Message "$Label package verification must emit one stdout envelope."
    return [pscustomobject]@{
        NativeExitCode = $nativeExitCode
        Envelope = $stdoutLines[0] | ConvertFrom-Json -Depth 20
        Stderr = $stderr
        Manifest = Get-Content -LiteralPath $ManifestPath -Raw -Encoding utf8 | ConvertFrom-Json -Depth 20
    }
}

function Invoke-DocumentationFixture {
    param(
        [Parameter(Mandatory = $true)] [string] $FixtureRoot,
        [Parameter(Mandatory = $true)] [string] $ReportPath,
        [Parameter(Mandatory = $true)] [string] $PolicyPath,
        [Parameter(Mandatory = $true)] [string] $Label
    )

    $stderrPath = Join-Path $suiteRoot "$Label.documentation.stderr.log"
    $stdoutLines = @(& $pwshPath -NoProfile -File $documentationVerifierPath `
            -RepositoryRoot $FixtureRoot `
            -ReportPath $ReportPath `
            -PolicyPath $PolicyPath 2> $stderrPath)
    $nativeExitCode = $LASTEXITCODE
    $stderr = if (Test-Path -LiteralPath $stderrPath -PathType Leaf) {
        Get-Content -LiteralPath $stderrPath -Raw -Encoding utf8
    }
    else {
        ''
    }
    Assert-Contract -Condition ($stdoutLines.Count -eq 1) `
        -Message "$Label documentation check must emit one stdout envelope."
    return [pscustomobject]@{
        NativeExitCode = $nativeExitCode
        Envelope = $stdoutLines[0] | ConvertFrom-Json -Depth 20
        Stdout = [string]$stdoutLines[0]
        Stderr = $stderr
        Report = Get-Content -LiteralPath $ReportPath -Raw -Encoding utf8 | ConvertFrom-Json -Depth 20
        ReportText = Get-Content -LiteralPath $ReportPath -Raw -Encoding utf8
    }
}

function Assert-CommonReceipt {
    param(
        [Parameter(Mandatory = $true)] $Receipt,
        [Parameter(Mandatory = $true)] [string] $ExpectedStatus
    )

    Assert-Contract -Condition ($Receipt.schemaVersion -eq 1) -Message 'Receipt schema must be 1.'
    Assert-Contract -Condition ($Receipt.status -ceq $ExpectedStatus) -Message "Expected receipt status $ExpectedStatus."
    Assert-Contract -Condition ($Receipt.privateData.pathInspected -eq $false) `
        -Message 'Non-private harness receipts must keep privateData.pathInspected=false.'
    Assert-Contract -Condition ($Receipt.cleanup.status -ceq 'passed') -Message 'Owned scratch cleanup must pass.'
    Assert-Contract -Condition (-not (Test-Path -LiteralPath (Join-Path $repositoryRoot "$($Receipt.runDirectory)/scratch"))) `
        -Message 'Owned scratch directory must be absent after cleanup.'
}

function Start-LockHolder {
    param([Parameter(Mandatory = $true)] [string] $Label)

    $startInfo = [Diagnostics.ProcessStartInfo]::new()
    $startInfo.FileName = $pwshPath
    $startInfo.WorkingDirectory = $repositoryRoot
    $startInfo.UseShellExecute = $false
    $startInfo.RedirectStandardOutput = $true
    $startInfo.RedirectStandardError = $true
    $startInfo.CreateNoWindow = $true
    foreach ($argument in @(
            '-NoProfile',
            '-File', $runnerPath,
            '-Command', 'Contract',
            '-ContractScenario', 'HoldLock',
            # This separate smoke verifies the public HoldLock command lifecycle.
            # The contention test holds the production lock in its parent until the contender completes.
            '-ProbeSeconds', '1',
            '-TimeoutSeconds', '35',
            '-EvidenceRoot', $runsRelativeRoot)) {
        [void]$startInfo.ArgumentList.Add($argument)
    }

    $process = [Diagnostics.Process]::new()
    $process.StartInfo = $startInfo
    Assert-Contract -Condition $process.Start() -Message "$Label holder process did not start."
    return $process
}

try {
    [void][IO.Directory]::CreateDirectory($suiteRoot)
    $suiteOwner = [ordered]@{
        schemaVersion = 1
        kind = 'jet-harness-contract-suite'
        suiteId = $suiteId
        processId = $PID
        createdUtc = $startedUtc.ToString('O')
    }
    [IO.File]::WriteAllText(
        (Join-Path $suiteRoot '.jet-harness-contract-suite.json'),
        ($suiteOwner | ConvertTo-Json -Depth 6) + "`n",
        $utf8)

    $harnessModule = Import-Module -Name $harnessModulePath -Force -PassThru
    $indexFixtureRoot = Join-Path $suiteRoot 'source-index-fixture'
    [void][IO.Directory]::CreateDirectory($indexFixtureRoot)
    $gitPath = Get-Command git -CommandType Application -ErrorAction Stop |
        Select-Object -First 1 -ExpandProperty Source
    & $gitPath -c "safe.directory=$($indexFixtureRoot.Replace('\', '/'))" `
        -c 'core.excludesFile=' -c 'core.autocrlf=false' `
        -C $indexFixtureRoot init --quiet --initial-branch=main
    Assert-Contract -Condition ($LASTEXITCODE -eq 0) `
        -Message 'The source-index fixture repository must initialize.'
    [IO.File]::WriteAllText((Join-Path $indexFixtureRoot '.gitignore'), "artifacts/`n", $utf8)
    [IO.File]::WriteAllText((Join-Path $indexFixtureRoot 'fixture.txt'), "synthetic candidate`n", $utf8)
    [IO.File]::WriteAllText(
        (Join-Path $indexFixtureRoot 'candidate.txt'),
        ".gitignore`ncandidate.txt`nfixture.txt`n",
        $utf8)
    $fixtureIndexBefore = & $harnessModule {
        param($Root)
        Get-JetSourceIndexFingerprint -RepositoryRoot $Root
    } $indexFixtureRoot
    $fixtureRegistry = [pscustomobject]@{
        releaseCandidateSettings = [pscustomobject]@{
            snapshotWorkspaceRoot = 'artifacts/harness/rc'
        }
    }
    $fixtureSnapshot = & $harnessModule {
        param($Root, $RunId, $Registry)
        New-JetReleaseCandidateSnapshot -RepositoryRoot $Root -RunId $RunId -Registry $Registry
    } $indexFixtureRoot $suiteId $fixtureRegistry
    $fixtureIndexAfterSnapshot = & $harnessModule {
        param($Root)
        Get-JetSourceIndexFingerprint -RepositoryRoot $Root
    } $indexFixtureRoot
    Assert-Contract -Condition ($fixtureSnapshot.Step.status -ceq 'passed' -and
        $fixtureSnapshot.Step.evidence.sourceIndexMeasured -eq $true -and
        $fixtureSnapshot.Step.evidence.sourceIndexMutated -eq $false -and
        $fixtureIndexBefore.EntryCount -eq 0 -and
        $fixtureIndexAfterSnapshot.EntryCount -eq 0 -and
        $fixtureIndexBefore.Sha256 -ceq $fixtureIndexAfterSnapshot.Sha256) `
        -Message 'Candidate snapshot creation must measure and preserve source index entries.'
    & $gitPath -c "safe.directory=$($indexFixtureRoot.Replace('\', '/'))" `
        -c 'core.excludesFile=' -c 'core.autocrlf=false' `
        -C $indexFixtureRoot add -- fixture.txt
    Assert-Contract -Condition ($LASTEXITCODE -eq 0) `
        -Message 'The synthetic index mutation must stage its exact fixture path.'
    $fixtureIndexAfterStage = & $harnessModule {
        param($Root)
        Get-JetSourceIndexFingerprint -RepositoryRoot $Root
    } $indexFixtureRoot
    Assert-Contract -Condition ($fixtureIndexAfterStage.EntryCount -eq 1 -and
        $fixtureIndexAfterStage.Sha256 -cne $fixtureIndexBefore.Sha256) `
        -Message 'The source index fingerprint must detect an actual staged-entry change.'
    $scenarioNames.Add('SourceIndexMeasurement')

    $registry = Get-Content -LiteralPath (Join-Path $repositoryRoot 'tools/harness/lanes.json') -Raw -Encoding utf8 |
        ConvertFrom-Json -AsHashtable -Depth 20
    $enabledLanes = @($registry.lanes.Keys | Where-Object { [bool]$registry.lanes[$_].enabled })
    # Provider 路線隨 DuckDB 與 SQL Server 移除（裁定 2026-11-06-08），這份清單、Help 列出的路線、ReleaseCandidate 的
    # liveProviderIncluded 與契約版本一起改；第一次失敗是當時那一次執行的
    # 「The enabled lanes must match the currently implemented Harness boundary.」。
    # PrivateCase 路線在使用者 2026-11-24 要求下移除，這份清單、Help、ReleaseCandidate 的 privateCaseIncluded、
    # 測試設定與契約版本一起改。
    Assert-Contract -Condition ((@($enabledLanes | Sort-Object) -join ',') -ceq 'Excel,Focused,Foundation,Gui,Mutation,Package,Public,ReleaseCandidate') `
        -Message 'The enabled lanes must match the currently implemented Harness boundary.'
    Assert-Contract -Condition (-not $registry.commands.ContainsKey('PrivateCase') -and
        -not $registry.lanes.ContainsKey('PrivateCase')) `
        -Message 'The removed PrivateCase command and lane must not return.'
    Assert-Contract -Condition (@($registry.commands.Keys | Where-Object { [bool]$registry.commands[$_].privateDataAccess }).Count -eq 0 -and
        @($registry.lanes.Keys | Where-Object { [bool]$registry.lanes[$_].privateDataAccess }).Count -eq 0) `
        -Message 'No command or lane may access private data.'
    Assert-Contract -Condition ([bool]$registry.lanes.ReleaseCandidate.enabled -and
        [bool]$registry.commands.ReleaseCandidate.enabled -and
        [bool]$registry.commands.ReleaseCandidate.requiresExclusiveLock -and
        -not [bool]$registry.commands.ReleaseCandidate.privateDataAccess) `
        -Message 'ReleaseCandidate must be an explicit, exclusive, public-data command.'
    Assert-Contract -Condition ((@($registry.releaseCandidateSettings.steps | ForEach-Object {
                    "$($_.name):$($_.command):$($_.configuration):$([bool]$_.noRestore)"
                }) -join ',') -ceq
            'contract:Contract:Release:False,documentation:Documentation:Release:False,public:Public:Release:False,package:Package:Release:True,gui:Gui:AgentGuiTest:False,excel:Excel:Release:False') `
        -Message 'ReleaseCandidate must retain its six reviewed public-candidate children.'
    Assert-Contract -Condition ([string]$registry.releaseCandidateSettings.snapshotWorkspaceRoot -ceq 'artifacts/harness/rc' -and
        -not $registry.releaseCandidateSettings.ContainsKey('privateCaseIncluded') -and
        -not $registry.releaseCandidateSettings.ContainsKey('liveProviderIncluded')) `
        -Message 'ReleaseCandidate must use the short owned workspace without a PrivateCase or live Provider setting.'
    # Contract 8.2 added Context; 9.0 removes the Provider command and lane; 10.0 removes the PrivateCase command and
    # lane. Keep the exact version assertion.
    Assert-Contract -Condition ([string]$registry.runnerContractVersion -ceq '10.0') `
        -Message 'The validation commands without Provider and PrivateCase require runner contract 10.0.'
    Assert-Contract -Condition (@($registry.testSettings.Keys | Where-Object { [string]$_ -clike 'privateCase*' }).Count -eq 0 -and
        @($registry.testSettings.excludedProfiles) -cnotcontains 'PrivateCase' -and
        @($registry.testSettings.environmentVariablesToRemove | Where-Object {
                [string]$_ -clike 'JET_PRIVATE_CASE_*' -or [string]$_ -clike 'JET_LEGACY_PARITY_*' }).Count -eq 0) `
        -Message 'Test settings must not keep PrivateCase inputs or legacy-parity variables after the route was removed.'
    Assert-Contract -Condition ([string]$registry.excelSettings.scenario -ceq 'synthetic-report-roundtrip') `
        -Message 'The Excel lane must retain its one reviewed synthetic scenario.'
    Assert-Contract -Condition ((@($registry.excelSettings.reportKinds) -join ',') -ceq `
            'accountMapping,criteriaSelectionReport,infReport,prescreenReport,validationReport,workingPaper') `
        -Message 'The Excel lane must remain limited to the six synthetic product outputs.'
    foreach ($requiredPattern in @('*ReportTrustJourneyTests*', '*ProjectReportStoreTests*')) {
        Assert-Contract -Condition (@($registry.testSettings.packageMethodPatterns) -ccontains $requiredPattern) `
            -Message "Package must include the report storage regression family $requiredPattern."
    }
    # Gui 路線跑情境前，先用 AgentGuiTest 組態執行只在該組態編譯的測試，沒通過就不跑情境。
    foreach ($requiredPattern in @('*.AgentGuiTestFixtureBehaviorTests.*', '*.SupportedActionsParityTests.*')) {
        Assert-Contract -Condition (@($registry.testSettings.guiFixtureMethodPatterns) -ccontains $requiredPattern) `
            -Message "Gui must run the AgentGuiTest-only test class $requiredPattern before its scenarios."
    }
    # 六份工作簿由開發專用資料夾裡的測試匯出；它重用測試專案的完整旅程，測試專案本身不讀佐證資料夾的環境變數。
    $workbookJourneyMethod = 'AccountMappingHandoff_ExportsSixWorkbooksWithManifest'
    Assert-Contract -Condition ([string]$registry.excelSettings.fixtureMethodPattern -ceq `
        "*SixReportWorkflowJourneyTests.$workbookJourneyMethod*") `
        -Message 'Excel must select the six-workbook export that reuses the five-report and editable-template journey.'
    $workbookJourneySource = Get-Content -LiteralPath (Join-Path $repositoryRoot `
        'tools/harness/development-repository-tests/Application/SixReportWorkflowJourneyTests.DevelopmentRepository.cs') -Raw -Encoding utf8
    Assert-Contract -Condition ($workbookJourneySource.Contains("Task $workbookJourneyMethod()", [StringComparison]::Ordinal)) `
        -Message 'The Excel fixture filter must resolve to the current test method.'
    $productJourneySource = Get-Content -LiteralPath (Join-Path $repositoryRoot `
        'src/JET/tests/JET.Tests/Application/SixReportWorkflowJourneyTests.cs') -Raw -Encoding utf8
    Assert-Contract -Condition (-not $productJourneySource.Contains([string]$registry.excelSettings.fixtureEnvironmentVariable, [StringComparison]::Ordinal)) `
        -Message 'The product test project must not read the Excel evidence variable.'
    $publicSkipPolicy = Get-Content -LiteralPath (Join-Path $repositoryRoot `
        'tools/harness/public-skip-policy.json') -Raw -Encoding utf8 | ConvertFrom-Json
    Assert-Contract -Condition (@($publicSkipPolicy.capabilityGroups).Count -eq 0) `
        -Message 'Retired filesystem-link tests must not retain a public skip allowance.'

    $protectedWorkspacePatterns = @($registry.testSettings.protectedWorkspaceMethodPatterns)
    Assert-Contract -Condition (@(
            $protectedWorkspacePatterns |
                Where-Object { [string]$_ -cnotmatch '^\*[A-Za-z0-9_.+]+Tests\.\*$' }
        ).Count -eq 0) `
        -Message 'Protected-workspace filters must identify exact test classes.'
    # PrivateCase 路線與只為它存在的舊版比對程式在使用者 2026-11-24 要求下一起刪除；原本這裡逐一列出舊版比對的
    # 測試類別與已退役的批次檔，現在改成確認兩個測試資料夾都不再有這些程式。
    foreach ($testRoot in @('src/JET/tests/JET.Tests', 'tools/harness/development-repository-tests')) {
        $retiredPrivateCaseSources = @(
            Get-ChildItem -LiteralPath (Join-Path $repositoryRoot $testRoot) -Recurse -File -Filter '*.cs' |
                Where-Object { $_.FullName -notmatch '[\\/](bin|obj)[\\/]' } |
                Where-Object { $_.Name -cmatch '^(PrivateCase|LegacyAuditParity|LegacyParityFixture)' })
        Assert-Contract -Condition ($retiredPrivateCaseSources.Count -eq 0) `
            -Message "$testRoot must not bring back the removed PrivateCase or legacy-parity test sources."
    }
    $scenarioNames.Add('RemovedPrivateCaseSources')

    $toolDirectories = @(Get-ChildItem -LiteralPath (Join-Path $repositoryRoot 'tools') -Directory)
    Assert-Contract -Condition ((@($toolDirectories.Name | Sort-Object) -join ',') -ceq 'harness,tests') `
        -Message 'The tools root must contain only the harness implementation and its tests.'
    $harnessDirectories = @(Get-ChildItem -LiteralPath (Join-Path $repositoryRoot 'tools/harness') -Directory)
    $invalidHarnessDirectoryNames = @(
        $harnessDirectories | Where-Object { $_.Name -cnotmatch '^[a-z0-9]+(?:-[a-z0-9]+)*$' }
    )
    Assert-Contract -Condition ($invalidHarnessDirectoryNames.Count -eq 0) `
        -Message 'Harness subdirectory names must use lowercase kebab-case.'

    $jetConvergePaths = @(
        '.agents/harness/convergence-and-memory.md',
        '.agents/skills/jet-converge/SKILL.md',
        '.agents/skills/jet-converge/agents/openai.yaml',
        '.agents/skills/jet-converge/references/session-synthesis.md',
        '.agents/skills/jet-converge/references/upstream-provenance.md',
        '.claude/skills/jet-converge/SKILL.md'
    )
    foreach ($jetConvergePath in $jetConvergePaths) {
        Assert-Contract -Condition (Test-Path -LiteralPath (Join-Path $repositoryRoot $jetConvergePath) -PathType Leaf) `
            -Message "$jetConvergePath must exist for the reviewed convergence boundary."
    }
    $jetConvergeSkillText = Get-Content -LiteralPath (Join-Path $repositoryRoot `
        '.agents/skills/jet-converge/SKILL.md') -Raw -Encoding utf8
    $jetConvergePolicyText = Get-Content -LiteralPath (Join-Path $repositoryRoot `
        '.agents/skills/jet-converge/agents/openai.yaml') -Raw -Encoding utf8
    $jetConvergeHarnessText = Get-Content -LiteralPath (Join-Path $repositoryRoot `
        '.agents/harness/convergence-and-memory.md') -Raw -Encoding utf8
    $jetConvergeClaudeText = Get-Content -LiteralPath (Join-Path $repositoryRoot `
        '.claude/skills/jet-converge/SKILL.md') -Raw -Encoding utf8
    $agentsText = Get-Content -LiteralPath (Join-Path $repositoryRoot 'AGENTS.md') -Raw -Encoding utf8
    Assert-Contract -Condition ($jetConvergeSkillText.Contains('name: jet-converge', [StringComparison]::Ordinal) -and
        $jetConvergeSkillText.Contains('.agents/harness/convergence-and-memory.md', [StringComparison]::Ordinal) -and
        $jetConvergeSkillText.Contains('docs/project-context.md', [StringComparison]::Ordinal) -and
        $jetConvergeSkillText.Contains('docs/idea-replacement-scope.md', [StringComparison]::Ordinal)) `
        -Message 'The canonical skill must retain its name, memory harness, and core-business anchors.'
    Assert-Contract -Condition ($jetConvergePolicyText.Contains('allow_implicit_invocation: false', [StringComparison]::Ordinal) -and
        $jetConvergePolicyText.Contains('Use $jet-converge', [StringComparison]::Ordinal)) `
        -Message 'jet-converge must remain explicit-only and expose a usable Codex prompt.'
    Assert-Contract -Condition ($jetConvergeClaudeText.Contains('disable-model-invocation: true', [StringComparison]::Ordinal) -and
        $jetConvergeClaudeText.Contains('.agents/skills/jet-converge/SKILL.md', [StringComparison]::Ordinal)) `
        -Message 'The Claude adapter must stay explicit-only and point to the canonical skill.'
    Assert-Contract -Condition ($jetConvergeHarnessText.Contains('repository 是專案記憶', [StringComparison]::Ordinal) -and
        $jetConvergeHarnessText.Contains('已知但延後', [StringComparison]::Ordinal) -and
        $jetConvergeHarnessText.Contains('重啟條件', [StringComparison]::Ordinal)) `
        -Message 'The convergence harness must retain repository authority and deferred-item restart conditions.'
    Assert-Contract -Condition ($agentsText.Contains('.agents/skills/jet-converge/SKILL.md', [StringComparison]::Ordinal) -and
        $agentsText.Contains('.agents/harness/convergence-and-memory.md', [StringComparison]::Ordinal)) `
        -Message 'AGENTS.md must route explicit convergence and cross-session memory to the reviewed files.'

    # VS Code reads .agents/skills directly and ignores the Codex openai.yaml policy.
    Assert-Contract -Condition ($jetConvergeSkillText.Contains('disable-model-invocation: true', [StringComparison]::Ordinal)) `
        -Message 'The canonical jet-converge skill must stay explicit-only for hosts that read .agents/skills directly.'

    # One copy of each hook script; Claude Code and Codex register it separately.
    foreach ($hookName in @('hook-common.ps1', 'session-context.ps1', 'managed-doc-notice.ps1', 'verification-debt.ps1')) {
        Assert-Contract -Condition (Test-Path -LiteralPath (Join-Path $repositoryRoot ".agents/hooks/$hookName") -PathType Leaf) `
            -Message ".agents/hooks/$hookName must exist as the shared hook implementation."
    }
    $claudeSettingsText = Get-Content -LiteralPath (Join-Path $repositoryRoot '.claude/settings.json') -Raw -Encoding utf8
    $codexHooksText = Get-Content -LiteralPath (Join-Path $repositoryRoot '.codex/hooks.json') -Raw -Encoding utf8
    Assert-Contract -Condition ($claudeSettingsText.Contains('/.agents/hooks/session-context.ps1', [StringComparison]::Ordinal) -and
        $claudeSettingsText.Contains('/.agents/hooks/managed-doc-notice.ps1', [StringComparison]::Ordinal) -and
        $claudeSettingsText.Contains('/.agents/hooks/verification-debt.ps1', [StringComparison]::Ordinal) -and
        -not $claudeSettingsText.Contains('/.claude/hooks/', [StringComparison]::Ordinal)) `
        -Message 'Claude Code must register the shared hook scripts instead of a private copy.'
    Assert-Contract -Condition ($codexHooksText.Contains('.agents/hooks/session-context.ps1', [StringComparison]::Ordinal) -and
        $codexHooksText.Contains('.agents/hooks/verification-debt.ps1', [StringComparison]::Ordinal)) `
        -Message 'Codex must register the same shared SessionStart and Stop hook scripts.'
    $codexRulesText = Get-Content -LiteralPath (Join-Path $repositoryRoot '.codex/rules/jet.rules') -Raw -Encoding utf8
    Assert-Contract -Condition ($codexRulesText.Contains('pattern = ["git", "add", ["-A", "--all", "-u", "--update", "."]]', [StringComparison]::Ordinal) -and
        $codexRulesText.Contains('pattern = ["git", "write-tree"]', [StringComparison]::Ordinal) -and
        $codexRulesText.Contains('pattern = ["dotnet", "test"]', [StringComparison]::Ordinal) -and
        $codexRulesText.Contains('decision = "forbidden"', [StringComparison]::Ordinal) -and
        $codexRulesText.Contains('decision = "prompt"', [StringComparison]::Ordinal)) `
        -Message 'Codex rules must mirror the AGENTS.md staging, write-tree, direct test, and Git confirmation boundaries.'
    Assert-Contract -Condition (-not (Test-Path -LiteralPath (Join-Path $repositoryRoot '.reversa')) -and
        -not (Test-Path -LiteralPath (Join-Path $repositoryRoot '_reversa_sdd'))) `
        -Message 'External Reversa state roots must not become a second JET memory system.'
    $scenarioNames.Add('JetConvergeBoundary')

    Assert-Contract -Condition (-not (Test-Path -LiteralPath (Join-Path $repositoryRoot 'tools/ExcelAcceptanceDriver'))) `
        -Message 'The old PascalCase Excel acceptance driver directory must not return.'
    $excelDriverRoot = Join-Path $repositoryRoot 'tools/harness/excel-driver'
    $excelDriverFiles = @(
        'DriverContracts.cs',
        'DriverManifest.cs',
        'ExcelAutomation.cs',
        'ExcelDriver.csproj',
        'ExcelProcessCatalog.cs',
        'ExcelRunner.cs',
        'OwnedExcelRun.cs',
        'PdfStructureInspector.cs',
        'Program.cs'
    )
    Assert-Contract -Condition ((@(
                Get-ChildItem -LiteralPath $excelDriverRoot -File |
                    Select-Object -ExpandProperty Name |
                    Sort-Object
            ) -join ',') -ceq ((@($excelDriverFiles | Sort-Object)) -join ',')) `
        -Message 'The Excel driver source inventory must contain only the reviewed Phase 5 files.'
    $excelProjectText = Get-Content -LiteralPath (Join-Path $excelDriverRoot 'ExcelDriver.csproj') -Raw -Encoding utf8
    Assert-Contract -Condition (-not $excelProjectText.Contains('PackageReference', [StringComparison]::Ordinal)) `
        -Message 'The Excel driver must not add third-party packages.'
    $excelSourceText = @(
        Get-ChildItem -LiteralPath $excelDriverRoot -Filter '*.cs' -File |
            Sort-Object Name |
            ForEach-Object { Get-Content -LiteralPath $_.FullName -Raw -Encoding utf8 }
    ) -join "`n"
    foreach ($requiredExcelContract in @(
            'CalculateFullRebuild',
            'SaveCopyAs',
            'LinkSources',
            'AutomationSecurity',
            'GetWindowThreadProcessId',
            'ApplicationHwnd',
            'baseline.Processes.ContainsKey',
            'sourceWorkbookUnchanged',
            'savedCopyReopened',
            'pdfParseable')) {
        Assert-Contract -Condition ($excelSourceText.Contains($requiredExcelContract, [StringComparison]::OrdinalIgnoreCase)) `
            -Message "The Excel driver is missing the reviewed contract: $requiredExcelContract"
    }
    foreach ($fixedArgument in @('--owned-root', '--run-id', '--manifest', '--report-kind', '--timeout-seconds')) {
        Assert-Contract -Condition ($excelSourceText.Contains($fixedArgument, [StringComparison]::Ordinal)) `
            -Message "The Excel driver is missing the fixed argument: $fixedArgument"
    }
    Assert-Contract -Condition ($excelSourceText.Contains('args.Length != 10', [StringComparison]::Ordinal)) `
        -Message 'The Excel driver must accept exactly five name/value argument pairs.'
    Assert-Contract -Condition (-not $excelSourceText.Contains('--workbook', [StringComparison]::OrdinalIgnoreCase)) `
        -Message 'The Excel driver must not accept an arbitrary workbook path.'
    Assert-Contract -Condition ($excelSourceText -notmatch 'CountExistingExcelProcesses|ExistingExcelProcess') `
        -Message 'The Excel lane must not require the user to close pre-existing Excel processes.'
    Assert-Contract -Condition ($excelSourceText.Contains('PreExistingProcessesAllowed { get; init; } = true', [StringComparison]::Ordinal)) `
        -Message 'The Excel receipt must state that pre-existing Excel processes are allowed.'
    Assert-Contract -Condition ($excelSourceText.Contains('CleanupAutomation(automation, ownedIdentity is not null)', [StringComparison]::Ordinal) -and
        $excelSourceText.Contains('if (ownershipVerified)', [StringComparison]::Ordinal)) `
        -Message 'The Excel driver may request Quit only after exact process ownership is proven.'
    $excelAutomationText = Get-Content -LiteralPath (Join-Path $excelDriverRoot 'ExcelAutomation.cs') -Raw -Encoding utf8
    $disposeMatch = [regex]::Match(
        $excelAutomationText,
        'public void Dispose\(\)\s*\{(?<body>.*?)\r?\n\s*\}\r?\n\r?\n\s*private int CountLinks',
        [Text.RegularExpressions.RegexOptions]::Singleline)
    Assert-Contract -Condition ($disposeMatch.Success -and
        -not $disposeMatch.Groups['body'].Value.Contains('Quit(', [StringComparison]::Ordinal)) `
        -Message 'Releasing COM references must not implicitly quit an unverified Excel process.'
    Assert-Contract -Condition ($excelSourceText -notmatch 'data[/\\](test-case|temporary-test-case|legacy-parity-work)') `
        -Message 'The Phase 5 Excel driver cannot reference private data roots.'
    # 拆出去的檔案要真的被載入，載入的也都要存在；漏載的函式不會出現在模組裡。
    $harnessLoadedParts = @([regex]::Matches(
            (Get-Content -LiteralPath $harnessModulePath -Raw -Encoding utf8),
            "(?m)^\. \(Join-Path \`$PSScriptRoot '(JetHarness\.\w+\.ps1)'\)\r?$") |
        ForEach-Object { $_.Groups[1].Value } |
        Sort-Object)
    $harnessPartNames = @($harnessModulePartPaths | ForEach-Object { [IO.Path]::GetFileName($_) } | Sort-Object)
    Assert-Contract -Condition ($harnessPartNames.Count -gt 0 -and
            ($harnessLoadedParts -join ',') -ceq ($harnessPartNames -join ',')) `
        -Message 'JetHarness.psm1 must load every JetHarness.*.ps1 file beside it, and only those.'
    $harnessSourceText = Get-HarnessModuleSourceText
    foreach ($harnessPartName in $harnessPartNames) {
        Assert-Contract -Condition ($harnessSourceText.Contains("'tools/harness/$harnessPartName'", [StringComparison]::Ordinal)) `
            -Message "Get-JetRunnerIdentity must hash $harnessPartName, so receipts record which harness code ran."
    }
    $guiFixtureStepIndex = $harnessSourceText.IndexOf("-Name 'gui-fixture-tests'", [StringComparison]::Ordinal)
    $guiScenarioLoopIndex = $harnessSourceText.IndexOf('foreach ($guiScenarioEntry in $selectedGuiScenarios)', [StringComparison]::Ordinal)
    Assert-Contract -Condition ($guiFixtureStepIndex -ge 0 -and $guiScenarioLoopIndex -gt $guiFixtureStepIndex) `
        -Message 'Gui must run its AgentGuiTest fixture tests before any scenario.'
    $processRunnerSourceText = Get-Content -LiteralPath (Join-Path $repositoryRoot 'tools/harness/JetHarness.Process.cs') -Raw -Encoding utf8
    Assert-Contract -Condition ($harnessSourceText.Contains('EnvironmentVariablesToSet', [StringComparison]::OrdinalIgnoreCase) -and
        $processRunnerSourceText.Contains('EnvironmentVariablesToSet', [StringComparison]::OrdinalIgnoreCase)) `
        -Message 'The runner must inject the one synthetic fixture root without inheriting private roots.'
    Assert-Contract -Condition ($harnessSourceText.Contains(
            'jet-harness-release-candidate-workspace',
            [StringComparison]::Ordinal) -and
        $harnessSourceText.Contains('Remove-JetReleaseCandidateWorkspace', [StringComparison]::Ordinal) -and
        $harnessSourceText.Contains('release-candidate-snapshot-cleanup', [StringComparison]::Ordinal)) `
        -Message 'ReleaseCandidate must own, verify, and remove its short candidate workspace.'
    $excelHarnessStart = $harnessSourceText.IndexOf(
        'function Invoke-JetExcelScenarioStep',
        [StringComparison]::Ordinal)
    Assert-Contract -Condition ($excelHarnessStart -ge 0) `
        -Message 'The Excel scenario verifier is missing.'
    $excelHarnessText = $harnessSourceText.Substring($excelHarnessStart)
    Assert-Contract -Condition ($excelHarnessText.Contains(
            '([bool]$manifest.process.killAttempted -and -not [bool]$manifest.process.killSucceeded)',
            [StringComparison]::Ordinal)) `
        -Message 'A successful exact-PID cleanup fallback may pass, but a failed fallback must not.'
    $guiHarnessStart = $harnessSourceText.IndexOf(
        'function Invoke-JetGuiScenarioStep',
        [StringComparison]::Ordinal)
    Assert-Contract -Condition ($guiHarnessStart -ge 0 -and $guiHarnessStart -lt $excelHarnessStart) `
        -Message 'The GUI scenario verifier must remain separate from the Excel verifier.'
    $guiHarnessText = $harnessSourceText.Substring(
        $guiHarnessStart,
        $excelHarnessStart - $guiHarnessStart)
    foreach ($requiredAssertion in @('modifiedOutsideVisible', 'workingPaperExportEnabled', 'cleanupPanelAbsent',
            'workingPaperHistoryVisible', 'historyDoesNotCompleteCurrentRun', 'oldVersionRevealAvailable',
            'missingVersionRevealDisabled', 'workingPaperHistoryRetainedAfterExport', 'newestWorkingPaperFirst')) {
        Assert-Contract -Condition ($guiHarnessText.Contains(
            ('[bool]$manifest.assertions.' + $requiredAssertion), [StringComparison]::Ordinal)) `
            -Message "GUI verification must require the current report workflow assertion $requiredAssertion."
    }
    Assert-Contract -Condition ($guiHarnessText.Contains(
            '[bool]$manifest.process.killAttempted -or',
            [StringComparison]::Ordinal)) `
        -Message 'A GUI pass must still require graceful process exit without a kill fallback.'
    # 裁定 2026-11-09-01、2026-11-09-02：每次啟動 JET 都要讀回權杖，確認沒有系統管理員權限才算通過。
    Assert-Contract -Condition ($guiHarnessText.Contains(
            '-not [bool]$manifest.process.identity.standardUser -or',
            [StringComparison]::Ordinal) -and
        $guiHarnessText.Contains(
            '[int]$manifest.process.identity.standardUserLaunches -ne [int]$manifest.process.launchCount',
            [StringComparison]::Ordinal)) `
        -Message 'A GUI pass must require that every JET launch ran without administrator rights.'
    # 每個點號載入的檔案各自解析型別名稱，所以拆出去的檔案也要各自寫 using。
    foreach ($ioScriptPath in @($harnessModuleSourcePaths) + @($packageVerifierPath, $documentationVerifierPath)) {
        $ioScript = [IO.Path]::GetRelativePath($repositoryRoot, $ioScriptPath).Replace('\', '/')
        $ioScriptText = Get-Content -LiteralPath $ioScriptPath -Raw -Encoding utf8
        Assert-Contract -Condition ($ioScriptText.Contains('using namespace System.IO', [StringComparison]::Ordinal)) `
            -Message "$ioScript must resolve its System.IO exception types."
    }
    $scenarioNames.Add('ExcelBoundary')

    Assert-Contract -Condition (-not (Test-Path -LiteralPath (Join-Path $repositoryRoot 'tools/harness/gui-smoke-driver'))) `
        -Message 'The obsolete scenario-specific GUI driver directory must not return.'
    $guiDriverRoot = Join-Path $repositoryRoot 'tools/harness/gui-driver'
    $guiDriverFiles = @(
        'GuiDriver.csproj',
        'DriverContracts.cs',
        'CdpSession.cs',
        'OwnedGuiRun.cs',
        'GuiRunner.cs',
        'GuiScenarios.cs',
        'GuiFilterWorkflowScenarios.cs',
        'GuiFeedbackWorkflowScenario.cs',
        'GuiDataRecoveryScenarios.cs',
        'GuiSideMonthWorkflow.cs',
        'GuiNestedVoucherWorkflow.cs',
        'GuiLegacyFormWorkflow.cs',
        'GuiSingleFileRelaunchScenario.cs',
        'Program.cs'
    )
    foreach ($guiDriverFile in $guiDriverFiles) {
        Assert-Contract -Condition (Test-Path -LiteralPath (Join-Path $guiDriverRoot $guiDriverFile) -PathType Leaf) `
            -Message "GUI driver file is missing: $guiDriverFile"
    }
    $guiProjectText = Get-Content -LiteralPath (Join-Path $guiDriverRoot 'GuiDriver.csproj') -Raw -Encoding utf8
    Assert-Contract -Condition (-not $guiProjectText.Contains('PackageReference', [StringComparison]::Ordinal)) `
        -Message 'The GUI driver must not add browser-driver packages.'
    $guiSourceText = @(
        Get-ChildItem -LiteralPath $guiDriverRoot -Filter '*.cs' -File |
            Sort-Object Name |
            ForEach-Object { Get-Content -LiteralPath $_.FullName -Raw -Encoding utf8 }
    ) -join "`n"
    Assert-Contract -Condition ($guiSourceText -notmatch 'OpenQA\.Selenium|msedgedriver|EdgeDriver') `
        -Message 'The GUI driver must not depend on Selenium or EdgeDriver.'
    Assert-Contract -Condition ($guiSourceText.Contains('SaferComputeTokenFromLevel', [StringComparison]::Ordinal) -and
            $guiSourceText.Contains('CreateProcessAsUserW', [StringComparison]::Ordinal) -and
            $guiSourceText.Contains('standard_user_token_not_applied', [StringComparison]::Ordinal) -and
            -not $guiSourceText.Contains('CreateProcessW(', [StringComparison]::Ordinal)) `
        -Message 'The GUI driver must start JET with a token that has no administrator rights and read it back before JET runs.'
    # 裁定 2026-11-09-03：Gui 測試版照舊不能發布，只有驗證框架打包到 artifacts/harness/runs 底下的單一執行檔例外。
    # 裁定 2026-11-10-13：AgentGuiTest 組態只寫在驗證框架的建置設定檔，產品專案與測試專案都不帶它。
    $guiBuildExtensionText = Get-Content -LiteralPath (Join-Path $repositoryRoot ([string]$registry.guiSettings.buildExtension)) `
        -Raw -Encoding utf8
    Assert-Contract -Condition ($guiBuildExtensionText.Contains('Name="RejectAgentGuiTestPublish"', [StringComparison]::Ordinal) -and
            $guiBuildExtensionText.Contains('Name="RestrictAgentGuiOwnedBundle"', [StringComparison]::Ordinal) -and
            $guiBuildExtensionText.Contains('artifacts\harness\runs', [StringComparison]::Ordinal) -and
            $guiBuildExtensionText.Contains("'`$(PublishSingleFile)' != 'true'", [StringComparison]::Ordinal)) `
        -Message 'AgentGuiTest must stay unpublishable except for the single-file harness bundle under artifacts/harness/runs.'
    foreach ($productProject in @('src/JET/JET/JET.csproj', 'src/JET/tests/JET.Tests/JET.Tests.csproj')) {
        $productProjectText = Get-Content -LiteralPath (Join-Path $repositoryRoot $productProject) -Raw -Encoding utf8
        Assert-Contract -Condition (-not $productProjectText.Contains('AgentGuiTest', [StringComparison]::Ordinal)) `
            -Message "$productProject must not define the AgentGuiTest configuration; the harness build extension adds it."
    }
    # 裁定 2026-11-13-15：只有開發儲存庫才跑得了的測試放在驗證框架底下，建置時由建置設定檔編進同一個 JET.Tests。
    # 每一條建置 JET 或 JET.Tests 的路線都要帶入建置設定檔，否則那條路線會默默少跑這些測試。
    Assert-Contract -Condition (-not [string]::IsNullOrWhiteSpace([string]$registry.testSettings.developmentRepositoryBuildExtension)) `
        -Message 'lanes.json must name the development-repository test build extension.'
    $developmentTestsExtensionText = Get-Content -LiteralPath (Join-Path $repositoryRoot `
        ([string]$registry.testSettings.developmentRepositoryBuildExtension)) -Raw -Encoding utf8
    Assert-Contract -Condition ($developmentTestsExtensionText.Contains("'`$(MSBuildProjectName)' == 'JET.Tests'", [StringComparison]::Ordinal)) `
        -Message 'The development-repository test build extension must add sources to JET.Tests only.'
    Assert-Contract -Condition ($guiBuildExtensionText.Contains('development-repository-tests\DevelopmentRepositoryTests.targets', [StringComparison]::Ordinal)) `
        -Message 'The Gui build extension must import the development-repository tests so every lane builds the same JET.Tests.'
    $harnessStepsText = Get-Content -LiteralPath (Join-Path $repositoryRoot 'tools/harness/JetHarness.Steps.ps1') -Raw -Encoding utf8
    $productBuildBlocks = @([regex]::Matches($harnessStepsText, "-Arguments @\(\s*'build',[\s\S]*?-DisplayCommand") |
        ForEach-Object { $_.Value } | Where-Object { $_ -notmatch '\$driverProject' })
    Assert-Contract -Condition ($productBuildBlocks.Count -eq 4 -and
            @($productBuildBlocks | Where-Object { -not $_.Contains('$buildExtension.Argument', [StringComparison]::Ordinal) }).Count -eq 0) `
        -Message 'Every harness build of JET or JET.Tests must carry a build extension that compiles the development-repository tests in.'
    foreach ($productProject in @('src/JET/JET/JET.csproj', 'src/JET/tests/JET.Tests/JET.Tests.csproj')) {
        $productProjectText = Get-Content -LiteralPath (Join-Path $repositoryRoot $productProject) -Raw -Encoding utf8
        Assert-Contract -Condition ($productProjectText -notmatch 'tools[/\\]') `
            -Message "$productProject must build from src/JET alone and cannot reference files under tools."
    }
    Assert-Contract -Condition (@($registry.testSettings.developmentRepositoryRequiredTestClasses).Count -ge 1) `
        -Message 'Public must name at least one development-repository test class that has to run.'
    $productAgentGuiSources = @(
        Get-ChildItem -LiteralPath (Join-Path $repositoryRoot 'src/JET') -Recurse -File -Filter '*.cs' |
            Where-Object { $_.FullName -notmatch '[\\/](bin|obj)[\\/]' } |
            Where-Object {
                (Get-Content -LiteralPath $_.FullName -Raw -Encoding utf8) -cmatch 'JET_AGENT_GUI_TEST|\bAgentGuiTest(?:Profile|Fixtures|Program)\b(?!\.cs)'
            }
    )
    $productAgentGuiSourceNames = @($productAgentGuiSources | ForEach-Object { $_.Name }) -join ', '
    Assert-Contract -Condition ($productAgentGuiSources.Count -eq 0) `
        -Message "Gui test entry points and fixtures belong to the harness, not src/JET: $productAgentGuiSourceNames"
    Assert-Contract -Condition ($guiSourceText.Contains('https://app.jet.local/index.html', [StringComparison]::Ordinal)) `
        -Message 'The GUI driver must target the fixed JET virtual host.'
    Assert-Contract -Condition ($guiSourceText.Contains('IPAddress.Loopback', [StringComparison]::Ordinal)) `
        -Message 'The GUI driver must keep DevTools communication on the loopback interface.'
    Assert-Contract -Condition ($guiSourceText.Contains('"mouseReleased", x, y, "left", 0, 1', [StringComparison]::Ordinal)) `
        -Message 'The closed GUI click must release the left button with no buttons held.'
    Assert-Contract -Condition ($guiSourceText.Contains('"Input.dispatchKeyEvent"', [StringComparison]::Ordinal)) `
        -Message 'The synthetic create scenario must enter form values through closed keyboard events.'
    Assert-Contract -Condition (-not $guiSourceText.Contains('"Input.insertText"', [StringComparison]::Ordinal)) `
        -Message 'The synthetic create scenario must not replace keyboard entry with text injection.'
    Assert-Contract -Condition ($guiSourceText.Contains('[data-action="picker-new"]', [StringComparison]::Ordinal) -and
        $guiSourceText.Contains('[data-bind="create-form"]', [StringComparison]::Ordinal)) `
        -Message 'The synthetic create scenario must use the visible project picker and create form.'
    Assert-Contract -Condition ($guiSourceText -notmatch 'JetApi\.projectCreate|"project\.create"') `
        -Message 'The GUI driver must not bypass the visible form with a direct create action.'
    # 情境數值只寫在 lanes.json：驅動程式從命令列取得預算，名單三邊（lanes.json、驅動程式、執行器的判定）要一致。
    $guiContractsText = Get-Content -LiteralPath (Join-Path $guiDriverRoot 'DriverContracts.cs') -Raw -Encoding utf8
    Assert-Contract -Condition ($guiContractsText.Contains('"--action-budget"', [StringComparison]::Ordinal) -and
            $guiContractsText.Contains('"--screenshot-budget"', [StringComparison]::Ordinal)) `
        -Message 'The GUI driver must take each scenario budget from the runner, which reads lanes.json.'
    $guiCatalogStart = $guiContractsText.IndexOf('internal static class GuiScenarioCatalog', [StringComparison]::Ordinal)
    $guiCatalogEnd = $guiContractsText.IndexOf('internal sealed record DriverOptions', [StringComparison]::Ordinal)
    Assert-Contract -Condition ($guiCatalogStart -ge 0 -and $guiCatalogEnd -gt $guiCatalogStart) `
        -Message 'The GUI driver must keep its scenario catalog before the option parser.'
    $guiCatalogText = $guiContractsText.Substring($guiCatalogStart, $guiCatalogEnd - $guiCatalogStart)
    $driverScenarioNames = @([regex]::Matches($guiCatalogText, 'internal const string \w+ = "([a-z0-9-]+)";') |
        ForEach-Object { $_.Groups[1].Value })
    $registryScenarioNames = @($registry.guiSettings.scenarios | ForEach-Object { [string]$_.name })
    Assert-Contract -Condition ($registryScenarioNames.Count -gt 0 -and
            (@($registryScenarioNames | Sort-Object) -join ',') -ceq (@($driverScenarioNames | Sort-Object) -join ',')) `
        -Message 'Every GUI scenario in lanes.json must be implemented by the GUI driver, and the driver must not keep unlisted scenarios.'
    $runnerText = Get-HarnessModuleSourceText
    foreach ($registryScenarioName in $registryScenarioNames) {
        Assert-Contract -Condition ($runnerText.Contains("'$registryScenarioName'", [StringComparison]::Ordinal)) `
            -Message "The runner must judge the assertions of GUI scenario $registryScenarioName."
    }
    Assert-Contract -Condition ($guiSourceText -notmatch 'data[/\\](test-case|temporary-test-case|legacy-parity-work)') `
        -Message 'The GUI driver cannot reference private data roots.'
    $scenarioNames.Add('GuiBoundary')

    $forbiddenCoreReferences = Get-ChildItem -LiteralPath (Join-Path $repositoryRoot 'src/JET/tests/JET.Tests') `
        -Filter '*.cs' -Recurse -File |
        Select-String -Pattern 'tools[/\\]verify\.ps1|artifacts[/\\]harness|\.agents[/\\]|JET_HARNESS_' -CaseSensitive
    Assert-Contract -Condition (@($forbiddenCoreReferences).Count -eq 0) `
        -Message 'Core JET.Tests must not reverse-depend on the new harness.'

    $help = Invoke-Runner -Label 'help' -Arguments @('-Command', 'Help')
    $scenarioNames.Add('Help')
    Assert-Contract -Condition ($help.NativeExitCode -eq 0) -Message 'Help native exit code must be 0.'
    Assert-Contract -Condition ($help.Envelope.status -ceq 'passed') -Message 'Help must pass.'
    Assert-Contract -Condition ((@($help.Envelope.enabledLanes | Sort-Object) -join ',') -ceq 'Excel,Focused,Foundation,Gui,Mutation,Package,Public,ReleaseCandidate') `
        -Message 'Help must expose the eight existing lanes and optional Mutation.'
    Assert-Contract -Condition (@($help.Envelope.commands) -cnotcontains 'Provider') `
        -Message 'Help must not expose the removed Provider command.'
    Assert-Contract -Condition ([string]::IsNullOrEmpty($help.Stderr)) -Message 'Help must keep stderr empty.'
    Assert-Contract -Condition (@($help.Envelope.commands) -ccontains 'Documentation') `
        -Message 'Help must expose the Documentation command.'
    Assert-Contract -Condition (@($help.Envelope.commands) -ccontains 'Gui') `
        -Message 'Help must expose the Gui command.'
    Assert-Contract -Condition (@($help.Envelope.commands) -ccontains 'Excel') `
        -Message 'Help must expose the Excel command.'
    Assert-Contract -Condition (@($help.Envelope.commands) -cnotcontains 'PrivateCase') `
        -Message 'Help must not expose the removed PrivateCase command.'
    Assert-Contract -Condition (@($help.Envelope.commands) -ccontains 'ReleaseCandidate') `
        -Message 'Help must expose the ReleaseCandidate command.'
    Assert-Contract -Condition (@($help.Envelope.commands) -ccontains 'Mutation' -and
        [bool]$registry.commands.Mutation.requiresExclusiveLock -and
        -not [bool]$registry.commands.Mutation.privateDataAccess) `
        -Message 'Mutation must be explicit, exclusive and public-data only.'

    foreach ($mutationArguments in @(
        @('-Command', 'Mutation', '-Configuration', 'Release', '-MutationScope', '*'),
        @('-Command', 'Mutation', '-Configuration', 'Debug'),
        @('-Command', 'Mutation', '-Configuration', 'Release', '-TimeoutSeconds', '1801'),
        @('-Command', 'Build', '-MutationScope', 'GlProjectionGuard'))) {
        $invalidMutation = Invoke-Runner -Label ('mutation-usage-' + [Guid]::NewGuid().ToString('N')) -Arguments $mutationArguments
        Assert-Contract -Condition ($invalidMutation.NativeExitCode -eq 3 -and $invalidMutation.Envelope.status -ceq 'usage_error') `
            -Message 'Mutation must reject scope, configuration and timeout errors before tool execution.'
    }
    $scenarioNames.Add('MutationUsageBoundary')

    # New-JetTestArguments 收到大於 0 的 MaxThreads 時才加 --max-threads。使用者沒有指定時的預設值由呼叫端先算好，在後面核對。
    $threadArguments = & $harnessModule {
        param($Registry)
        $common = @{ ResultsDirectory = 'synthetic'; MinimumExpectedTests = 1; Registry = $Registry; Parallelism = 'Collections' }
        [pscustomobject]@{
            Default = @(New-JetTestArguments @common)
            Limited = @(New-JetTestArguments @common -MaxThreads 3)
        }
    } $registry
    Assert-Contract -Condition ($threadArguments.Default -cnotcontains '--max-threads') `
        -Message 'Without MaxThreads the test program must keep its own thread default.'
    $threadIndex = [Array]::IndexOf($threadArguments.Limited, '--max-threads')
    Assert-Contract -Condition ($threadIndex -ge 0 -and $threadArguments.Limited[$threadIndex + 1] -ceq '3' -and
        ((@($threadArguments.Limited | Where-Object { $_ -cne '--max-threads' -and $_ -cne '3' }) -join '|') -ceq
            ($threadArguments.Default -join '|'))) `
        -Message 'MaxThreads must add only --max-threads and its value to the test arguments.'
    # 沒有指定 MaxThreads 時，會執行測試的命令也要有上限，電腦才留得出執行緒給使用者。
    $defaultThreads = & $harnessModule {
        foreach ($processors in @(1, 2, 8, 16, 64)) { Get-JetDefaultMaxThreads -ProcessorCount $processors }
    }
    Assert-Contract -Condition (($defaultThreads -join ',') -ceq '1,1,4,6,6') `
        -Message "The default must leave at least half of the processors free and stop at six: $($defaultThreads -join ',')"
    # 新增的路線漏傳 MaxThreads 時，那條路線會照樣吃滿 CPU，所以核對每一個呼叫都有帶。
    $threadConsumers = @('Invoke-JetTestStep', 'Invoke-JetExcelFixtureStep', 'Invoke-JetPublicFrontendSteps', 'Invoke-JetReleaseCandidateChildStep')
    $threadCalls = @(foreach ($sourcePath in $harnessModuleSourcePaths) {
            $sourceAst = [Management.Automation.Language.Parser]::ParseFile($sourcePath, [ref]$null, [ref]$null)
            $sourceAst.FindAll({ param($node) $node -is [Management.Automation.Language.CommandAst] -and
                    $threadConsumers -ccontains $node.GetCommandName() }, $true)
        })
    $callsWithoutThreads = @($threadCalls | Where-Object {
            @($_.CommandElements | Where-Object {
                    $_ -is [Management.Automation.Language.CommandParameterAst] -and $_.ParameterName -ceq 'MaxThreads' }).Count -ne 1 })
    Assert-Contract -Condition (@($threadCalls | ForEach-Object { $_.GetCommandName() } | Sort-Object -Unique).Count -eq $threadConsumers.Count -and
        $callsWithoutThreads.Count -eq 0) `
        -Message "Every step that runs tests must receive MaxThreads: $(@($callsWithoutThreads | ForEach-Object { "$($_.GetCommandName()) line $($_.Extent.StartLineNumber)" }) -join ', ')"
    # ReleaseCandidate 只把 MaxThreads 交給會執行測試的子命令，其他子命令收到時會因參數不適用而失敗。
    $candidateThreads = & $harnessModule {
        param($Registry)
        function Invoke-JetChildStep {
            param($RepositoryRoot, $RunDirectory, $Name, $FileName, $Arguments, $DisplayCommand, $MaximumCapturedBytes,
                $TimeoutSeconds, $WorkingDirectory, $EnvironmentVariablesToRemove, $SensitiveValuesToRedact)
            # 回報逾時，讓子步驟不必讀取收據就返回。
            [ordered]@{ name = $Name; status = 'blocked'; classification = [ordered]@{ reason = $null }
                process = [ordered]@{ timedOut = $true; cancelled = $false }
                arguments = ($Arguments -join ' '); display = ($DisplayCommand -join ' ') }
        }
        foreach ($threads in @(0, 2)) {
            foreach ($definition in @($Registry.releaseCandidateSettings.steps)) {
                $child = Invoke-JetReleaseCandidateChildStep -RepositoryRoot 'synthetic' -SnapshotRoot 'synthetic' `
                    -RunDirectory 'synthetic' -Definition $definition -Registry $Registry -TimeoutSeconds 300 -MaxThreads $threads
                [pscustomobject]@{ Command = [string]$definition.command; Threads = $threads
                    Passed = $child.arguments.Contains('-MaxThreads 2', [StringComparison]::Ordinal)
                    Shown = $child.display.Contains('-MaxThreads 2', [StringComparison]::Ordinal)
                    Mentioned = ($child.arguments + $child.display).Contains('MaxThreads', [StringComparison]::Ordinal) }
            }
        }
    } $registry
    Assert-Contract -Condition (@($candidateThreads | Where-Object { $_.Threads -eq 0 -and $_.Mentioned }).Count -eq 0) `
        -Message 'ReleaseCandidate must not mention MaxThreads when it was not given.'
    Assert-Contract -Condition ((@($candidateThreads | Where-Object { $_.Threads -eq 2 -and $_.Passed -and $_.Shown } |
                    ForEach-Object Command) -join ',') -ceq 'Public,Package,Gui,Excel' -and
        @($candidateThreads | Where-Object { $_.Threads -eq 2 -and $_.Mentioned }).Count -eq 4) `
        -Message 'ReleaseCandidate must pass MaxThreads only to the children that run tests.'
    foreach ($threadUsage in @(
            @('-Command', 'Restore', '-MaxThreads', '2'),
            @('-Command', 'Build', '-MaxThreads', '2'),
            @('-Command', 'Documentation', '-MaxThreads', '2'),
            @('-Command', 'Contract', '-MaxThreads', '2'),
            @('-Command', 'Mutation', '-Configuration', 'Release', '-MaxThreads', '2'),
            @('-Command', 'Focused', '-Filter', 'ScaffoldTests', '-MaxThreads', '0'),
            @('-Command', 'Focused', '-Filter', 'ScaffoldTests', '-MaxThreads', '2.0x'),
            @('-Command', 'Focused', '-Filter', 'ScaffoldTests', '-MaxThreads', 'unlimited'))) {
        $rejectedThreads = Invoke-Runner -Label ('max-threads-usage-' + [Guid]::NewGuid().ToString('N')) -Arguments $threadUsage
        Assert-Contract -Condition ($rejectedThreads.NativeExitCode -eq 3 -and $rejectedThreads.Envelope.status -ceq 'usage_error' -and
            ([string]$rejectedThreads.Envelope.error.message).Contains('MaxThreads', [StringComparison]::Ordinal)) `
            -Message "MaxThreads must be a positive integer on a command that runs tests: $($threadUsage -join ' ')"
    }
    $scenarioNames.Add('MaxThreadsBoundary')
    # The new read-only entry is tested alongside the existing runner contracts, without weakening them.
    $orientation = Invoke-Runner -Label 'context' -Arguments @('-Command', 'Context')
    Assert-Contract -Condition ($orientation.NativeExitCode -eq 0 -and $orientation.Envelope.status -ceq 'observed' -and
        $orientation.Envelope.readOnly -and -not [bool]$registry.commands.Context.requiresExclusiveLock) `
        -Message 'Context must provide read-only observations without becoming a test gate.'
    Assert-Contract -Condition (@($help.Envelope.commands) -ccontains 'Context') -Message 'Help must expose Context.'
    $teamInput = '{"phase":"plan","members":[{"id":"one","writes":["tools/example.ps1"]},{"id":"two","writes":["tools/example.ps1"]}]}'
    $teamObservation = Invoke-Runner -Label 'context-team' -Arguments @('-Command', 'Context', '-TeamJson', $teamInput)
    Assert-Contract -Condition ($teamObservation.NativeExitCode -eq 0 -and $teamObservation.Envelope.status -ceq 'observed' -and
        $teamObservation.Envelope.team.findings.code -ccontains 'write_conflict') -Message 'Forward the plan to Context and show conflicts without blocking.'
    $wrongTeamCommand = Invoke-Runner -Label 'team-wrong-command' -Arguments @('-Command', 'Contract', '-TeamJson', $teamInput)
    Assert-Contract -Condition ($wrongTeamCommand.NativeExitCode -eq 3 -and $wrongTeamCommand.Envelope.status -ceq 'usage_error') `
        -Message 'Do not silently run a verification command with an ignored plan.'
    foreach ($specialized in @('MutationBoundary', 'OwnedProcessTree', 'FrontendMapping', 'Context')) {
        $run = Invoke-Runner -Label $specialized -Arguments @('-Command', 'Contract', '-ContractScenario', $specialized, '-TimeoutSeconds', '120')
        $scenarioNames.Add($specialized)
        Assert-Contract -Condition ($run.NativeExitCode -eq 0 -and $run.Envelope.status -ceq 'passed') `
            -Message "$specialized must pass its actual specialized contract tests."
        $specializedReceipt = Get-Receipt $run
        $specializedStep = @($specializedReceipt.steps | Where-Object name -CEQ 'contract-specialized')[0]
        Assert-Contract -Condition ($specializedStep.process.ownedProcessTree -and $specializedStep.process.cleanupSucceeded -and $specializedStep.process.belowNormalApplied) `
            -Message "$specialized must record owned process cleanup and below-normal priority."
        if ($specialized -ceq 'FrontendMapping') {
            # 這一次沒有帶 MaxThreads，收據裡的命令要有這台電腦的預設上限。
            $expectedThreads = '-MaxThreads ' + (& $harnessModule { Get-JetDefaultMaxThreads })
            Assert-Contract -Condition ((@($specializedStep.command) -join ' ').Contains($expectedThreads, [StringComparison]::Ordinal)) `
                -Message "A command that runs tests must apply the default limit: $(@($specializedStep.command) -join ' ')"
        }
    }

    $excelWrongConfiguration = Invoke-Runner -Label 'excel-wrong-configuration' -Arguments @(
        '-Command', 'Excel',
        '-Configuration', 'Debug',
        '-TimeoutSeconds', '210')
    $scenarioNames.Add('ExcelUsageBoundary')
    Assert-Contract -Condition ($excelWrongConfiguration.NativeExitCode -eq 3 -and
        $excelWrongConfiguration.Envelope.status -ceq 'usage_error') `
        -Message 'Excel must reject any configuration other than Release before native automation starts.'
    $excelShortTimeout = Invoke-Runner -Label 'excel-short-timeout' -Arguments @(
        '-Command', 'Excel',
        '-Configuration', 'Release',
        '-TimeoutSeconds', '209')
    Assert-Contract -Condition ($excelShortTimeout.NativeExitCode -eq 3 -and
        $excelShortTimeout.Envelope.status -ceq 'usage_error') `
        -Message 'Excel must reject a timeout shorter than the driver and cleanup bound.'

    $documentation = Invoke-Runner -Label 'documentation' -Arguments @(
        '-Command', 'Documentation',
        '-TimeoutSeconds', '30',
        '-EvidenceRoot', $runsRelativeRoot)
    $scenarioNames.Add('Documentation')
    Assert-Contract -Condition ($documentation.NativeExitCode -eq 0) `
        -Message 'The current documentation check must pass.'
    $documentationReceipt = Get-Receipt -Run $documentation
    Assert-CommonReceipt -Receipt $documentationReceipt -ExpectedStatus 'passed'
    Assert-Contract -Condition ($documentationReceipt.steps.Count -eq 1) `
        -Message 'Documentation must run exactly one bounded check.'
    Assert-Contract -Condition ($documentationReceipt.steps[0].documentation.manualReviewRequired -eq $true) `
        -Message 'Automated wording checks cannot replace human review.'
    Assert-Contract -Condition (
        $documentationReceipt.steps[0].documentation.counters.filesChecked -eq
        $documentationReceipt.steps[0].documentation.counters.filesDeclared) `
        -Message 'Documentation must inspect every declared current file.'

    $documentationFixtureRoot = Join-Path $suiteRoot 'documentation-fixture'
    [void][IO.Directory]::CreateDirectory($documentationFixtureRoot)
    $syntheticForbiddenClaim = 'contract-generated-forbidden-claim'
    $syntheticStyleWarning = 'contract-generated-style-warning'
    $syntheticRequiredMarker = 'contract-generated-required-marker'
    [IO.File]::WriteAllText(
        (Join-Path $documentationFixtureRoot 'README.md'),
        "$syntheticRequiredMarker and $syntheticForbiddenClaim.`n",
        $utf8)
    $documentationPolicyPath = Join-Path $documentationFixtureRoot 'documentation-check.json'
    $documentationReportPath = Join-Path $documentationFixtureRoot 'documentation-forbidden-report.json'
    $documentationPolicy = [ordered]@{
        schemaVersion = 2
        files = @('README.md')
        forbiddenClaims = @([ordered]@{ id = 'synthetic-forbidden'; text = $syntheticForbiddenClaim })
        styleWarnings = @([ordered]@{ id = 'synthetic-style'; text = $syntheticStyleWarning })
        requiredMarkers = @([ordered]@{
            id = 'synthetic-marker'
            file = 'README.md'
            text = $syntheticRequiredMarker
        })
        manualReview = @('Read the changed paragraph once.')
    }
    [IO.File]::WriteAllText(
        $documentationPolicyPath,
        ($documentationPolicy | ConvertTo-Json -Depth 8) + "`n",
        $utf8)
    $documentationFixture = Invoke-DocumentationFixture `
        -FixtureRoot $documentationFixtureRoot `
        -ReportPath $documentationReportPath `
        -PolicyPath $documentationPolicyPath `
        -Label 'documentation-forbidden-claim'
    Assert-Contract -Condition ($documentationFixture.NativeExitCode -eq 1) `
        -Message 'A confirmed false claim must fail the documentation check.'
    Assert-Contract -Condition ($documentationFixture.Report.status -ceq 'failed') `
        -Message 'A confirmed false claim must be reported as failed.'
    Assert-Contract -Condition ($documentationFixture.Report.errors[0].code -ceq 'forbidden_claim') `
        -Message 'The documentation report must retain the false-claim classification.'
    Assert-Contract -Condition (-not (($documentationFixture.Stdout + $documentationFixture.Stderr +
                $documentationFixture.ReportText).Contains($syntheticForbiddenClaim, [StringComparison]::Ordinal))) `
        -Message 'Documentation evidence must identify a factual rule without copying its matched text.'

    [IO.File]::WriteAllText(
        (Join-Path $documentationFixtureRoot 'README.md'),
        "$syntheticRequiredMarker and $syntheticStyleWarning.`n",
        $utf8)
    $styleReportPath = Join-Path $documentationFixtureRoot 'documentation-style-report.json'
    $styleFixture = Invoke-DocumentationFixture `
        -FixtureRoot $documentationFixtureRoot `
        -ReportPath $styleReportPath `
        -PolicyPath $documentationPolicyPath `
        -Label 'documentation-style-warning'
    Assert-Contract -Condition ($styleFixture.NativeExitCode -eq 0 -and
        $styleFixture.Report.status -ceq 'passed' -and
        [int]$styleFixture.Report.counters.errors -eq 0 -and
        [int]$styleFixture.Report.counters.warnings -eq 1) `
        -Message 'A style phrase must warn without failing the documentation check.'
    Assert-Contract -Condition ($styleFixture.Report.warnings[0].code -ceq 'style_warning') `
        -Message 'The documentation report must retain the style-warning classification.'
    Assert-Contract -Condition (-not (($styleFixture.Stdout + $styleFixture.Stderr +
                $styleFixture.ReportText).Contains($syntheticStyleWarning, [StringComparison]::Ordinal))) `
        -Message 'Documentation evidence must identify a style rule without copying its matched text.'

    [IO.File]::WriteAllText(
        (Join-Path $documentationFixtureRoot 'README.md'),
        "A document without the required adapter marker.`n",
        $utf8)
    $markerReportPath = Join-Path $documentationFixtureRoot 'documentation-marker-report.json'
    $markerFixture = Invoke-DocumentationFixture `
        -FixtureRoot $documentationFixtureRoot `
        -ReportPath $markerReportPath `
        -PolicyPath $documentationPolicyPath `
        -Label 'documentation-required-marker'
    Assert-Contract -Condition ($markerFixture.NativeExitCode -eq 1 -and
        $markerFixture.Report.status -ceq 'failed' -and
        $markerFixture.Report.errors[0].code -ceq 'required_marker_missing') `
        -Message 'A missing agent adapter marker must fail the documentation check.'

    # 沿用實際入口規則。範例和說明仍提到每個檔名，但沒有可用的匯入或連結。
    $adapterRules = Get-Content -LiteralPath (Join-Path $repositoryRoot 'tools/harness/documentation-check.json') -Raw -Encoding utf8 |
        ConvertFrom-Json -AsHashtable
    $adapterPolicy = [ordered]@{
        schemaVersion = 2
        files = @('AGENTS.md', 'CLAUDE.md', 'GEMINI.md', '.github/copilot-instructions.md', 'rulings.md')
        forbiddenClaims = $documentationPolicy.forbiddenClaims
        styleWarnings = $documentationPolicy.styleWarnings
        manualReview = $documentationPolicy.manualReview
        requiredMarkers = @($adapterRules.requiredMarkers | Where-Object id -CIn @('claude-imports-agents', 'gemini-imports-agents'))
        requiredReferences = @($adapterRules.requiredReferences | Where-Object id -CEQ 'copilot-to-agents')
        rulingReferences = @{
            id = 'synthetic-number'; file = 'rulings.md'; roots = @('src'); extensions = @('.cs')
            excludedSections = @('已被取代的裁定')
        }
    }
    $adapterPolicyPath = Join-Path $documentationFixtureRoot 'documentation-adapter-check.json'
    [IO.File]::WriteAllText($adapterPolicyPath, ($adapterPolicy | ConvertTo-Json -Depth 8), $utf8)
    [void][IO.Directory]::CreateDirectory((Join-Path $documentationFixtureRoot '.github'))
    [IO.File]::WriteAllText((Join-Path $documentationFixtureRoot 'AGENTS.md'), '# 規則', $utf8)
    $claudePath = Join-Path $documentationFixtureRoot 'CLAUDE.md'
    $geminiPath = Join-Path $documentationFixtureRoot 'GEMINI.md'
    $copilotPath = Join-Path $documentationFixtureRoot '.github/copilot-instructions.md'
    $rulingsFixturePath = Join-Path $documentationFixtureRoot 'rulings.md'
    [IO.File]::WriteAllLines($claudePath, @('匯入 `@AGENTS.md`。', '<!--', '@AGENTS.md', '-->', '請看 @AGENTS.md'), $utf8)
    [IO.File]::WriteAllLines($geminiPath, @('~~~~', '~~~', '@./AGENTS.md', '~~~~', '', '    @./AGENTS.md'), $utf8)
    [IO.File]::WriteAllLines($copilotPath, @('AGENTS.md', '`[規則](../AGENTS.md)`', '<!-- [規則](../AGENTS.md) -->',
            '```md', '[規則](../AGENTS.md)', '```', '![圖](../AGENTS.md)'), $utf8)
    $numberRows = @(
        '## 現行', '| 編號 | 裁定 |', '|:---|:---|', '| 2026-01-01-01 | 參考 2026-01-01-02 |', '',
        '## 已被取代的裁定', '| 編號 | 原本的裁定 |', '|:---|:---|', '| 2026-01-01-01 | 舊規定 |', '',
        '```', '| 編號 | 裁定 |', '|:---|:---|', '| 2026-01-01-01 | 範例 |', '```', '',
        '<!--', '| 編號 | 做法 |', '|:---|:---|', '| 2026-01-01-01 | 範例 |', '-->', '',
        '| 引用 | 用途 |', '|:---|:---|', '| 2026-01-01-01 | 查閱 |')
    [IO.File]::WriteAllLines($rulingsFixturePath, $numberRows, $utf8)
    $invalidAdapters = Invoke-DocumentationFixture -FixtureRoot $documentationFixtureRoot -PolicyPath $adapterPolicyPath `
        -ReportPath (Join-Path $documentationFixtureRoot 'documentation-invalid-adapters.json') -Label 'documentation-invalid-adapters'
    $adapterErrors = @($invalidAdapters.Report.errors | ForEach-Object { "$($_.code) $($_.file)" })
    Assert-Contract -Condition ($invalidAdapters.NativeExitCode -eq 1 -and $adapterErrors.Count -eq 4 -and
        $adapterErrors -ccontains 'required_marker_missing CLAUDE.md' -and $adapterErrors -ccontains 'required_marker_missing GEMINI.md' -and
        $adapterErrors -ccontains 'required_reference_missing .github/copilot-instructions.md' -and
        $adapterErrors -ccontains 'ruling_id_duplicate rulings.md') `
        -Message 'Examples cannot replace agent entry points. Duplicate ruling identifiers must be reported across sections.'
    $duplicate = @($invalidAdapters.Report.errors | Where-Object code -CEQ 'ruling_id_duplicate')[0]
    Assert-Contract -Condition ($duplicate.firstLine -eq 4 -and $duplicate.line -eq 9 -and $duplicate.target -ceq '2026-01-01-01') `
        -Message 'A duplicate identifier must point to both definitions.'

    [IO.File]::AppendAllText($claudePath, "`n@AGENTS.md`n", $utf8)
    [IO.File]::AppendAllText($geminiPath, "`n@./AGENTS.md`n", $utf8)
    [IO.File]::AppendAllText($copilotPath, '請讀 [`AGENTS.md`](../AGENTS.md)。', $utf8)
    $numberRows[8] = '| 2026-01-01-02 | 舊規定 |'
    [IO.File]::WriteAllLines($rulingsFixturePath, $numberRows, $utf8)
    $validAdapters = Invoke-DocumentationFixture -FixtureRoot $documentationFixtureRoot -PolicyPath $adapterPolicyPath `
        -ReportPath (Join-Path $documentationFixtureRoot 'documentation-valid-adapters.json') -Label 'documentation-valid-adapters'
    Assert-Contract -Condition ($validAdapters.NativeExitCode -eq 0 -and $validAdapters.Report.status -ceq 'passed') `
        -Message 'Recognize active imports and the relative link. Ignore example tables and references to existing identifiers.'

    # 長度上限先只提醒，改成 error 後才失敗；裁定總表落實位置寫的檔案不存在時失敗。
    [IO.File]::WriteAllText(
        (Join-Path $documentationFixtureRoot 'README.md'),
        "$syntheticRequiredMarker`n" + ('x' * 2048) + "`n",
        $utf8)
    $rulingsFixturePath = Join-Path $documentationFixtureRoot 'rulings.md'
    [IO.File]::WriteAllText(
        $rulingsFixturePath,
        "| 編號 | 裁定 | 落實位置 |`n|:---|:---|:---|`n| 2026-01-01-01 | 合成裁定 | ``README.md``、``missing/location.md`` |`n",
        $utf8)
    $sizePolicy = [ordered]@{}
    foreach ($key in $documentationPolicy.Keys) { $sizePolicy[$key] = $documentationPolicy[$key] }
    $sizePolicy['files'] = @('README.md', 'rulings.md')
    $sizePolicy['sizeLimits'] = [ordered]@{
        severity = 'warning'
        rules = @([ordered]@{ id = 'synthetic-size'; match = @('README.md'); maxKiB = 1 })
    }
    $sizePolicy['rulingLocations'] = [ordered]@{ id = 'synthetic-ruling-location'; file = 'rulings.md'; column = '落實位置' }
    $sizePolicyPath = Join-Path $documentationFixtureRoot 'documentation-size-check.json'
    [IO.File]::WriteAllText($sizePolicyPath, ($sizePolicy | ConvertTo-Json -Depth 8) + "`n", $utf8)
    $locationFixture = Invoke-DocumentationFixture `
        -FixtureRoot $documentationFixtureRoot `
        -ReportPath (Join-Path $documentationFixtureRoot 'documentation-location-report.json') `
        -PolicyPath $sizePolicyPath `
        -Label 'documentation-ruling-location'
    Assert-Contract -Condition ($locationFixture.NativeExitCode -eq 1 -and
        [int]$locationFixture.Report.counters.errors -eq 1 -and
        $locationFixture.Report.errors[0].code -ceq 'ruling_location_missing' -and
        $locationFixture.Report.errors[0].target -ceq 'missing/location.md' -and
        [int]$locationFixture.Report.counters.rulingLocationsChecked -eq 2) `
        -Message 'A ruling location that names a missing file must fail the documentation check.'
    Assert-Contract -Condition (@($locationFixture.Report.warnings | Where-Object {
                $_.code -ceq 'document_too_long' -and $_.ruleId -ceq 'synthetic-size' }).Count -eq 1) `
        -Message 'A document over its size limit must warn while the limit is a warning.'

    [IO.File]::WriteAllText(
        $rulingsFixturePath,
        "| 編號 | 裁定 | 落實位置 |`n|:---|:---|:---|`n| 2026-01-01-01 | 合成裁定 | ``README.md`` |`n",
        $utf8)
    $sizeWarningFixture = Invoke-DocumentationFixture `
        -FixtureRoot $documentationFixtureRoot `
        -ReportPath (Join-Path $documentationFixtureRoot 'documentation-size-warning-report.json') `
        -PolicyPath $sizePolicyPath `
        -Label 'documentation-size-warning'
    Assert-Contract -Condition ($sizeWarningFixture.NativeExitCode -eq 0 -and
        $sizeWarningFixture.Report.status -ceq 'passed' -and
        [int]$sizeWarningFixture.Report.counters.warnings -eq 1) `
        -Message 'An over-long document must not fail the check while its limit is only a warning.'
    $sizePolicy['sizeLimits']['severity'] = 'error'
    [IO.File]::WriteAllText($sizePolicyPath, ($sizePolicy | ConvertTo-Json -Depth 8) + "`n", $utf8)
    $sizeErrorFixture = Invoke-DocumentationFixture `
        -FixtureRoot $documentationFixtureRoot `
        -ReportPath (Join-Path $documentationFixtureRoot 'documentation-size-error-report.json') `
        -PolicyPath $sizePolicyPath `
        -Label 'documentation-size-error'
    Assert-Contract -Condition ($sizeErrorFixture.NativeExitCode -eq 1 -and
        $sizeErrorFixture.Report.errors[0].code -ceq 'document_too_long' -and
        [long]$sizeErrorFixture.Report.errors[0].limitBytes -eq 1024) `
        -Message 'Once the size limit is an error, an over-long document must fail the check.'

    # 程式與工具裡的裁定編號要是總表裡現行的裁定：不在總表、已被取代與 Agent 定的做法都失敗，建置輸出與其他副檔名不掃。
    # 合成內容用 -f 組出編號，這個腳本本身不會被正式的文件檢查當成引用。
    [IO.File]::WriteAllText(
        $rulingsFixturePath,
        (("## 條件篩選`n`n| 編號 | 裁定 | 落實位置 |`n|:---|:---|:---|`n| {0} | 合成裁定 | ``README.md`` |`n`n" +
            "## 已被取代的裁定`n`n| 編號 | 原本的裁定 |`n|:---|:---|`n| {1} | 合成舊裁定 |`n`n" +
            "## Agent 定的做法`n`n| 編號 | 做法 |`n|:---|:---|`n| {2} | 合成做法 |`n") -f
            '2026-01-01-01', '2026-01-01-02', '2026-01-01-03'),
        $utf8)
    $referenceSourceRoot = Join-Path $documentationFixtureRoot 'src'
    [void][IO.Directory]::CreateDirectory((Join-Path $referenceSourceRoot 'bin'))
    [IO.File]::WriteAllText(
        (Join-Path $referenceSourceRoot 'Sample.cs'),
        ("// {0} {1}：合成。`n// {2} {3} superseded`n// {0} {4}`n// {0} {5}`n" -f
            '裁定', '2026-01-01-01', 'ruling', '2026-01-01-02', '2026-01-01-03', '2026-01-01-09'),
        $utf8)
    [IO.File]::WriteAllText(
        (Join-Path $referenceSourceRoot 'bin/Copied.cs'),
        ("// {0} {1}`n" -f '裁定', '2026-01-01-09'),
        $utf8)
    [IO.File]::WriteAllText(
        (Join-Path $referenceSourceRoot 'Notes.txt'),
        ("{0} {1}`n" -f '裁定', '2026-01-01-09'),
        $utf8)
    $referencePolicy = [ordered]@{}
    foreach ($key in $documentationPolicy.Keys) { $referencePolicy[$key] = $documentationPolicy[$key] }
    $referencePolicy['files'] = @('README.md', 'rulings.md')
    $referencePolicy['rulingReferences'] = [ordered]@{
        id = 'synthetic-ruling-reference'
        file = 'rulings.md'
        roots = @('src')
        extensions = @('.cs')
        skipDirectories = @('bin')
        excludedSections = @('已被取代的裁定', 'Agent 定的做法')
    }
    $referencePolicyPath = Join-Path $documentationFixtureRoot 'documentation-reference-check.json'
    [IO.File]::WriteAllText($referencePolicyPath, ($referencePolicy | ConvertTo-Json -Depth 8) + "`n", $utf8)
    $referenceFixture = Invoke-DocumentationFixture `
        -FixtureRoot $documentationFixtureRoot `
        -ReportPath (Join-Path $documentationFixtureRoot 'documentation-reference-report.json') `
        -PolicyPath $referencePolicyPath `
        -Label 'documentation-ruling-reference'
    $referenceErrors = @($referenceFixture.Report.errors | ForEach-Object { '{0} {1} {2}' -f $_.code, $_.line, $_.target })
    Assert-Contract -Condition ($referenceFixture.NativeExitCode -eq 1 -and
        [int]$referenceFixture.Report.counters.rulingReferencesChecked -eq 4 -and
        $referenceErrors.Count -eq 3 -and
        $referenceErrors -ccontains ('ruling_reference_not_current 2 {0}' -f '2026-01-01-02') -and
        $referenceErrors -ccontains ('ruling_reference_not_current 3 {0}' -f '2026-01-01-03') -and
        $referenceErrors -ccontains ('ruling_reference_missing 4 {0}' -f '2026-01-01-09')) `
        -Message 'A ruling reference in code must name a current ruling in the rulings file.'
    $referencePolicy['rulingReferences']['excludedSections'] = @('已被取代的裁定', '合成的缺少小節')
    [IO.File]::WriteAllText($referencePolicyPath, ($referencePolicy | ConvertTo-Json -Depth 8) + "`n", $utf8)
    $sectionFixture = Invoke-DocumentationFixture `
        -FixtureRoot $documentationFixtureRoot `
        -ReportPath (Join-Path $documentationFixtureRoot 'documentation-reference-section-report.json') `
        -PolicyPath $referencePolicyPath `
        -Label 'documentation-ruling-section'
    Assert-Contract -Condition ($sectionFixture.NativeExitCode -eq 1 -and
        @($sectionFixture.Report.errors | Where-Object { $_.code -ceq 'ruling_section_missing' }).Count -eq 1) `
        -Message 'An excluded section that the rulings file does not have must fail the documentation check.'
    Remove-Item -LiteralPath $referenceSourceRoot -Recurse -Force

    # 名詞表列為不再使用的名稱，在掃描的資料夾裡出現就失敗：「整個詞」只算獨立的詞，「字串中出現」只要出現就算，
    # 出現在包含它的現在名稱裡不算，「不自動比對」的不找，略過的資料夾不掃。資料表名稱要和建表語句建立的表一致。
    # 舊名稱用 -f 組出來，這個腳本本身不會被正式的名稱檢查當成舊名稱。
    $glossaryFixturePath = Join-Path $documentationFixtureRoot 'glossary.md'
    [IO.File]::WriteAllText(
        $glossaryFixturePath,
        (("## 資料庫表名`n`n| 現在的表名 | 確認的表名 | 概念 |`n|:---|:---|:---|`n" +
            "| ``alpha`` | 照舊 | 合成 |`n| ``beta``、``gamma`` | 照舊 | 合成 |`n`n" +
            "## 不再使用的名稱`n`n| 舊名稱 | 用在哪裡 | 現在的名稱 | 比對方式 |`n|:---|:---|:---|:---|`n" +
            "| ``{0}`` | 資料欄 | ``newKey`` | 整個詞 |`n| 「{1}」 | 畫面與報告用語 | 「整張{1}」 | 字串中出現 |`n" +
            "| ``{2}`` | action 欄位 | ``amount`` | 不自動比對 |`n") -f 'oldKey', '傳票條件', 'money'),
        $utf8)
    $nameSourceRoot = Join-Path $documentationFixtureRoot 'src'
    [void][IO.Directory]::CreateDirectory((Join-Path $nameSourceRoot 'vendor'))
    [IO.File]::WriteAllText(
        (Join-Path $nameSourceRoot 'Sample.cs'),
        ("var a = {0};`nvar b = {0}Total;`n// 「整張{1}」`n// {1}`nvar c = {2};`n" -f 'oldKey', '傳票條件', 'money'),
        $utf8)
    [IO.File]::WriteAllText((Join-Path $nameSourceRoot 'vendor/Lib.js'), ("var x = {0};`n" -f 'oldKey'), $utf8)
    [IO.File]::WriteAllText(
        (Join-Path $nameSourceRoot 'Schema.cs'),
        "CREATE TABLE IF NOT EXISTS alpha (id INTEGER);`nCREATE TABLE {s}.beta (id INT);`nCREATE TABLE delta (id INTEGER);`n",
        $utf8)
    $namePolicy = [ordered]@{}
    foreach ($key in $documentationPolicy.Keys) { $namePolicy[$key] = $documentationPolicy[$key] }
    $namePolicy['files'] = @('README.md', 'glossary.md')
    $namePolicy['retiredNames'] = [ordered]@{
        id = 'synthetic-retired-name'
        file = 'glossary.md'
        section = '不再使用的名稱'
        roots = @('src')
        extensions = @('.cs', '.js')
        skipDirectories = @('vendor')
    }
    $namePolicy['tableNames'] = [ordered]@{
        id = 'synthetic-table-name'
        file = 'glossary.md'
        section = '資料庫表名'
        sources = @('src/Schema.cs')
    }
    $namePolicyPath = Join-Path $documentationFixtureRoot 'documentation-name-check.json'
    [IO.File]::WriteAllText($namePolicyPath, ($namePolicy | ConvertTo-Json -Depth 8) + "`n", $utf8)
    $nameFixture = Invoke-DocumentationFixture `
        -FixtureRoot $documentationFixtureRoot `
        -ReportPath (Join-Path $documentationFixtureRoot 'documentation-name-report.json') `
        -PolicyPath $namePolicyPath `
        -Label 'documentation-retired-name'
    $nameErrors = @($nameFixture.Report.errors | ForEach-Object { '{0} {1} {2} {3}' -f $_.code, $_.file, $_.line, $_.target })
    Assert-Contract -Condition ($nameFixture.NativeExitCode -eq 1 -and
        [int]$nameFixture.Report.counters.retiredNamesChecked -eq 2 -and
        [int]$nameFixture.Report.counters.tableNamesChecked -eq 3 -and
        $nameErrors.Count -eq 4 -and
        $nameErrors -ccontains ('retired_name_present src/Sample.cs 1 {0}' -f 'oldKey') -and
        $nameErrors -ccontains ('retired_name_present src/Sample.cs 4 {0}' -f '傳票條件') -and
        $nameErrors -ccontains 'table_name_not_listed src/Schema.cs 3 delta' -and
        $nameErrors -ccontains 'listed_table_missing glossary.md 6 gamma') `
        -Message 'A retired name in scanned code, or a table missing from either side, must fail the documentation check.'
    $namePolicy['retiredNames']['section'] = '合成的缺少小節'
    $namePolicy['tableNames']['section'] = '合成的缺少小節'
    [IO.File]::WriteAllText($namePolicyPath, ($namePolicy | ConvertTo-Json -Depth 8) + "`n", $utf8)
    $nameSectionFixture = Invoke-DocumentationFixture `
        -FixtureRoot $documentationFixtureRoot `
        -ReportPath (Join-Path $documentationFixtureRoot 'documentation-name-section-report.json') `
        -PolicyPath $namePolicyPath `
        -Label 'documentation-name-section'
    $nameSectionCodes = @($nameSectionFixture.Report.errors | ForEach-Object { [string]$_.code })
    Assert-Contract -Condition ($nameSectionFixture.NativeExitCode -eq 1 -and
        $nameSectionCodes.Count -eq 2 -and
        $nameSectionCodes -ccontains 'retired_name_section_missing' -and
        $nameSectionCodes -ccontains 'table_section_missing') `
        -Message 'A name section that the glossary does not have must fail the documentation check.'
    Remove-Item -LiteralPath $nameSourceRoot -Recurse -Force

    $normal = Invoke-Runner -Label 'normal' -Arguments @(
        '-Command', 'Contract',
        '-ContractScenario', 'Normal',
        '-TimeoutSeconds', '30',
        '-EvidenceRoot', $runsRelativeRoot)
    $scenarioNames.Add('Normal')
    Assert-Contract -Condition ($normal.NativeExitCode -eq 0) -Message 'Normal native exit code must be 0.'
    Assert-Contract -Condition ($normal.Envelope.ok -eq $true) -Message 'Normal envelope must be ok.'
    Assert-Contract -Condition ([string]::IsNullOrEmpty($normal.Stderr)) -Message 'Normal must keep runner stderr empty.'
    $normalReceipt = Get-Receipt -Run $normal
    Assert-CommonReceipt -Receipt $normalReceipt -ExpectedStatus 'passed'
    Assert-Contract -Condition ($normalReceipt.lock.acquired -eq $true) -Message 'Normal Contract must acquire the lock.'
    Assert-Contract -Condition ($normalReceipt.lock.cleanup.released -eq $true) -Message 'Normal Contract must release the lock.'
    Assert-Contract -Condition ($null -eq $normalReceipt.firstRed) -Message 'Normal Contract cannot have firstRed.'
    Assert-Contract -Condition (
        @($normalReceipt.runner.files.path) -ccontains 'tools/harness/gui-driver/GuiFilterWorkflowScenarios.cs' -and
        @($normalReceipt.runner.files.path) -ccontains 'tools/harness/gui-driver/GuiFeedbackWorkflowScenario.cs' -and
        @($normalReceipt.runner.files.path) -ccontains 'tools/harness/gui-driver/GuiDataRecoveryScenarios.cs' -and
        @($normalReceipt.runner.files.path) -ccontains 'tools/harness/gui-driver/GuiSideMonthWorkflow.cs' -and
        @($normalReceipt.runner.files.path) -ccontains 'tools/harness/gui-driver/GuiWorkingPaperInspection.cs' -and
        @($normalReceipt.runner.files.path) -ccontains 'tools/harness/gui-driver/GuiNestedVoucherWorkflow.cs' -and
        @($normalReceipt.runner.files.path) -ccontains 'tools/harness/gui-driver/GuiLegacyFormWorkflow.cs') `
        -Message 'Runner identity must include every extracted GUI workflow source file.'
    $normalStdoutPath = Join-Path $repositoryRoot ([string]$normalReceipt.steps[0].stdout.path)
    $normalStdout = Get-Content -LiteralPath $normalStdoutPath -Raw -Encoding utf8
    Assert-Contract -Condition ($normalReceipt.steps[0].stdout.sourceCodePage -eq 65001) `
        -Message 'The UTF-8 contract probe must record its source code page.'
    Assert-Contract -Condition ($normalStdout.Contains('[repository]', [StringComparison]::Ordinal)) `
        -Message 'Captured output must replace the repository root with a stable marker.'
    Assert-Contract -Condition (-not $normalStdout.Contains($repositoryRoot, [StringComparison]::OrdinalIgnoreCase)) `
        -Message 'Captured output must not retain the absolute repository root.'
    $userProfileDirectory = [Environment]::GetFolderPath([Environment+SpecialFolder]::UserProfile)
    Assert-Contract -Condition (-not $normalStdout.Contains($userProfileDirectory, [StringComparison]::OrdinalIgnoreCase)) `
        -Message 'Captured output must not retain the user profile path.'

    $sensitiveOutput = Invoke-Runner -Label 'sensitive-output' -Arguments @(
        '-Command', 'Contract',
        '-ContractScenario', 'SensitiveOutput',
        '-TimeoutSeconds', '30',
        '-EvidenceRoot', $runsRelativeRoot)
    $scenarioNames.Add('SensitiveOutput')
    Assert-Contract -Condition ($sensitiveOutput.NativeExitCode -eq 0) `
        -Message 'Sensitive-output probe must pass.'
    $sensitiveReceipt = Get-Receipt -Run $sensitiveOutput
    Assert-CommonReceipt -Receipt $sensitiveReceipt -ExpectedStatus 'passed'
    foreach ($streamName in @('stdout', 'stderr')) {
        $streamPath = Join-Path $repositoryRoot ([string]$sensitiveReceipt.steps[0].$streamName.path)
        $streamText = Get-Content -LiteralPath $streamPath -Raw -Encoding utf8
        Assert-Contract -Condition (-not $streamText.Contains(
                'JET-HARNESS-CONTRACT-SECRET-20260828',
                [StringComparison]::Ordinal)) `
            -Message "$streamName must remove explicitly declared sensitive values."
        Assert-Contract -Condition ($streamText.Contains('[sensitive]', [StringComparison]::Ordinal)) `
            -Message "$streamName must retain a stable redaction marker."
    }

    $usage = Invoke-Runner -Label 'usage' -Arguments @('-Command', 'NotACommand')
    $scenarioNames.Add('UsageError')
    Assert-Contract -Condition ($usage.NativeExitCode -eq 3) -Message 'Usage native exit code must be 3.'
    Assert-Contract -Condition ($usage.Envelope.status -ceq 'usage_error') -Message 'Unknown command must be usage_error.'
    Assert-Contract -Condition ($usage.Envelope.privateData.pathInspected -eq $false) `
        -Message 'Usage error cannot inspect private data.'

    $focusedWithoutFilter = Invoke-Runner -Label 'usage-focused-filter-required' -Arguments @(
        '-Command', 'Focused')
    Assert-Contract -Condition ($focusedWithoutFilter.NativeExitCode -eq 3) `
        -Message 'Focused without a filter must be a usage error.'
    Assert-Contract -Condition ($focusedWithoutFilter.Envelope.status -ceq 'usage_error') `
        -Message 'Focused without a filter cannot start a test run.'

    $publicWithFilter = Invoke-Runner -Label 'usage-public-filter-rejected' -Arguments @(
        '-Command', 'Public',
        '-Filter', 'ScaffoldTests')
    Assert-Contract -Condition ($publicWithFilter.NativeExitCode -eq 3) `
        -Message 'Public must reject a Focused-only filter.'
    Assert-Contract -Condition ($publicWithFilter.Envelope.status -ceq 'usage_error') `
        -Message 'Public with a filter cannot start a test run.'

    $packageDebug = Invoke-Runner -Label 'usage-package-release-required' -Arguments @(
        '-Command', 'Package',
        '-Configuration', 'Debug')
    Assert-Contract -Condition ($packageDebug.NativeExitCode -eq 3) `
        -Message 'Package must reject Debug before creating a run.'
    Assert-Contract -Condition ($packageDebug.Envelope.status -ceq 'usage_error') `
        -Message 'Package Debug must be a usage error.'

    $guiDebug = Invoke-Runner -Label 'usage-gui-agent-configuration-required' -Arguments @(
        '-Command', 'Gui',
        '-Configuration', 'Debug')
    Assert-Contract -Condition ($guiDebug.NativeExitCode -eq 3) `
        -Message 'Gui must reject Debug before creating a run.'
    Assert-Contract -Condition ($guiDebug.Envelope.status -ceq 'usage_error') `
        -Message 'Gui Debug must be a usage error.'

    # GuiScenario 只供 Gui 診斷單跑；其他命令帶它、或名稱不在清單裡，都在建立 run 之前擋下。
    $guiScenarioOnBuild = Invoke-Runner -Label 'usage-gui-scenario-only-for-gui' -Arguments @(
        '-Command', 'Build',
        '-GuiScenario', 'startup-smoke')
    Assert-Contract -Condition ($guiScenarioOnBuild.NativeExitCode -eq 3 -and $guiScenarioOnBuild.Envelope.status -ceq 'usage_error') `
        -Message 'GuiScenario must be rejected by every command except Gui.'
    $guiUnknownScenario = Invoke-Runner -Label 'usage-gui-scenario-unknown' -Arguments @(
        '-Command', 'Gui',
        '-Configuration', 'AgentGuiTest',
        '-GuiScenario', 'not-a-scenario')
    Assert-Contract -Condition ($guiUnknownScenario.NativeExitCode -eq 3 -and $guiUnknownScenario.Envelope.status -ceq 'usage_error') `
        -Message 'Gui with an unknown GuiScenario must be a usage error.'

    $guiShortTimeout = Invoke-Runner -Label 'usage-gui-timeout-required' -Arguments @(
        '-Command', 'Gui',
        '-Configuration', 'AgentGuiTest',
        '-TimeoutSeconds', '149')
    Assert-Contract -Condition ($guiShortTimeout.NativeExitCode -eq 3) `
        -Message 'Gui must reject a timeout shorter than its cleanup allowance.'
    Assert-Contract -Condition ($guiShortTimeout.Envelope.status -ceq 'usage_error') `
        -Message 'Gui short timeout must be a usage error.'

    $guiNoRestore = Invoke-Runner -Label 'usage-gui-no-restore-rejected' -Arguments @(
        '-Command', 'Gui',
        '-Configuration', 'AgentGuiTest',
        '-NoRestore')
    Assert-Contract -Condition ($guiNoRestore.NativeExitCode -eq 3) `
        -Message 'Gui must restore both the application and its driver for each formal run.'
    Assert-Contract -Condition ($guiNoRestore.Envelope.status -ceq 'usage_error') `
        -Message 'Gui NoRestore must be a usage error.'

    # 原本這裡核對 PrivateCase 缺少私人案件輸入時停在執行前檢查（PrivateCasePreflight）。PrivateCase 命令在使用者
    # 2026-11-24 要求下移除，改成確認它被當成未知命令擋下，不會改跑其他測試。
    $removedPrivateCase = Invoke-Runner -Label 'usage-removed-private-case' -Arguments @(
        '-Command', 'PrivateCase',
        '-NoRestore',
        '-TimeoutSeconds', '30',
        '-EvidenceRoot', $runsRelativeRoot)
    $scenarioNames.Add('RemovedPrivateCaseCommand')
    Assert-Contract -Condition ($removedPrivateCase.NativeExitCode -eq 3) `
        -Message 'The removed PrivateCase command must be a usage error.'
    Assert-Contract -Condition ($removedPrivateCase.Envelope.status -ceq 'usage_error' -and
        $removedPrivateCase.Envelope.privateData.pathInspected -eq $false) `
        -Message 'The removed PrivateCase command must fail closed without inspecting private data.'

    $releaseWrongConfiguration = Invoke-Runner -Label 'release-candidate-release-required' -Arguments @(
        '-Command', 'ReleaseCandidate',
        '-Configuration', 'Debug',
        '-TimeoutSeconds', '210')
    $releaseNoRestore = Invoke-Runner -Label 'release-candidate-no-restore-rejected' -Arguments @(
        '-Command', 'ReleaseCandidate',
        '-Configuration', 'Release',
        '-NoRestore',
        '-TimeoutSeconds', '210')
    $releaseShortTimeout = Invoke-Runner -Label 'release-candidate-timeout-boundary' -Arguments @(
        '-Command', 'ReleaseCandidate',
        '-Configuration', 'Release',
        '-TimeoutSeconds', '209')
    $scenarioNames.Add('ReleaseCandidateUsageBoundary')
    Assert-Contract -Condition ($releaseWrongConfiguration.NativeExitCode -eq 3 -and
        $releaseNoRestore.NativeExitCode -eq 3 -and
        $releaseShortTimeout.NativeExitCode -eq 3) `
        -Message 'ReleaseCandidate must require Release, its own restore plan, and a sufficient per-child timeout.'

    # 原本這裡核對 Provider 缺少 SQL Server 連線時停在執行前檢查（ProviderPreflight）。Provider 命令隨 DuckDB 與
    # SQL Server 移除（裁定 2026-11-06-08），改成確認它被當成未知命令擋下，不會改跑其他測試。
    $removedProvider = Invoke-Runner -Label 'usage-removed-provider' -Arguments @(
        '-Command', 'Provider',
        '-NoRestore',
        '-TimeoutSeconds', '30',
        '-EvidenceRoot', $runsRelativeRoot)
    $scenarioNames.Add('RemovedProviderCommand')
    Assert-Contract -Condition ($removedProvider.NativeExitCode -eq 3) `
        -Message 'The removed Provider command must be a usage error.'
    Assert-Contract -Condition ($removedProvider.Envelope.status -ceq 'usage_error' -and
        $removedProvider.Envelope.privateData.pathInspected -eq $false) `
        -Message 'The removed Provider command must fail closed without inspecting private data.'

    $packageFixtureRoot = Join-Path $suiteRoot 'package-preflight-fixtures'
    $unsafeSourceRoot = Join-Path $packageFixtureRoot 'unsafe'
    $safeSourceRoot = Join-Path $packageFixtureRoot 'safe'
    [void][IO.Directory]::CreateDirectory($unsafeSourceRoot)
    [void][IO.Directory]::CreateDirectory($safeSourceRoot)
    $syntheticSecret = 'contract-fixture-password'
    [IO.File]::WriteAllText(
        (Join-Path $unsafeSourceRoot 'appsettings.json'),
        "{`"Sql`":{`"Password`":`"$syntheticSecret`"}}`n",
        $utf8)
    [IO.File]::WriteAllText(
        (Join-Path $safeSourceRoot 'appsettings.json'),
        "{`"Sql`":{`"Password`":`"`"}}`n",
        $utf8)
    $unsafeManifestPath = Join-Path $packageFixtureRoot 'unsafe-manifest.json'
    $safeManifestPath = Join-Path $packageFixtureRoot 'safe-manifest.json'
    $unsafePreflight = Invoke-PackagePreflight `
        -SourceRoot $unsafeSourceRoot `
        -ManifestPath $unsafeManifestPath `
        -Label 'package-unsafe'
    $safePreflight = Invoke-PackagePreflight `
        -SourceRoot $safeSourceRoot `
        -ManifestPath $safeManifestPath `
        -Label 'package-safe'
    $scenarioNames.Add('PackageSourcePreflight')
    Assert-Contract -Condition ($unsafePreflight.NativeExitCode -eq 1) `
        -Message 'Tracked synthetic credentials must fail package preflight.'
    Assert-Contract -Condition ($unsafePreflight.Manifest.errors[0].code -ceq 'tracked_credential_present') `
        -Message 'Unsafe package preflight must use the credential classification.'
    Assert-Contract -Condition (-not (($unsafePreflight.Stdout + $unsafePreflight.Stderr + $unsafePreflight.ManifestText).Contains(
                $syntheticSecret,
                [StringComparison]::Ordinal))) `
        -Message 'Package preflight evidence cannot retain a credential value.'
    Assert-Contract -Condition ($safePreflight.NativeExitCode -eq 0) `
        -Message 'An empty password placeholder must pass package source preflight.'
    Assert-Contract -Condition ($safePreflight.Manifest.privateData.pathInspected -eq $false) `
        -Message 'Package source preflight cannot inspect private data.'
    # 提交 61d4b43 刪掉 appsettings.json 後，JET 的專案資料夾沒有任何 appsettings*.json；這種來源也要通過封裝前檢查。
    $noConfigurationSourceRoot = Join-Path $packageFixtureRoot 'no-configuration'
    [void][IO.Directory]::CreateDirectory($noConfigurationSourceRoot)
    $noConfigurationPreflight = Invoke-PackagePreflight `
        -SourceRoot $noConfigurationSourceRoot `
        -ManifestPath (Join-Path $packageFixtureRoot 'no-configuration-manifest.json') `
        -Label 'package-no-configuration'
    Assert-Contract -Condition ($noConfigurationPreflight.NativeExitCode -eq 0 -and
        $noConfigurationPreflight.Envelope.status -ceq 'passed') `
        -Message 'A source without appsettings files must pass package source preflight.'
    Assert-Contract -Condition (@($noConfigurationPreflight.Manifest.configurationFiles).Count -eq 0) `
        -Message 'Package source preflight must record an empty configuration file list.'

    $verificationFixtureRoot = Join-Path $suiteRoot 'package-verification-fixture'
    $verificationSourceRoot = Join-Path $verificationFixtureRoot 'source'
    $verificationOwnedRoot = Join-Path $verificationFixtureRoot 'owned'
    $verificationCandidateRoot = Join-Path $verificationOwnedRoot 'publish'
    [void][IO.Directory]::CreateDirectory((Join-Path $verificationSourceRoot 'wwwroot'))
    [void][IO.Directory]::CreateDirectory($verificationCandidateRoot)
    [IO.File]::WriteAllText(
        (Join-Path $verificationSourceRoot 'appsettings.json'),
        "{`"Sql`":{`"Database`":`"JET`"}}`n",
        $utf8)
    [IO.File]::WriteAllText(
        (Join-Path $verificationSourceRoot 'wwwroot/index.html'),
        "fixture`n",
        $utf8)
    foreach ($templateRelative in @($registry.packageSettings.templateRelativePaths)) {
        $sourceTemplate = Join-Path $verificationSourceRoot ([string]$templateRelative)
        [void][IO.Directory]::CreateDirectory((Split-Path -Parent $sourceTemplate))
        [IO.File]::WriteAllBytes($sourceTemplate, [byte[]](1, 2, 3))
    }
    foreach ($sourceFile in @(Get-ChildItem -LiteralPath $verificationSourceRoot -Recurse -File)) {
        $relative = [IO.Path]::GetRelativePath($verificationSourceRoot, $sourceFile.FullName)
        $candidateFile = Join-Path $verificationCandidateRoot $relative
        [void][IO.Directory]::CreateDirectory((Split-Path -Parent $candidateFile))
        [IO.File]::Copy($sourceFile.FullName, $candidateFile, $true)
    }
    [IO.File]::WriteAllBytes((Join-Path $verificationCandidateRoot 'JET.exe'), [byte[]](1, 2, 3, 4))
    $verificationManifestPath = Join-Path $verificationFixtureRoot 'manifest.json'
    $verificationFixture = Invoke-PackageVerificationFixture `
        -SourceRoot $verificationSourceRoot `
        -CandidateRoot $verificationCandidateRoot `
        -OwnedRoot $verificationOwnedRoot `
        -ManifestPath $verificationManifestPath `
        -Label 'package-verification-fixture'
    Assert-Contract -Condition ($verificationFixture.NativeExitCode -eq 1) `
        -Message 'A structurally readable but invalid package must fail validation, not the verifier.'
    Assert-Contract -Condition ($verificationFixture.Manifest.status -ceq 'failed') `
        -Message 'An invalid synthetic executable must produce a failed package manifest.'
    Assert-Contract -Condition (@($verificationFixture.Manifest.errors.code) -ccontains 'jet_executable_not_mz') `
        -Message 'The package verifier must reach executable validation.'
    Assert-Contract -Condition (@($verificationFixture.Manifest.errors.code) -cnotcontains 'package_verifier_exception') `
        -Message 'An empty display prefix cannot crash package verification.'
    Assert-Contract -Condition (@($verificationFixture.Manifest.errors.code) -cnotcontains 'source_template_missing') `
        -Message 'The synthetic source must contain every declared package template.'
    Assert-Contract -Condition (@($verificationFixture.Manifest.errors.code) -cnotcontains 'runtime_data_forbidden') `
        -Message 'Declared templates cannot be mistaken for runtime workbooks.'
    Assert-Contract -Condition (@($verificationFixture.Manifest.errors.code) -cnotcontains 'package_file_missing') `
        -Message 'Windows path separators must not make copied package files appear missing.'
    Assert-Contract -Condition (@($verificationFixture.Manifest.errors.code) -cnotcontains 'package_file_extra') `
        -Message 'Windows path separators must not make copied package files appear extra.'

    $sanitationRoot = Join-Path $suiteRoot 'sensitive-test-evidence'
    [void][IO.Directory]::CreateDirectory($sanitationRoot)
    [IO.File]::WriteAllText(
        (Join-Path $sanitationRoot 'result.trx'),
        "<TestRun><Result>$syntheticSecret</Result></TestRun>",
        $utf8)
    [IO.File]::WriteAllText(
        (Join-Path $sanitationRoot 'provider.log'),
        "provider:$syntheticSecret`n",
        $utf8)
    $harnessModule = Import-Module (Join-Path $repositoryRoot 'tools/harness/JetHarness.psm1') -Force -PassThru
    $sanitation = & $harnessModule {
        param($resultsDirectory, $secret)
        Protect-JetSensitiveTestEvidence `
            -ResultsDirectory $resultsDirectory `
            -SensitiveValues @($secret)
    } $sanitationRoot $syntheticSecret
    $scenarioNames.Add('SensitiveTestEvidence')
    Assert-Contract -Condition ($sanitation.applied -eq $true -and $sanitation.files -eq 2) `
        -Message 'Sensitive test-evidence sanitation must cover every declared text artifact.'
    foreach ($file in @(Get-ChildItem -LiteralPath $sanitationRoot -File)) {
        $text = Get-Content -LiteralPath $file.FullName -Raw -Encoding utf8
        Assert-Contract -Condition (-not $text.Contains($syntheticSecret, [StringComparison]::Ordinal)) `
            -Message 'Sanitized test evidence cannot retain the declared secret.'
        Assert-Contract -Condition ($text.Contains('[sensitive]', [StringComparison]::Ordinal)) `
            -Message 'Sanitized test evidence must retain a stable marker.'
    }

    # 收據保留期限（裁定 2026-10-14-14）：同一種檢查只完整保留最新幾次，更舊的只留收據摘要與擁有者標記；
    # 別種檢查各自計算，還沒寫收據的執行不碰，第二次整理不再刪任何東西。較早的收據沒有 partial 欄位，也要能整理
    # （第一次實際整理時，嚴格模式讀不存在的欄位丟例外，593 次執行全被跳過）。
    $retentionRoot = Join-Path $suiteRoot 'receipt-retention'
    [void][IO.Directory]::CreateDirectory($retentionRoot)
    function New-RetentionRun([int] $Index, [string] $Command, [bool] $Partial, [bool] $WithReceipt) {
        $runId = '20260101-{0:D9}-{1}' -f $Index, ([string]$Index * 32)
        $directory = Join-Path $retentionRoot $runId
        [void][IO.Directory]::CreateDirectory((Join-Path $directory 'test-results'))
        [IO.File]::WriteAllText((Join-Path $directory '.jet-harness-owner.json'),
            (ConvertTo-Json -Compress @{ kind = 'jet-harness-run'; runId = $runId }), $utf8)
        [IO.File]::WriteAllText((Join-Path $directory 'test-results/result.trx'), '<TestRun />', $utf8)
        [IO.File]::WriteAllText((Join-Path $directory 'public-tests.stdout.log'), 'log', $utf8)
        [IO.File]::WriteAllText((Join-Path $directory 'child.receipt.json'), '{}', $utf8)
        if ($WithReceipt) {
            $receiptValue = if ($Index -eq 2) { @{ command = $Command } } else { @{ command = $Command; partial = $Partial } }
            [IO.File]::WriteAllText((Join-Path $directory 'receipt.json'), (ConvertTo-Json -Compress $receiptValue), $utf8)
        }
        return $directory
    }
    $inProgress = New-RetentionRun 1 'Public' $false $false
    $oldPublic = @((New-RetentionRun 2 'Public' $false $true), (New-RetentionRun 3 'Public' $false $true))
    $newPublic = @((New-RetentionRun 4 'Public' $false $true), (New-RetentionRun 5 'Public' $false $true))
    $partialGui = New-RetentionRun 6 'Gui' $true $true
    $retention = & $harnessModule {
        param($root)
        @((Invoke-JetReceiptRetention -EvidenceRoot $root -KeepPerGroup 2), (Invoke-JetReceiptRetention -EvidenceRoot $root -KeepPerGroup 2))
    } $retentionRoot
    $scenarioNames.Add('ReceiptRetention')
    Assert-Contract -Condition ($retention[0].prunedRuns -eq 2 -and $retention[1].prunedRuns -eq 0) `
        -Message 'Receipt retention must prune only runs beyond the newest per check, once.'
    foreach ($directory in $oldPublic) {
        $left = @([IO.Directory]::GetFileSystemEntries($directory) | ForEach-Object { [IO.Path]::GetFileName($_) } | Sort-Object)
        Assert-Contract -Condition (($left -join ',') -ceq '.jet-harness-owner.json,child.receipt.json,receipt.json') `
            -Message 'An old run keeps only its receipts and owner marker.'
    }
    foreach ($directory in @($newPublic + $partialGui + $inProgress)) {
        Assert-Contract -Condition ([IO.File]::Exists((Join-Path $directory 'test-results/result.trx')) -and
            [IO.File]::Exists((Join-Path $directory 'public-tests.stdout.log'))) `
            -Message 'Recent runs, other checks and runs without a receipt stay whole.'
    }

    # 改壞檢查的保留期限（裁定 2026-10-15-01 照建議）：同一個範圍只完整保留最新幾次，更舊的只留最上層摘要檔；
    # 別的範圍各自計算，還沒寫 pipeline.json 的執行不碰。t/ 只留最新一次執行（包括中斷的）用的那份，c/http 刪掉，
    # c/packages 與認不得的資料夾不動；第二次整理不再刪任何東西。
    $mutationRetentionRoot = Join-Path $suiteRoot 'mutation-retention'
    function New-MutationRetentionRun([string] $Key, [string] $Scope, [int] $Second, [string] $ToolKey, [bool] $Finished) {
        $directory = Join-Path $mutationRetentionRoot ('r/' + $Key)
        foreach ($child in @('s/src', 'tmp', 'report')) { [void][IO.Directory]::CreateDirectory((Join-Path $directory $child)) }
        [IO.File]::WriteAllText((Join-Path $directory 's/src/Copy.cs'), '// copy', $utf8)
        [IO.File]::SetAttributes((Join-Path $directory 's/src/Copy.cs'), [IO.FileAttributes]::ReadOnly)
        [IO.File]::WriteAllText((Join-Path $directory 'report/mutation-report.html'), '<html />', $utf8)
        [IO.File]::WriteAllText((Join-Path $directory 'owner.json'),
            (ConvertTo-Json @{ runDirectory = 'artifacts/harness/runs/synthetic'; createdUtc = ('2026-01-01T00:00:{0:D2}.0000000Z' -f $Second) }), $utf8)
        [IO.File]::WriteAllText((Join-Path $directory 'result.json'), '{}', $utf8)
        if ($ToolKey) {
            $revision = $ToolKey.Substring(0, 8) + ('0' * 32)
            $patch = $ToolKey.Substring(9, 8) + ('0' * 56)
            [IO.File]::WriteAllText((Join-Path $directory 'tool-identity.json'),
                (ConvertTo-Json -Depth 4 ([ordered]@{ pin = [ordered]@{ revision = $revision }; patch = [ordered]@{ sha256 = $patch } })), $utf8)
        }
        if ($Finished) {
            [IO.File]::WriteAllText((Join-Path $directory 'pipeline.json'),
                (ConvertTo-Json -Depth 4 ([ordered]@{ scope = [ordered]@{ name = $Scope; testClass = 'Synthetic' }; steps = @() })), $utf8)
        }
        return $directory
    }
    $oldGuard = New-MutationRetentionRun 'aaaaaaaaaaaa' 'GlProjectionGuard' 1 '11111111-22222222' $true
    $keptGuard = @((New-MutationRetentionRun 'bbbbbbbbbbbb' 'GlProjectionGuard' 2 '11111111-22222222' $true),
        (New-MutationRetentionRun 'cccccccccccc' 'GlProjectionGuard' 3 '11111111-33333333' $true))
    $blockedMoney = New-MutationRetentionRun 'dddddddddddd' 'MoneyScaling' 4 '' $true
    $interrupted = New-MutationRetentionRun 'eeeeeeeeeeee' 'GlProjectionGuard' 5 '11111111-44444444' $false
    foreach ($child in @('t/11111111-22222222/s', 't/11111111-33333333/s', 't/11111111-44444444/s', 't/not-a-tool', 'c/http/v3', 'c/packages/synthetic')) {
        [void][IO.Directory]::CreateDirectory((Join-Path $mutationRetentionRoot $child))
    }
    $mutationRetention = & $harnessModule {
        param($root)
        @((Invoke-JetMutationRetention -MutationRoot $root -KeepPerScope 2), (Invoke-JetMutationRetention -MutationRoot $root -KeepPerScope 2))
    } $mutationRetentionRoot
    $scenarioNames.Add('MutationRetention')
    Assert-Contract -Condition ($mutationRetention[0].prunedRuns -eq 1 -and $mutationRetention[0].prunedToolSources -eq 2 -and
        $mutationRetention[0].removedHttpCache -and $mutationRetention[0].skipped -eq 0 -and
        $mutationRetention[1].prunedRuns -eq 0 -and $mutationRetention[1].prunedToolSources -eq 0 -and
        -not $mutationRetention[1].removedHttpCache) `
        -Message 'Mutation retention must prune only runs and tool sources beyond the newest, once.'
    $leftInOldGuard = @([IO.Directory]::GetFileSystemEntries($oldGuard) | ForEach-Object { [IO.Path]::GetFileName($_) } | Sort-Object)
    Assert-Contract -Condition (($leftInOldGuard -join ',') -ceq 'owner.json,pipeline.json,result.json,tool-identity.json') `
        -Message 'An old mutation run keeps only its top-level summaries.'
    foreach ($directory in @($keptGuard + $blockedMoney + $interrupted)) {
        Assert-Contract -Condition ([IO.File]::Exists((Join-Path $directory 's/src/Copy.cs')) -and
            [IO.File]::Exists((Join-Path $directory 'report/mutation-report.html'))) `
            -Message 'Recent mutation runs, other scopes and interrupted runs stay whole.'
    }
    $toolsLeft = @([IO.Directory]::GetDirectories((Join-Path $mutationRetentionRoot 't')) | ForEach-Object { [IO.Path]::GetFileName($_) } | Sort-Object)
    Assert-Contract -Condition (($toolsLeft -join ',') -ceq '11111111-44444444,not-a-tool') `
        -Message 'Only the tool source of the newest run with a tool identity stays, even when that run was interrupted.'
    Assert-Contract -Condition (-not [IO.Directory]::Exists((Join-Path $mutationRetentionRoot 'c/http')) -and
        [IO.Directory]::Exists((Join-Path $mutationRetentionRoot 'c/packages/synthetic'))) `
        -Message 'The NuGet download cache goes; restored packages stay.'

    # 失敗收據要能直接看出哪個測試為何失敗；訊息一行、遮蔽儲存庫根目錄，私人案件只留名稱。
    $firstFailureRoot = Join-Path $suiteRoot 'first-failure-evidence'
    [void][IO.Directory]::CreateDirectory($firstFailureRoot)
    $syntheticTrx = @"
<?xml version="1.0" encoding="utf-8"?>
<TestRun xmlns="http://microsoft.com/schemas/VisualStudio/TeamTest/2010">
  <Results>
    <UnitTestResult testId="t-1" testName="Fails" outcome="Failed">
      <Output><ErrorInfo><Message>Assert.Equal() Failure
Expected: 1
Actual: 2 at $repositoryRoot\src\Synthetic.cs</Message></ErrorInfo></Output>
    </UnitTestResult>
    <UnitTestResult testId="t-2" testName="Passes" outcome="Passed" />
  </Results>
  <TestDefinitions>
    <UnitTest id="t-1" name="Fails"><TestMethod className="Synthetic.Suite" name="Fails" /></UnitTest>
    <UnitTest id="t-2" name="Passes"><TestMethod className="Synthetic.Suite" name="Passes" /></UnitTest>
  </TestDefinitions>
</TestRun>
"@
    [IO.File]::WriteAllText((Join-Path $firstFailureRoot 'result.trx'), $syntheticTrx, $utf8)
    $firstFailure = & $harnessModule {
        param($repositoryRoot, $runDirectory)
        Read-JetTrxResult `
            -RepositoryRoot $repositoryRoot `
            -RunDirectory $runDirectory `
            -TrxPath (Join-Path $runDirectory 'result.trx') `
            -SummaryPath (Join-Path $runDirectory 'test-summary.json')
    } $repositoryRoot $firstFailureRoot
    $scenarioNames.Add('FirstFailureEvidence')
    Assert-Contract -Condition ($firstFailure.Receipt.counters.failed -eq 1) `
        -Message 'The synthetic TRX must report exactly one failed test.'
    Assert-Contract -Condition ([string]$firstFailure.FirstFailure.fqn -ceq 'Synthetic.Suite.Fails') `
        -Message 'The first failure must name the failed test by class and method.'
    Assert-Contract -Condition ([string]$firstFailure.FirstFailure.message -ceq
            'Assert.Equal() Failure Expected: 1 Actual: 2 at [repository]\src\Synthetic.cs') `
        -Message 'The first failure message must be one line with the repository root masked.'
    Assert-Contract -Condition ([string]$firstFailure.Receipt.firstFailure.fqn -ceq 'Synthetic.Suite.Fails') `
        -Message 'The test receipt must carry the first failure.'

    # 斷言變動只警示不判定：相對 HEAD 移除的 Assert、移除的 [Fact]/[Theory] 與新增的 Skip 都要數出來。
    $driftRepo = Join-Path $suiteRoot 'assertion-drift-repo'
    [void][IO.Directory]::CreateDirectory((Join-Path $driftRepo 'src/JET/tests'))
    $driftFile = Join-Path $driftRepo 'src/JET/tests/Synthetic.cs'
    [IO.File]::WriteAllText(
        $driftFile,
        "[Fact]`npublic void A()`n{`n    Assert.Equal(1, 1);`n    Assert.True(true);`n}`n",
        $utf8)
    # 只在開發儲存庫才用得到的測試放在驗證框架底下，那裡拿掉測試也要數得出來。
    $movedDriftRelative = 'tools/harness/development-repository-tests/Synthetic.cs'
    $movedDriftFile = Join-Path $driftRepo $movedDriftRelative
    [void][IO.Directory]::CreateDirectory((Split-Path $movedDriftFile -Parent))
    [IO.File]::WriteAllText($movedDriftFile, "[Fact]`npublic void B()`n{`n}`n", $utf8)
    & git -C $driftRepo init -q 2>$null
    & git -C $driftRepo add -- src/JET/tests/Synthetic.cs $movedDriftRelative 2>$null
    & git -C $driftRepo -c user.name=jet -c user.email=jet@example.invalid commit -q -m init 2>$null
    [IO.File]::WriteAllText(
        $driftFile,
        "[Fact(Skip = `"synthetic`")]`npublic void A()`n{`n    Assert.True(true);`n}`n",
        $utf8)
    [IO.File]::WriteAllText($movedDriftFile, "public void B()`n{`n}`n", $utf8)
    $drift = & $harnessModule { param($root) Get-JetTestAssertionDrift -RepositoryRoot $root } $driftRepo
    Remove-Item -LiteralPath (Join-Path $driftRepo '.git') -Recurse -Force -ErrorAction SilentlyContinue
    $scenarioNames.Add('AssertionDrift')
    Assert-Contract -Condition ($drift.measured -eq $true -and $drift.assertionsRemoved -eq 1 -and
            $drift.skipsAdded -eq 1 -and $drift.needsExplanation -eq $true) `
        -Message 'Assertion drift must count removed assertions and added skips against HEAD.'
    Assert-Contract -Condition (@($drift.files) -ccontains 'src/JET/tests/Synthetic.cs') `
        -Message 'Assertion drift must name the changed test file.'
    Assert-Contract -Condition (@($drift.files) -ccontains $movedDriftRelative -and $drift.factsOrTheoriesRemoved -eq 2) `
        -Message 'Assertion drift must also cover the development-repository tests kept under tools/harness.'

    $unsupportedEvidenceRoot = Join-Path $suiteRoot 'unsupported-sensitive-evidence'
    [void][IO.Directory]::CreateDirectory($unsupportedEvidenceRoot)
    [IO.File]::WriteAllBytes((Join-Path $unsupportedEvidenceRoot 'attachment.bin'), [byte[]](1, 2, 3))
    $unsupportedRejected = $false
    try {
        & $harnessModule {
            param($resultsDirectory, $secret)
            Protect-JetSensitiveTestEvidence `
                -ResultsDirectory $resultsDirectory `
                -SensitiveValues @($secret)
        } $unsupportedEvidenceRoot $syntheticSecret
    }
    catch {
        $unsupportedRejected = $true
    }
    Assert-Contract -Condition $unsupportedRejected `
        -Message 'Unknown sensitive-test attachments must fail closed.'

    $emptySanitationRoot = Join-Path $suiteRoot 'empty-sensitive-evidence'
    [void][IO.Directory]::CreateDirectory($emptySanitationRoot)
    $emptySanitation = & $harnessModule {
        param($resultsDirectory)
        [string[]]$noSensitiveValues = @()
        Protect-JetSensitiveTestEvidence `
            -ResultsDirectory $resultsDirectory `
            -SensitiveValues $noSensitiveValues
    } $emptySanitationRoot
    Assert-Contract -Condition ($emptySanitation.applied -eq $false -and $emptySanitation.files -eq 0) `
        -Message 'Ordinary tests must accept an explicitly empty sensitive-value set.'

    $unusedWait = Invoke-Runner -Label 'usage-unused-wait' -Arguments @(
        '-Command', 'Build',
        '-WaitSeconds', '1')
    Assert-Contract -Condition ($unusedWait.NativeExitCode -eq 3) `
        -Message 'A non-locking command must reject a non-zero WaitSeconds value.'
    Assert-Contract -Condition ($unusedWait.Envelope.status -ceq 'usage_error') `
        -Message 'An unused WaitSeconds value must be a usage error.'

    $escape = Invoke-Runner -Label 'evidence-escape' -Arguments @(
        '-Command', 'Contract',
        '-EvidenceRoot', '../outside-harness')
    $scenarioNames.Add('EvidenceContainment')
    Assert-Contract -Condition ($escape.NativeExitCode -eq 3) -Message 'Evidence escape must be usage error.'
    Assert-Contract -Condition ($escape.Envelope.status -ceq 'usage_error') -Message 'Evidence escape must fail closed.'

    $childFailure = Invoke-Runner -Label 'child-failure' -Arguments @(
        '-Command', 'Contract',
        '-ContractScenario', 'ChildFailure',
        '-TimeoutSeconds', '30',
        '-EvidenceRoot', $runsRelativeRoot)
    $scenarioNames.Add('ChildFailure')
    Assert-Contract -Condition ($childFailure.NativeExitCode -eq 1) -Message 'Child failure native exit code must be 1.'
    $childFailureReceipt = Get-Receipt -Run $childFailure
    Assert-CommonReceipt -Receipt $childFailureReceipt -ExpectedStatus 'failed'
    Assert-Contract -Condition ($childFailureReceipt.firstRed.name -ceq 'contract-probe') `
        -Message 'Child failure must retain the contract probe as firstRed.'
    Assert-Contract -Condition ($childFailureReceipt.firstRed.exitCode -eq 23) `
        -Message 'Child failure must retain the original child exit code.'

    $nugetUnavailable = Invoke-Runner -Label 'nuget-unavailable' -Arguments @(
        '-Command', 'Contract',
        '-ContractScenario', 'NuGetUnavailable',
        '-TimeoutSeconds', '30',
        '-EvidenceRoot', $runsRelativeRoot)
    $scenarioNames.Add('NuGetUnavailable')
    Assert-Contract -Condition ($nugetUnavailable.NativeExitCode -eq 2) `
        -Message 'An unavailable NuGet source must use the blocked exit code.'
    $nugetUnavailableReceipt = Get-Receipt -Run $nugetUnavailable
    Assert-CommonReceipt -Receipt $nugetUnavailableReceipt -ExpectedStatus 'blocked'
    Assert-Contract -Condition ($nugetUnavailableReceipt.steps[0].classification.reason -ceq 'nuget_source_unavailable') `
        -Message 'The blocked step must retain the NuGet classification.'
    Assert-Contract -Condition ($nugetUnavailableReceipt.error.code -ceq 'nuget_source_unavailable') `
        -Message 'The run must expose the NuGet blocked reason.'

    $timeout = Invoke-Runner -Label 'timeout' -Arguments @(
        '-Command', 'Contract',
        '-ContractScenario', 'Timeout',
        '-ProbeSeconds', '3',
        '-TimeoutSeconds', '10',
        '-EvidenceRoot', $runsRelativeRoot)
    $scenarioNames.Add('Timeout')
    Assert-Contract -Condition ($timeout.NativeExitCode -eq 2) -Message 'Timeout native exit code must be 2.'
    $timeoutReceipt = Get-Receipt -Run $timeout
    Assert-CommonReceipt -Receipt $timeoutReceipt -ExpectedStatus 'blocked'
    Assert-Contract -Condition ($timeoutReceipt.steps[0].process.timedOut -eq $true) `
        -Message 'Timeout must be recorded as timedOut.'
    Assert-Contract -Condition ($timeoutReceipt.steps[0].process.killAttempted -eq $true) `
        -Message 'Timeout must attempt exact process-tree cleanup.'

    $outputLimit = Invoke-Runner -Label 'output-limit' -Arguments @(
        '-Command', 'Contract',
        '-ContractScenario', 'OutputLimit',
        '-TimeoutSeconds', '30',
        '-EvidenceRoot', $runsRelativeRoot)
    $scenarioNames.Add('OutputLimit')
    Assert-Contract -Condition ($outputLimit.NativeExitCode -eq 0) -Message 'OutputLimit native exit code must be 0.'
    $outputLimitReceipt = Get-Receipt -Run $outputLimit
    Assert-CommonReceipt -Receipt $outputLimitReceipt -ExpectedStatus 'passed'
    foreach ($streamName in @('stdout', 'stderr')) {
        $stream = $outputLimitReceipt.steps[0].$streamName
        Assert-Contract -Condition ($stream.truncated -eq $true) -Message "$streamName must be truncated."
        Assert-Contract -Condition ($stream.bytes -le [int]$registry.limits.maximumCapturedBytesPerStream) `
            -Message "$streamName exceeded its byte limit."
        $streamPath = Join-Path $repositoryRoot ([string]$stream.path)
        Assert-Contract -Condition ((Get-Item -LiteralPath $streamPath).Length -eq $stream.bytes) `
            -Message "$streamName receipt bytes must match the file."
    }

    $readOnlyCleanup = Invoke-Runner -Label 'read-only-cleanup' -Arguments @(
        '-Command', 'Contract',
        '-ContractScenario', 'ReadOnlyCleanup',
        '-TimeoutSeconds', '30',
        '-EvidenceRoot', $runsRelativeRoot)
    $scenarioNames.Add('ReadOnlyCleanup')
    Assert-Contract -Condition ($readOnlyCleanup.NativeExitCode -eq 0) `
        -Message 'Owned read-only files must not block cleanup.'
    $readOnlyCleanupReceipt = Get-Receipt -Run $readOnlyCleanup
    Assert-CommonReceipt -Receipt $readOnlyCleanupReceipt -ExpectedStatus 'passed'
    Assert-Contract -Condition ($readOnlyCleanupReceipt.cleanup.removed -eq $true) `
        -Message 'Read-only cleanup must remove the owned scratch directory.'
    Assert-Contract -Condition (-not (Test-Path -LiteralPath (
                Join-Path $repositoryRoot "$($readOnlyCleanupReceipt.runDirectory)/scratch"))) `
        -Message 'Read-only cleanup cannot leave its scratch directory behind.'

    $cleanupFailure = Invoke-Runner -Label 'cleanup-failure' -Arguments @(
        '-Command', 'Contract',
        '-ContractScenario', 'CleanupFailure',
        '-TimeoutSeconds', '30',
        '-EvidenceRoot', $runsRelativeRoot)
    $scenarioNames.Add('CleanupFailure')
    Assert-Contract -Condition ($cleanupFailure.NativeExitCode -eq 4) `
        -Message 'Cleanup failure native exit code must be 4.'
    $cleanupFailureReceipt = Get-Receipt -Run $cleanupFailure
    Assert-Contract -Condition ($cleanupFailureReceipt.status -ceq 'infrastructure_error') `
        -Message 'Cleanup failure must be infrastructure_error.'
    Assert-Contract -Condition ($cleanupFailureReceipt.cleanup.reason -ceq 'owner_marker_mismatch') `
        -Message 'Cleanup failure must retain the ownership mismatch.'
    Assert-Contract -Condition (Test-Path -LiteralPath (Join-Path $repositoryRoot "$($cleanupFailureReceipt.runDirectory)/scratch")) `
        -Message 'Runner must refuse to delete a mismatched owned directory.'
    Assert-Contract -Condition ($cleanupFailureReceipt.lock.cleanup.released -eq $true) `
        -Message 'Cleanup failure must still release the shared lock.'

    $receiptFailure = Invoke-Runner -Label 'receipt-failure' -Arguments @(
        '-Command', 'Contract',
        '-ContractScenario', 'ReceiptFailure',
        '-TimeoutSeconds', '30',
        '-EvidenceRoot', $runsRelativeRoot)
    $scenarioNames.Add('ReceiptFailure')
    Assert-Contract -Condition ($receiptFailure.NativeExitCode -eq 4) `
        -Message 'Receipt failure native exit code must be 4.'
    Assert-Contract -Condition ($receiptFailure.Envelope.status -ceq 'infrastructure_error') `
        -Message 'Receipt failure must emit an infrastructure fallback.'
    Assert-Contract -Condition ($receiptFailure.Envelope.error.code -ceq 'receipt_write_failed') `
        -Message 'Receipt failure must retain its error code.'
    Assert-Contract -Condition ($null -eq $receiptFailure.Envelope.receipt) `
        -Message 'Receipt failure cannot claim a receipt exists.'
    $receiptFailureRun = Join-Path (Join-Path $repositoryRoot $runsRelativeRoot) ([string]$receiptFailure.Envelope.runId)
    Assert-Contract -Condition (@(Get-ChildItem -LiteralPath $receiptFailureRun -Filter 'receipt.json.tmp-*' -Force).Count -eq 0) `
        -Message 'Atomic receipt failure must remove its temporary file.'

    # A timed holder can finish before a cold contender even starts. Keep the production
    # lock open in this process for the entire synchronous contender invocation instead.
    $contentionRunId = "$suiteId-contention-holder"
    $contentionLock = $null
    $contentionCleanup = $null
    try {
        $contentionLock = & $harnessModule {
            param($root, $runId)
            Enter-JetExclusiveLock -RepositoryRoot $root -RunId $runId -Command 'Contract' -WaitSeconds 0
        } $repositoryRoot $contentionRunId
        Assert-Contract -Condition $contentionLock.Acquired -Message 'Contention holder must acquire the production lock.'
        $contentionState = Get-Content -LiteralPath $holderPath -Raw -Encoding utf8 | ConvertFrom-Json
        Assert-Contract -Condition ($contentionState.processId -eq $PID -and $contentionState.runId -ceq $contentionRunId) `
            -Message 'Contention holder must publish its exact process and run identity.'

        $contender = Invoke-Runner -Label 'lock-contender' -Arguments @(
            '-Command', 'Contract',
            '-ContractScenario', 'Normal',
            '-WaitSeconds', '0',
            '-TimeoutSeconds', '30',
            '-EvidenceRoot', $runsRelativeRoot)
        $scenarioNames.Add('LockBusy')
        Assert-Contract -Condition ($contender.NativeExitCode -eq 2) -Message 'Lock contender native exit code must be 2.'
        $contenderReceipt = Get-Receipt -Run $contender
        Assert-CommonReceipt -Receipt $contenderReceipt -ExpectedStatus 'blocked'
        Assert-Contract -Condition ($contenderReceipt.error.code -ceq 'exclusive_lock_busy') `
            -Message 'Lock contender must report exclusive_lock_busy.'
        Assert-Contract -Condition ($contenderReceipt.lock.holder.processId -eq $PID) `
            -Message 'Lock contender must report the exact holder PID.'
        Assert-Contract -Condition ($contenderReceipt.lock.holder.runId -ceq $contentionRunId) `
            -Message 'Lock contender must report the exact holder run id.'
    }
    finally {
        if ($null -ne $contentionLock -and $contentionLock.Acquired) {
            $contentionCleanup = & $harnessModule {
                param($lock, $runId)
                Exit-JetExclusiveLock -Lock $lock -RunId $runId
            } $contentionLock $contentionRunId
        }
    }
    Assert-Contract -Condition ($contentionCleanup.status -ceq 'passed' -and $contentionCleanup.released `
            -and $contentionCleanup.holderRemoved) -Message 'Contention holder must release the production lock and marker.'
    Assert-Contract -Condition (-not (Test-Path -LiteralPath $holderPath)) `
        -Message 'Contention holder marker must be absent after release.'

    $holder = Start-LockHolder -Label 'lock-holder'
    try {
        # Ownership identity was checked while the parent held the lock above.
        # A completed runner's receipt is durable evidence; polling its short-lived marker is not.
        $scenarioNames.Add('HoldLockLifecycle');
        Assert-Contract -Condition $holder.WaitForExit(30000) -Message 'Lock holder did not exit within its bound.'
        $holderStdout = $holder.StandardOutput.ReadToEnd()
        $holderStderr = $holder.StandardError.ReadToEnd()
        Assert-Contract -Condition ($holder.ExitCode -eq 0) -Message 'Lock holder must exit 0.'
        Assert-Contract -Condition ([string]::IsNullOrEmpty($holderStderr)) -Message 'Lock holder runner stderr must be empty.'
        $holderEnvelope = $holderStdout.Trim() | ConvertFrom-Json -Depth 20
        Assert-Contract -Condition ($holderEnvelope.status -ceq 'passed') -Message 'Lock holder must pass.'
        $holderReceipt = Get-Receipt -Run ([pscustomobject]@{ Label = 'lock-holder'; Envelope = $holderEnvelope })
        Assert-CommonReceipt -Receipt $holderReceipt -ExpectedStatus 'passed'
        Assert-Contract -Condition ($holderReceipt.lock.acquired -and $holderReceipt.lock.cleanup.released `
                -and $holderReceipt.lock.cleanup.holderRemoved) `
            -Message 'HoldLock receipt must prove acquisition, release, and owner marker removal.'
    }
    finally {
        if (-not $holder.HasExited) {
            $holder.Kill($true)
            [void]$holder.WaitForExit(10000)
        }
        $holder.Dispose()
    }

    Assert-Contract -Condition (-not (Test-Path -LiteralPath $holderPath)) `
        -Message 'Holder marker must be absent after release.'
    $reacquired = Invoke-Runner -Label 'lock-reacquired' -Arguments @(
        '-Command', 'Contract',
        '-ContractScenario', 'Normal',
        '-TimeoutSeconds', '30',
        '-EvidenceRoot', $runsRelativeRoot)
    $scenarioNames.Add('LockReacquired')
    Assert-Contract -Condition ($reacquired.NativeExitCode -eq 0) -Message 'Lock must be reacquirable.'
    $reacquiredReceipt = Get-Receipt -Run $reacquired
    Assert-CommonReceipt -Receipt $reacquiredReceipt -ExpectedStatus 'passed'

    $completedUtc = [DateTime]::UtcNow
    $summary = [ordered]@{
        schemaVersion = 1
        ok = $true
        status = 'passed'
        suiteId = $suiteId
        startedUtc = $startedUtc.ToString('O')
        completedUtc = $completedUtc.ToString('O')
        durationSeconds = [Math]::Round(($completedUtc - $startedUtc).TotalSeconds, 3)
        assertions = $assertionCount
        scenarios = @($scenarioNames)
        evidenceRoot = $suiteRelativeRoot
        privateData = [ordered]@{ pathInspected = $false }
    }
    [IO.File]::WriteAllText(
        (Join-Path $suiteRoot 'summary.json'),
        ($summary | ConvertTo-Json -Depth 10) + "`n",
        $utf8)
    [Console]::Out.WriteLine(($summary | ConvertTo-Json -Depth 10 -Compress))
    exit 0
}
catch {
    $completedUtc = [DateTime]::UtcNow
    $summary = [ordered]@{
        schemaVersion = 1
        ok = $false
        status = 'failed'
        suiteId = $suiteId
        startedUtc = $startedUtc.ToString('O')
        completedUtc = $completedUtc.ToString('O')
        durationSeconds = [Math]::Round(($completedUtc - $startedUtc).TotalSeconds, 3)
        assertions = $assertionCount
        scenarios = @($scenarioNames)
        evidenceRoot = $suiteRelativeRoot
        firstRed = [ordered]@{
            type = $_.Exception.GetType().Name
            message = $_.Exception.Message.Replace($repositoryRoot, '<repo>', [StringComparison]::OrdinalIgnoreCase)
            scriptStackTrace = $_.ScriptStackTrace.Replace($repositoryRoot, '<repo>', [StringComparison]::OrdinalIgnoreCase)
        }
        privateData = [ordered]@{ pathInspected = $false }
    }
    [IO.File]::WriteAllText(
        (Join-Path $suiteRoot 'summary.json'),
        ($summary | ConvertTo-Json -Depth 10) + "`n",
        $utf8)
    [Console]::Out.WriteLine(($summary | ConvertTo-Json -Depth 10 -Compress))
    exit 1
}
