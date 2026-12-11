# 首次送審的測試與開發工具曾共用命名空間。發布副本只帶測試，讓名稱與實際用途一致。
param([Parameter(Mandatory)] [string] $TestRoot)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$encoding = [Text.UTF8Encoding]::new($false, $true)
function Update-TestSource([string] $Path, [string] $Original, [string] $Replacement) {
    $file = Join-Path $TestRoot $Path
    $source = $encoding.GetString([IO.File]::ReadAllBytes($file))
    if (-not $source.Contains($Original)) { throw "送審測試的原始內容與預期不符：$Path" }
    [IO.File]::WriteAllText($file, $source.Replace($Original, $Replacement), $encoding)
}

$fixture = 'JET.Tests/TestInfrastructure/TaiwanSme'
$application = 'JET.Tests/Application'
$infrastructure = 'JET.Tests/Infrastructure'
$fixtures = Get-ChildItem -LiteralPath (Join-Path $TestRoot $fixture) -File -Filter '*.cs'
foreach ($item in $fixtures) {
    Update-TestSource "$fixture/$($item.Name)" 'namespace Jet.Harness.TaiwanSme;' 'namespace JET.Tests.TestInfrastructure.TaiwanSme;'
}
Update-TestSource "$application/TaiwanSmeLargeCaseTests.cs" 'using Jet.Harness.TaiwanSme;' 'using JET.Tests.TestInfrastructure.TaiwanSme;'

# 保留測試字串中的實際字元，讓讀程式的人能辨別測試用的是哪一種空白或控制字元。
Update-TestSource "$application/WhitespaceAndCaseConsistencyTests.cs" ([char]0x00a0) '\u00a0'
Update-TestSource "$infrastructure/AccessTableReaderTests.cs" ([char]0x00a0) '\u00a0'
Update-TestSource "$infrastructure/DirectTemplateOverlayGeneratedRowTests.cs" ([char]0x000b) '\u000b'
Update-TestSource "$infrastructure/MappingMetadataCodecTests.cs" ([char]0x00a0) ' '

# 型別標註須和測試資料一致，篩選條件直接交給 Assert.Single。
Update-TestSource "$infrastructure/CompletenessAccountNameTests.cs" 'new (string, string?)[]' 'new (string, string)[]'
Update-TestSource "$application/CurrentPrincipalTests.cs" 'TheoryData<string?> UnusableUserFullNames' 'TheoryData<string> UnusableUserFullNames'
Update-TestSource "$application/CurrentPrincipalTests.cs" "        null,`n" ''
Update-TestSource "$application/CurrentPrincipalTests.cs" '    [MemberData(nameof(UnusableUserFullNames))]' "    [InlineData(null)]`n    [MemberData(nameof(UnusableUserFullNames))]"
Update-TestSource "$infrastructure/TextConditionLiteralMatchingTests.cs" 'async Task<string[]> Hits(string op)' 'async Task<string?[]> Hits(string op)'
Update-TestSource "$application/FormalReportRdeProjectionTests.cs" `
    ".Select(row => step41.Cell(row, step41DateColumn))`n            .Where(cell => !cell.IsEmpty()));" `
    ".Select(row => step41.Cell(row, step41DateColumn)),`n            cell => !cell.IsEmpty());"
