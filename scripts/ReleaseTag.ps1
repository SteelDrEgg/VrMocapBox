function Get-ReleaseNumber([string]$Name) {
    # Version orders a legacy monthly sequence N before day N's first release.
    if ($Name -cmatch '^release-(20[0-9]{2})\.(0[1-9]|1[0-2])\.([1-9][0-9]*)\z') {
        return [version]::new($Matches[1], $Matches[2], $Matches[3])
    }
    if ($Name -cmatch '^release-(20[0-9]{2})\.(0[1-9]|1[0-2])\.([0-9]{2})\.([1-9][0-9]*)\z') {
        $day = [int]$Matches[3]
        if ($day -ge 1 -and $day -le [datetime]::DaysInMonth($Matches[1], $Matches[2])) {
            return [version]::new($Matches[1], $Matches[2], $day, $Matches[4])
        }
    }
    throw "Invalid release tag $Name. Expected release-YYYY.MM.DD.N or release-YYYY.MM.N."
}
