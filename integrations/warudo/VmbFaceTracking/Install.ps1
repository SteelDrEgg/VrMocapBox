param(
    [string]$Data = "${env:ProgramFiles(x86)}/Steam/steamapps/common/Warudo/Warudo_Data/StreamingAssets",
    [string]$Sdk,
    [switch]$Smoke,
    [switch]$EmbedProbe,
    [switch]$EyeProbe
)
$ErrorActionPreference = 'Stop'
$parts = @('VmbFaceTracking.cs','FaceStream.cs','../../unity/io.dregg.vmb.face/Editor/Shared/FaceProfile.cs','FaceDriver.cs','FaceAsset.cs')
if ($Smoke) { $parts += 'AssetSmoke.cs' }
if (@($Smoke, $EmbedProbe, $EyeProbe).Where({ $_ }).Count -gt 1) { throw 'Choose one probe' }
if ($EmbedProbe) { $parts += 'EmbedProbe.cs' }
if ($EyeProbe) { $parts += 'EyeProbe.cs' }
$files = $parts | ForEach-Object { Join-Path $PSScriptRoot $_ }
if ($Sdk) {
    $assets = Join-Path $Sdk Assets
    if (!(Test-Path "$assets/Warudo")) { throw "Missing Warudo SDK in $Sdk" }
    if (Test-Path "$assets/VmbReceiver.cs") { throw 'Move the old VmbReceiver.cs out of Assets first.' }
    Copy-Item $files -Destination $assets
    $entry = Join-Path $assets VmbFaceTracking.cs
    [IO.File]::WriteAllText($entry, "#define VMB_PROBE`n" + [IO.File]::ReadAllText($entry))
    return
}
if (!(Test-Path "$Data/Playground")) { throw "Missing Playground in $Data" }
foreach ($entry in 'Playground/VmbReceiver.cs','Plugins/VmbReceiver.warudo','Plugins/VmbFaceTracking.warudo') {
    if (Test-Path "$Data/$entry") { throw "Move $entry out of Warudo before installing Playground sources." }
}
New-Item -ItemType Directory -Force "$Data/VmbFaceTracking" | Out-Null
Copy-Item "$PSScriptRoot/Profiles/EggSalt.json" "$Data/VmbFaceTracking/EggSalt.json"
# One write so Playground only sees a complete set of sources.
$source = ($files | ForEach-Object { Get-Content $_ -Raw -Encoding utf8 }) -join "`n"
[IO.File]::WriteAllText((Join-Path $Data Playground/VmbFaceTracking.cs), "#define VMB_PROBE`n" + $source)
