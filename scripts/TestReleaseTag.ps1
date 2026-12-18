$ErrorActionPreference = 'Stop'
. "$PSScriptRoot/ReleaseTag.ps1"

$previous = [version]'0.0'
foreach ($suffix in '2026.02.32','2026.12.1','2026.12.09.1','2026.12.18','2026.12.18.1',
                    '2026.12.18.2','2026.12.18.10','2026.12.19.1','2027.01.01.1','2028.02.29.1') {
    $current = Get-ReleaseNumber "release-$suffix"
    if ($current -le $previous) { throw "Unexpected order for $suffix" }
    $previous = $current
}
foreach ($suffix in '2026.02.29.1','2026.04.31.1','2026.12.00.1','2026.12.1.1','2026.13.1',
                    '2026.12.0','2026.12.18.0','2026.12.18.01','2026.12.18.1.1') {
    try { $null = Get-ReleaseNumber "release-$suffix" }
    catch { if ($_.Exception.Message -like 'Invalid release tag *') { continue }; throw }
    throw "Unexpectedly accepted $suffix"
}
