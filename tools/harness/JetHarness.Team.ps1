using namespace System.IO

# 只比較交辦範圍、各自回報和 Context 已取得的相對路徑。分工資料不提供讀檔或執行命令的權限。
function ConvertTo-JetTeamPath {
    param($Value)
    if ($Value -isnot [string]) { throw 'path' }
    $path = $Value.Replace('\', '/')
    if ($path -notmatch '^(?:(?:src|tools|docs|\.agents|\.claude|\.codex)/.+|AGENTS\.md|CLAUDE\.md|GEMINI\.md|\.github/copilot-instructions\.md)$' -or
        $path -match '[\x00-\x1f<>:"|?*]|//|/$|[. ](/|$)|(^|/)\.git(/|$)') { throw 'path' }
    return $path
}

function Get-JetTeamReview {
    param([string] $Json, [string[]] $Changed, [bool] $Available)

    $findings = [Collections.Generic.List[object]]::new()
    $members = @{}
    $owners = @{}
    $reports = @{}
    try {
        $team = ConvertFrom-Json -InputObject $Json -AsHashtable -Depth 8 -NoEnumerate -ErrorAction Stop
        if ($team -isnot [Collections.IDictionary] -or $team['phase'] -isnot [string] -or
            $team['phase'] -cnotin @('plan', 'integrate', 'precommit') -or
            $team['members'] -isnot [array] -or $team.members.Count -eq 0) { throw 'team' }
        foreach ($member in $team.members) {
            if ($member -isnot [Collections.IDictionary] -or $member['id'] -isnot [string] -or
                $member.id -notmatch '^[\p{L}\p{N}_-]{1,64}$' -or $members.ContainsKey($member.id) -or
                $member['writes'] -isnot [array]) { throw 'member' }
            $id = $member.id
            $members[$id] = $member
            foreach ($value in $member.writes) {
                $path = ConvertTo-JetTeamPath $value
                if ($owners.ContainsKey($path) -and $owners[$path] -ne $id) {
                    $findings.Add(@{ code='write_conflict'; path=$path; member=$id; owner=$owners[$path] })
                } else { $owners[$path] = $id }
            }
        }
        foreach ($member in $team.members) {
            $id = $member.id
            if ($member.Contains('uses') -and $member.uses -isnot [array]) { throw 'uses' }
            foreach ($value in $member['uses']) {
                $path = ConvertTo-JetTeamPath $value
                if ($owners.ContainsKey($path) -and $owners[$path] -ne $id) {
                    $findings.Add(@{ code='shared_dependency'; path=$path; member=$id; owner=$owners[$path] })
                }
            }
            if ($team.phase -ceq 'plan') { continue }
            if ($member['changed'] -isnot [array] -or $member['result'] -isnot [string] -or
                $member.result -cnotin @('passed','failed','blocked','not_run')) {
                $findings.Add(@{ code='missing_report'; member=$id })
            } elseif ($member.result -cne 'passed') {
                $findings.Add(@{ code=$member.result; member=$id })
            }
            if ($member['changed'] -isnot [array]) { continue }
            foreach ($value in $member.changed) {
                $path = ConvertTo-JetTeamPath $value
                if ($owners[$path] -ne $id) {
                    $findings.Add(@{ code='unassigned_write'; path=$path; member=$id })
                }
                $reports[$path] = $id
            }
        }
        if (-not $Available) {
            $findings.Add(@{ code='workspace_unknown' })
        } elseif ($team.phase -ceq 'plan') {
            foreach ($path in $Changed) {
                if ($owners.ContainsKey($path)) {
                    $findings.Add(@{ code='existing_change'; path=$path; member=$owners[$path] })
                }
            }
        } else {
            $observed = [Collections.Generic.HashSet[string]]::new($Changed, [StringComparer]::OrdinalIgnoreCase)
            foreach ($path in $observed) {
                if (-not $reports.ContainsKey($path)) { $findings.Add(@{ code='unreported_change'; path=$path }) }
            }
            foreach ($path in $reports.Keys) {
                if (-not $observed.Contains($path)) { $findings.Add(@{ code='change_not_visible'; path=$path; member=$reports[$path] }) }
            }
        }
        if ($team.phase -ceq 'precommit') {
            $review = $team['review']
            if ($review -isnot [Collections.IDictionary]) { $review = @{} }
            $by = $review['by']
            if ($by -isnot [string] -or -not $members.ContainsKey($by) -or $members[$by].writes.Count -ne 0 -or
                $members[$by]['changed'] -isnot [array] -or $members[$by].changed.Count -ne 0) {
                $findings.Add(@{ code='review_not_independent' })
            }
            foreach ($item in 'plan','diff','results','notRun') {
                if ($review[$item] -isnot [bool] -or -not $review[$item]) {
                    $findings.Add(@{ code='review_incomplete'; field=$item })
                }
            }
        }
        return @{ status='observed'; phase=$team.phase; findings=$findings.ToArray() }
    } catch {
        # 解析錯誤可能帶有輸入原文。
        return @{ status='invalid'; findings=@() }
    }
}
