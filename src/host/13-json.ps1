# ---------------------------------------------------------------- JSON out (same result on PowerShell 5.1 and 7)
function JS([string]$s) {
    if ($null -eq $s) { return '""' }
    if ($s -notmatch '[\x00-\x1f"\\  ]') { return '"' + $s + '"' }
    $s = $s.Replace('\', '\\').Replace('"', '\"').Replace("`r", '\r').Replace("`n", '\n').Replace("`t", '\t')
    $s = [regex]::Replace($s, '[\x00-\x1f  ]', { param($m) '\u{0:x4}' -f [int][char]$m.Value })
    return '"' + $s + '"'
}
function To-Json($o, [int]$depth = 0) {
    if ($null -eq $o) { return 'null' }
    if ($depth -gt 14) { return 'null' }
    if ($o -is [string]) { return (JS $o) }
    if ($o -is [bool]) { if ($o) { return 'true' } else { return 'false' } }
    if ($o -is [int] -or $o -is [long] -or $o -is [int16] -or $o -is [byte] -or $o -is [uint32] -or $o -is [uint64] -or $o -is [uint16] -or $o -is [decimal]) { return ([string]::Format([System.Globalization.CultureInfo]::InvariantCulture, '{0}', $o)) }
    if ($o -is [double] -or $o -is [single]) { if ([double]::IsNaN($o) -or [double]::IsInfinity($o)) { return 'null' }; return ([string]::Format([System.Globalization.CultureInfo]::InvariantCulture, '{0:R}', [double]$o)) }
    if ($o -is [datetime]) { return (JS $o.ToString('s')) }
    if ($o -is [System.Collections.IDictionary]) {
        $sb = New-Object System.Collections.Generic.List[string]
        foreach ($k in @($o.Keys)) { $sb.Add((JS "$k") + ':' + (To-Json $o[$k] ($depth + 1))) }
        return '{' + ($sb -join ',') + '}'
    }
    if ($o -is [System.Collections.IEnumerable]) {
        $sb = New-Object System.Collections.Generic.List[string]
        foreach ($x in $o) { $sb.Add((To-Json $x ($depth + 1))) }
        return '[' + ($sb -join ',') + ']'
    }
    $props = @($o.PSObject.Properties | Where-Object { $_.MemberType -eq 'NoteProperty' })
    if ($props.Count) {
        $sb = New-Object System.Collections.Generic.List[string]
        foreach ($p in $props) { $sb.Add((JS $p.Name) + ':' + (To-Json $p.Value ($depth + 1))) }
        return '{' + ($sb -join ',') + '}'
    }
    return (JS "$o")
}

