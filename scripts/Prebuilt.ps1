#requires -Version 7.2
[CmdletBinding()]
param(
    [switch]$StageUnity,
    [string]$WarudoSdk
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$root = Split-Path $PSScriptRoot
$dest = "$root/prebuilt"
$unity = "$root/integrations/unity"
$package = "$unity/io.dregg.vmb.face"
$warudo = "$root/integrations/warudo/VmbFaceTracking"
$manifest = Get-Content "$root/release.json" -Raw | ConvertFrom-Json -AsHashtable
$c = $manifest.components
$vmb = ([xml](Get-Content "$root/Directory.Build.props" -Raw)).SelectSingleNode('//VersionPrefix').InnerText
$uv = (Get-Content "$package/package.json" -Raw | ConvertFrom-Json).version
$plugin = Get-Content "$warudo/VmbFaceTracking.cs" -Raw
$wv = [regex]::Match($plugin,'\bVersion = "([^"]+)"').Groups[1].Value
foreach ($v in $vmb,$uv,$wv) {
    if ($v -notmatch '^\d+\.\d+\.\d+$') { throw "Invalid version $v" }
}
$shared = "$package/Editor/Shared/FaceProfile.cs"
if (!(Get-Content "$warudo/BuildReceiver.cs" -Raw).Contains("ModVersion = ""$wv""")) { throw 'Mod and Plugin versions differ' }
if (!(Get-Content $shared -Raw).Contains("CurrentVersion = $($manifest.compatibility.faceProfile);") -or
    !(Get-Content "$root/src/VrMocapBox.Adapters.Vmb/VmbAddresses.cs" -Raw).Contains("Version = ""$($manifest.compatibility.vmbProtocol)"";")) {
    throw 'Review release.json compatibility'
}
function Normalize-Source([string]$Text) { $Text.Replace("`r`n","`n") }
function Get-SourceHash($Paths) {
    $lines = foreach ($file in $Paths) { Normalize-Source ([IO.File]::ReadAllText($file)) }
    [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes(($lines -join [char]0))))
}
$inputs = foreach ($name in 'VmbFaceTracking.cs','FaceAsset.cs','FaceStream.cs','InputMapping.cs','FaceDriver.cs','VmbFaceTracking.json','BuildReceiver.cs','Build.ps1') { "$warudo/$name" }
$inputs += $shared
$inputs += "$package/Editor/Shared/Vrcft.cs"
$sourceHash = Get-SourceHash $inputs
$mod = "$dest/VmbFaceTracking.warudo"
if ($WarudoSdk) {
    $sdk = (Resolve-Path $WarudoSdk).Path
    $mod = "$sdk/Output/VmbFaceTracking.warudo"
    foreach ($file in $inputs) {
        $name = Split-Path $file -Leaf
        $folder = switch ($name) {
            'BuildReceiver.cs' { 'Editor' }
            'VmbFaceTracking.json' { 'VmbFaceTracking/Localizations' }
            default { 'VmbFaceTracking' }
        }
        if ($name -eq 'Build.ps1') { continue }
        $copy = "$sdk/Assets/$folder/$name"
        if ((Get-SourceHash $file) -ne (Get-SourceHash $copy) -or (Get-Item $copy).LastWriteTimeUtc -gt (Get-Item $mod).LastWriteTimeUtc) {
            throw "Rebuild Warudo SDK output for $name"
        }
    }
}
$header = [Text.Encoding]::ASCII.GetString([IO.File]::ReadAllBytes($mod),0,220)
if (!$header.StartsWith('UMOD') -or !$header.Contains("VmbFaceTracking$([char]$wv.Length)$wv$([char]17)VMB Face Tracking")) {
    throw 'Unexpected Warudo Mod name/version. Check uMod metadata.'
}
$folder = if ($StageUnity) { "$root/artifacts/unity" } else { $dest }
$zip = if ($StageUnity) { "$folder/io.dregg.vmb.face-$uv.zip" } else { "$folder/io.dregg.vmb.face.zip" }
$installer = [IO.Path]::ChangeExtension($zip,'unitypackage')
$archive = [IO.Compression.ZipFile]::OpenRead($zip)
try {
    $files = @(Get-ChildItem $package -Recurse -File)
    if ($files.Count -ne $archive.Entries.Count) { throw 'Unexpected Unity ZIP contents' }
    foreach ($file in $files) {
        $name = [IO.Path]::GetRelativePath($package,$file.FullName).Replace('\','/')
        $entry = $archive.GetEntry($name)
        if (!$entry) { throw "Missing $name" }
        $reader = [IO.StreamReader]::new($entry.Open())
        try {
            if ((Normalize-Source $reader.ReadToEnd()) -cne (Normalize-Source ([IO.File]::ReadAllText($file.FullName)))) {
                throw "Stale Unity ZIP entry $name"
            }
        } finally { $reader.Dispose() }
    }
} finally { $archive.Dispose() }
$script = tar -xOf $installer e4a5dda7cebc7114bafdc6e43365a799/asset
$expected = (Get-Content "$unity/FaceInstaller.cs.template" -Raw).Replace('__VERSION__',$uv).Replace('__DATA__',[Convert]::ToBase64String([IO.File]::ReadAllBytes($zip)))
if ($LASTEXITCODE -or (Normalize-Source ($script -join [char]10)).TrimEnd() -cne (Normalize-Source $expected).TrimEnd()) {
    throw 'Installer does not match ZIP and template'
}
$actual = [ordered]@{
    vmb = @{ version = $vmb }
    warudo = [ordered]@{ version = $wv; workshopId = $c.warudo.workshopId; sourceHash = $sourceHash; sha256 = (Get-FileHash $mod).Hash }
    unity = [ordered]@{ version = $uv; zipHash = (Get-FileHash $zip).Hash; installerHash = (Get-FileHash $installer).Hash }
}
foreach ($component in $actual.Keys) {
    if (($component -eq 'unity' -and $StageUnity) -or ($component -eq 'warudo' -and $WarudoSdk)) { continue }
    foreach ($key in $actual[$component].Keys) {
        if ($actual[$component][$key] -cne $c[$component][$key]) { throw "Check release.json $component.$key" }
    }
}
if ($StageUnity -or $WarudoSdk) {
    if ($WarudoSdk) { Copy-Item $mod "$dest/VmbFaceTracking.warudo" -Force }
    if ($StageUnity) {
        Copy-Item $zip "$dest/io.dregg.vmb.face.zip" -Force
        Copy-Item $installer "$dest/io.dregg.vmb.face.unitypackage" -Force
    }
    $manifest.components = $actual
    $manifest | ConvertTo-Json -Depth 5 | Set-Content "$root/release.json"
}
Write-Host "VMB $vmb / Warudo $wv / Unity $uv"
