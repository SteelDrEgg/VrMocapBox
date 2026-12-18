param(
    [Parameter(Mandatory)][string]$Sdk,
    [switch]$EmbedProbe,
    [switch]$Test009,
    [string]$Unity = 'C:/Program Files/Unity/Hub/Editor/2021.3.45f2/Editor/Unity.exe'
)
$ErrorActionPreference = 'Stop'
if ($Test009 -and $EmbedProbe) { throw 'Use -Test009 only for the receiver.' }
function Set-TestVersion([string]$Source, [string]$Field) {
    $original = $Field + ' = "0.2.0"'
    if (!$Source.Contains($original)) { throw "Expected 0.2.0 in $Field. Review the upgrade fixture." }
    $Source.Replace($original, $Field + ' = "0.0.9"')
}
$Sdk = (Resolve-Path $Sdk).Path
$assets = "$Sdk/Assets"
if (Test-Path "$Sdk/Temp/UnityLockfile") {
    [IO.File]::Open("$Sdk/Temp/UnityLockfile", 'Open', 'ReadWrite', 'None').Dispose()
}
if (!(Test-Path "$assets/Packages/UMod/ExportSettings.asset") -or (Test-Path "$assets/VmbFaceTracking.cs") -or (Test-Path "$assets/VmbReceiver.cs") -or (Test-Path "$assets/VmbReceiver")) {
    throw 'Use a closed, dedicated Warudo SDK project without Playground sources.'
}
$name = if ($EmbedProbe) { 'VmbEmbedTest' } else { 'VmbFaceTracking' }
$mod = "$assets/$name"
New-Item -ItemType Directory -Force "$mod/Localizations","$assets/Editor" | Out-Null
Copy-Item "$PSScriptRoot/VmbFaceTracking.json" "$mod/Localizations/"
$parts = @('VmbFaceTracking.cs','FaceStream.cs','InputMapping.cs','../../unity/io.dregg.vmb.face/Editor/Shared/FaceProfile.cs','../../unity/io.dregg.vmb.face/Editor/Shared/Vrcft.cs','FaceDriver.cs','FaceAsset.cs')
if ($EmbedProbe) { $parts += 'EmbedProbe.cs' }
foreach ($part in $parts) {
    $source = [IO.File]::ReadAllText("$PSScriptRoot/$part")
    if ($Test009 -and $part -eq 'VmbFaceTracking.cs') {
        $source = Set-TestVersion $source 'Version'
    }
    if ($EmbedProbe) {
        # Keep the running Playground receiver and its scene bindings intact.
        $source = $source.Replace('VrMocapBox.Integrations','VrMocapBox.EmbedTest').
            Replace('877c5ef1-e01d-4514-b035-ff4560772967','ecda2176-11ca-40f1-8c7f-23adc692f619').
            Replace('3ca96d78-e57d-4291-b536-e9c4e81aab44','ca1438ea-d9ba-45af-9ee5-e73186552db8').
            Replace('VMB Face Tracking','VMB Embed Test')
    }
    [IO.File]::WriteAllText("$mod/$(Split-Path $part -Leaf)", $source)
}
$builder = [IO.File]::ReadAllText("$PSScriptRoot/BuildReceiver.cs")
if ($Test009) { $builder = Set-TestVersion $builder 'ModVersion' }
[IO.File]::WriteAllText("$assets/Editor/BuildReceiver.cs", $builder)
$log = "$Sdk/BuildReceiver.log"
$start = [DateTime]::UtcNow
$process = Start-Process $Unity -WindowStyle Hidden -Wait -PassThru -ArgumentList "-batchmode -quit -projectPath `"$Sdk`" -executeMethod BuildReceiver.$name -logFile `"$log`""
$file = Get-Item "$Sdk/Output/$name.warudo" -ErrorAction SilentlyContinue
if ($process.ExitCode -or !$file -or !$file.Length -or $file.LastWriteTimeUtc -lt $start) { throw "Build failed. See $log" }
$file.FullName
