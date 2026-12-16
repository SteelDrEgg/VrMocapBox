#requires -Version 7.4
param(
    [Parameter(Mandatory)][string]$Tag,
    [Parameter(Mandatory)][string]$Repository,
    [string]$PreviousTag,
    [switch]$UseLocalBuild
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$PSNativeCommandUseErrorActionPreference = $true
Set-Location (Split-Path $PSScriptRoot)
function Get-ReleaseNumber([string]$Name) {
    if ($Name -cnotmatch '^release-(20\d\d)\.(0[1-9]|1[0-2])\.([1-9]\d*)$') { throw "Invalid release tag $Name" }
    [version]"$($Matches[1]).$($Matches[2]).$($Matches[3])"
}
$number = Get-ReleaseNumber $Tag
& "$PSScriptRoot/Prebuilt.ps1"
$c = (Get-Content release.json -Raw | ConvertFrom-Json).components
$reuse = $false
$changed = @('vmb','warudo','unity')
if ($PreviousTag -and $PreviousTag -notmatch '^v\d+\.\d+\.\d+$') {
    if ((Get-ReleaseNumber $PreviousTag) -ge $number) { throw 'Release number must increase' }
    git merge-base --is-ancestor "refs/tags/$PreviousTag" HEAD
    $old = (git show "refs/tags/${PreviousTag}:release.json" | ConvertFrom-Json).components
    $changed = @(foreach ($name in $changed) {
        if ([version]$c.$name.version -lt [version]$old.$name.version) { throw "$name version decreased" }
        if ($c.$name.version -ne $old.$name.version) { $name }
    })
    $reuse = 'vmb' -notin $changed
    if ($reuse) {
        $inputs = git diff --name-only "refs/tags/$PreviousTag" HEAD -- src third_party Directory.Build.props global.json build.ps1 ':(exclude)**/*.md'
        if ($inputs) { throw "Bump VMB version for $inputs" }
    }
    if ('warudo' -notin $changed -and ($old.warudo.sha256 -ne $c.warudo.sha256 -or $old.warudo.sourceHash -ne $c.warudo.sourceHash)) {
        throw 'Bump Warudo version'
    }
    if ('unity' -notin $changed -and ($old.unity.zipHash -ne $c.unity.zipHash -or $old.unity.installerHash -ne $c.unity.installerHash)) {
        throw 'Bump Unity version'
    }
}
$out = "artifacts/$Tag"
if (Test-Path $out) { throw "Use a clean output directory. $out already exists" }
New-Item -ItemType Directory $out | Out-Null
$app = "VrMocapBox-$($c.vmb.version)-win-x64.zip"
if ($reuse) {
    dotnet run --project integrations/warudo/VmbFaceTracking/Tests/ReceiverTests.csproj -c Release
    $previous = gh api "repos/$Repository/releases/tags/$PreviousTag" | ConvertFrom-Json
    $asset = @($previous.assets | Where-Object name -CEQ $app)
    if ($asset.Count -ne 1 -or $asset[0].digest -notmatch '^sha256:[a-f0-9]{64}$') {
        throw "Missing GitHub digest for $app"
    }
    gh release download $PreviousTag --repo $Repository --pattern $app --dir $out
    if ("sha256:$((Get-FileHash "$out/$app" -Algorithm SHA256).Hash)" -ne $asset[0].digest) {
        throw 'Previous VMB checksum mismatch'
    }
} else {
    if (!$UseLocalBuild) { & ./build.ps1 -Official }
    foreach ($exe in 'VrMocapBox.exe','vrmocapbox-cli.exe') {
        $version = (Get-Item "artifacts/win-x64/$exe").VersionInfo.ProductVersion.Split('+')[0]
        if ($version -ne $c.vmb.version) { throw "Unexpected $exe version $version" }
    }
    # Keep the existing top-level VrMocapBox directory inside the archive.
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $archive = [IO.Compression.ZipFile]::Open("$PWD/$out/$app",'Create')
    try {
        $base = (Resolve-Path artifacts/win-x64).Path
        foreach ($item in Get-ChildItem $base -Recurse -File -Exclude *.pdb) {
            $relative = [IO.Path]::GetRelativePath($base,$item.FullName).Replace('\','/')
            [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive,$item.FullName,"VrMocapBox/$relative")
        }
    } finally { $archive.Dispose() }
}
$unity = "io.dregg.vmb.face-$($c.unity.version)"
Copy-Item prebuilt/VmbFaceTracking.warudo $out
Copy-Item prebuilt/io.dregg.vmb.face.zip "$out/$unity.zip"
Copy-Item prebuilt/io.dregg.vmb.face.unitypackage "$out/$unity.unitypackage"
$url = "https://github.com/$Repository/releases/download/$Tag"
$workshop = ''
if ($c.warudo.workshopId) {
    if ($c.warudo.workshopId -notmatch '^\d+$') { throw 'Invalid Steam Workshop item ID' }
    $workshop = "[Steam Workshop](https://steamcommunity.com/sharedfiles/filedetails/?id=$($c.warudo.workshopId)) / "
}
@"
## Downloads

| Component | Version | Download |
| --- | --- | --- |
| VrMocapBox | $($c.vmb.version) | [Windows x64]($url/$app) |
| Warudo Face Tracking | $($c.warudo.version) | $workshop[Manual]($url/VmbFaceTracking.warudo) |
| Unity FT Exporter | $($c.unity.version) | [Unity Package]($url/$unity.unitypackage) / [ZIP]($url/$unity.zip) |

Updated components: $(if ($changed.Count) { $changed -join ', ' } else { 'none' })

"@ | Set-Content artifacts/downloads.md
