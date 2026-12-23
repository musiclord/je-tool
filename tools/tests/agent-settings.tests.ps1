using namespace System.IO

function Invoke-JetAgentSettingsTests([string] $RepositoryRoot) {
    function Test-SharedHook($Events, $EventName, $Command, $Matcher = $null) {
        if ($null -eq $Events -or $Events[$EventName] -isnot [array]) { return $false }
        foreach ($group in $Events[$EventName]) {
            if ($group['matcher'] -is [array] -or $group['matcher'] -cne $Matcher -or $group['hooks'] -isnot [array]) { continue }
            foreach ($hook in $group['hooks']) {
                if ($hook['type'] -isnot [string] -or $hook['command'] -isnot [string]) { continue }
                if ($hook['type'] -ceq 'command' -and $hook['command'] -ceq $Command) { return $true }
            }
        }
        return $false
    }

    $claude = [File]::ReadAllText((Join-Path $RepositoryRoot '.claude/settings.json')) | ConvertFrom-Json -AsHashtable
    $codex = [File]::ReadAllText((Join-Path $RepositoryRoot '.codex/hooks.json')) | ConvertFrom-Json -AsHashtable
    $claudeCommand = 'pwsh -NoProfile -NonInteractive -File "${CLAUDE_PROJECT_DIR}/.agents/hooks/<script>"'
    $codexCommand = 'pwsh -NoProfile -NonInteractive -Command "& (Join-Path (git rev-parse --show-toplevel) ''.agents/hooks/<script>'')"'
    $shared = @{ SessionStart = 'session-context.ps1'; Stop = 'verification-debt.ps1' }
    foreach ($eventName in $shared.Keys) {
        $scriptName = $shared[$eventName]
        $matcher = if ($eventName -ceq 'SessionStart') { 'startup|resume' }
        Check -Condition (Test-SharedHook $claude['hooks'] $eventName $claudeCommand.Replace('<script>', $scriptName)) `
            -Message "Claude Code 的 $eventName 必須以 command 執行共用的 $scriptName。"
        Check -Condition (Test-SharedHook $codex['hooks'] $eventName $codexCommand.Replace('<script>', $scriptName) $matcher) `
            -Message "Codex 的 $eventName 必須依指定的 matcher 以 command 執行共用的 $scriptName。"
    }
    Check -Condition ($claude['env']['CLAUDE_CODE_SUBAGENT_MODEL'] -ceq 'claude-opus-5-6') -Message 'Claude Code 的子代理模型必須固定為 claude-opus-5-6。'
    Check -Condition ($claude['env']['CLAUDE_CODE_SUBAGENT_EFFORT'] -ceq 'high') -Message 'Claude Code 的子代理預設推理強度必須是 high。'
    $launch = [File]::ReadAllText((Join-Path $RepositoryRoot '.claude/launch.json')) | ConvertFrom-Json -AsHashtable
    Check -Condition (@($launch['configurations'] | Where-Object { $_['port'] -eq 4244 }).Count -eq 0) `
        -Message 'Claude 的預覽清單不能列出 4244，那是使用者在 Codex 檢查畫面的主機。'

    $notice = $claudeCommand.Replace('<script>', 'managed-doc-notice.ps1')
    Check -Condition (Test-SharedHook $claude['hooks'] 'PostToolUse' $notice 'Edit|Write') `
        -Message 'Claude Code 的 PostToolUse 必須在 Edit 與 Write 後執行 managed-doc-notice.ps1。'

    $wrongEvent = @{ Stop = @(@{ hooks = @(@{ type = 'command'; command = $notice }); matcher = 'Edit|Write' }) }
    Check -Condition (-not (Test-SharedHook $wrongEvent 'PostToolUse' $notice 'Edit|Write')) `
        -Message '檢查必須辨認掛在其他事件的腳本。'
    $wrongEvent.Stop[0].hooks[0].type = 'prompt'
    Check -Condition (-not (Test-SharedHook $wrongEvent 'Stop' $notice 'Edit|Write')) `
        -Message '檢查必須辨認類型不是 command 的設定。'

    $gitActions = 'add -A', 'add --all', 'add -u', 'add --update', 'add .', 'write-tree', 'stash --all', 'stash -a'
    $requiredDeny = @(
        foreach ($shell in 'Bash', 'PowerShell') {
            "$shell(dotnet test *)"
            foreach ($action in $gitActions) {
                "$shell(git $action *)"
                "$shell(git * $action *)"
                "$shell(git * $action)"
            }
        }
        foreach ($folder in 'test-case', 'temporary-test-case', 'legacy-parity-work', 'private', 'real-case', 'customer-data') {
            "Edit(/data/$folder/**)"
        }
        'Edit(/docs/jet-template-v1.html)'
        'Edit(/docs/jet-template-v2.html)'
    )
    foreach ($entry in $requiredDeny) {
        Check -Condition ($claude['permissions']['deny'] -ccontains $entry) -Message "Claude Code 的 permissions.deny 缺少 $entry。"
    }

    # 會改變 Git 狀態或遠端的命令，執行前一律先問使用者。
    foreach ($shell in 'Bash', 'PowerShell') {
        foreach ($action in 'commit', 'push', 'remote', 'reset', 'checkout', 'restore', 'clean', 'stash', 'add') {
            foreach ($entry in "$shell(git $action *)", "$shell(git * $action *)", "$shell(git * $action)") {
                Check -Condition ($claude['permissions']['ask'] -ccontains $entry) -Message "Claude Code 的 permissions.ask 缺少 $entry。"
            }
        }
        foreach ($action in 'stage', 'switch', 'rm', 'update-index', 'merge', 'rebase', 'pull', 'cherry-pick', 'revert') {
            Check -Condition ($claude['permissions']['ask'] -ccontains "$shell(git $action *)") -Message "Claude Code 的 permissions.ask 缺少 $shell(git $action *)。"
        }
    }

    # 只讀目前每個參數各占一行的規則。範例和註解都不能代替 pattern 或 decision。
    function Get-ForbiddenPatterns([string] $Rules) {
        foreach ($rule in [regex]::Matches($Rules, '(?m)^prefix_rule\(\r?\n(?:[ \t][^\n]*\n)+\)\r?$')) {
            if ($rule.Value -cmatch '(?m)^[ \t]+decision\s*=\s*"forbidden",\r?$' -and
                $rule.Value -cmatch '(?m)^[ \t]+pattern\s*=\s*(\[.*\]),\r?$') {
                $Matches[1]
            }
        }
    }
    $rules = [File]::ReadAllText((Join-Path $RepositoryRoot '.codex/rules/jet.rules'))
    $forbidden = @(Get-ForbiddenPatterns $rules)
    foreach ($pattern in @(
        '["git", "add", ["-A", "--all", "-u", "--update", "."]]'
        '["git", "write-tree"]'
        '["git", "stash", ["--all", "-a"]]'
        '["dotnet", "test"]'
    )) {
        Check -Condition ($forbidden -ccontains $pattern) -Message "Codex 的 $pattern 必須在同一條 prefix_rule 內指定 forbidden。"
    }
    $weakened = ([regex]'(?m)^[ \t]+decision\s*=\s*"forbidden"').Replace($rules, '    decision = "prompt"', 1)
    $remaining = @(Get-ForbiddenPatterns $weakened)
    Check -Condition ($remaining.Count -eq ($forbidden.Count - 1) -and $remaining -cnotcontains $forbidden[0]) `
        -Message '只放寬一條禁令時，其他規則的 forbidden 不能讓它通過。'

    function Get-SubagentDefaults([string] $Config) {
        $defaults = @{}
        $inAgents = $false
        foreach ($line in $Config -split '\r?\n') {
            $setting = ($line -split '#', 2)[0].Trim()
            if ($setting.StartsWith('[')) { $inAgents = $setting -ceq '[agents]' }
            elseif ($inAgents -and $setting -cmatch '^(default_subagent_model|default_subagent_reasoning_effort)\s*=\s*"([^"]+)"$') {
                $defaults.Add($Matches[1], $Matches[2])
            }
        }
        return $defaults
    }
    $config = [File]::ReadAllText((Join-Path $RepositoryRoot '.codex/config.toml'))
    $defaults = Get-SubagentDefaults $config
    Check -Condition ($defaults['default_subagent_model'] -ceq 'gpt-6.3-astra') -Message 'Codex 的 [agents] 預設子代理模型必須是 gpt-6.3-astra。'
    Check -Condition ($defaults['default_subagent_reasoning_effort'] -ceq 'max') -Message 'Codex 的 [agents] 預設子代理推理強度必須是 max。'
    $wrongTable = Get-SubagentDefaults $config.Replace('[agents]', '[other]')
    $wrongEffort = Get-SubagentDefaults $config.Replace('"max"', '"high"')
    Check -Condition ($wrongTable.Count -eq 0) -Message '其他表內的同名設定不能當作 [agents] 的設定。'
    Check -Condition ($wrongEffort['default_subagent_reasoning_effort'] -ceq 'high') -Message '檢查必須讀出變更後的推理強度。'
}
