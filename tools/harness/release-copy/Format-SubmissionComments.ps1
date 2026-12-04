# 僅在首次送審原始碼的副本套用已核對的註解修改。
[CmdletBinding()]
param([Parameter(Mandatory)] [string] $SourceRoot)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$plan = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'submission-comments.json') -Raw -Encoding utf8 | ConvertFrom-Json -AsHashtable
$encoding = [Text.UTF8Encoding]::new($false, $true)
$root = [IO.Path]::GetFullPath($SourceRoot)
$pending = [Collections.Generic.Dictionary[string,byte[]]]::new([StringComparer]::OrdinalIgnoreCase)
$sourceHash = [Security.Cryptography.IncrementalHash]::CreateHash('SHA256')
$resultHash = [Security.Cryptography.IncrementalHash]::CreateHash('SHA256')
try {
    foreach ($entry in $plan.files.GetEnumerator()) {
        $relative = $entry.Key
        if ($relative -cnotmatch '^(JET|tests)/' -or $relative -match '[:\\]|(^|/)\.\.(/|$)' -or
            [IO.Path]::GetExtension($relative) -notin '.cs', '.csproj', '.js', '.cjs', '.css', '.html') {
            throw "註解清單只接受送審原始碼的相對路徑：$relative"
        }
        $path = [IO.Path]::GetFullPath($relative, $root)
        $bytes = [IO.File]::ReadAllBytes($path)
        $pathBytes = $encoding.GetBytes($relative + [char]0)
        $sourceHash.AppendData($pathBytes)
        $sourceHash.AppendData([Security.Cryptography.SHA256]::HashData($bytes))
        # 解碼時保留 BOM，依 LF 分行後也保留原有的 CR。檔尾的換行也納入比對。
        $lines = $encoding.GetString($bytes).Split([char]10)
        $updated = [Collections.Generic.List[string]]::new()
        $next = 0
        foreach ($edit in $entry.Value) {
            $start = [int]$edit.line - 1
            if ($start -lt $next -or $start + $edit.before.Count -gt $lines.Length) {
                throw "註解清單的行號超出原檔範圍或與前一段重疊：$relative 第 $($edit.line) 行"
            }
            while ($next -lt $start) { $updated.Add($lines[$next++]) }
            foreach ($original in $edit.before) {
                if (-not [string]::Equals($lines[$next++], $original, [StringComparison]::Ordinal)) {
                    throw "註解原文與清單不符：$relative 第 $next 行"
                }
            }
            $updated.AddRange([string[]]$edit.after)
        }
        while ($next -lt $lines.Length) { $updated.Add($lines[$next++]) }
        $result = $encoding.GetBytes([string]::Join([char]10, $updated))
        $resultHash.AppendData($pathBytes)
        $resultHash.AppendData([Security.Cryptography.SHA256]::HashData($result))
        $pending.Add($path, $result)
    }
    if ([Convert]::ToHexString($sourceHash.GetHashAndReset()) -ne $plan.sourceSha256) {
        throw '註解清單與首次送審的原始檔不符。'
    }
    if ([Convert]::ToHexString($resultHash.GetHashAndReset()) -ne $plan.resultSha256) {
        throw '註解修改後的內容與逐處核對的結果不符。'
    }
}
finally {
    $sourceHash.Dispose()
    $resultHash.Dispose()
}
foreach ($change in $pending.GetEnumerator()) {
    [IO.File]::WriteAllBytes($change.Key, $change.Value)
}
