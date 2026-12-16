param(
    [string]$Unity = 'C:/Program Files/Unity/Hub/Editor/2021.3.45f2/Editor/Unity.exe',
    [switch]$Test009
)
$ErrorActionPreference = 'Stop'
$source = Join-Path $PSScriptRoot 'io.dregg.vmb.face'
$package = Get-Content "$source/package.json" -Raw | ConvertFrom-Json
if ($Test009) { $package.version = '0.0.9' }
$output = [IO.Directory]::CreateDirectory("$PSScriptRoot/../../artifacts/unity").FullName
$name = "$($package.name)-$($package.version).unitypackage"
$project = Join-Path $output ("stage-" + [guid]::NewGuid().ToString('N'))
$path = 'Assets/VMB/FTInstaller/Editor'
$assets = [IO.Directory]::CreateDirectory("$project/$path").FullName
[void][IO.Directory]::CreateDirectory("$project/Packages")
'{"dependencies":{}}' | Set-Content "$project/Packages/manifest.json" -Encoding Ascii
$archive = & "$PSScriptRoot/Build.ps1" -Test009:$Test009
# Keep the installer identity stable across releases.
"fileFormatVersion: 2`nguid: 68268a666473fd14f9d8dfb4927e0249`nfolderAsset: yes" | Set-Content "$assets.meta" -Encoding Ascii
"fileFormatVersion: 2`nguid: e4a5dda7cebc7114bafdc6e43365a799" | Set-Content "$assets/FaceInstaller.cs.meta" -Encoding Ascii
$template = Get-Content "$PSScriptRoot/FaceInstaller.cs.template" -Raw
$data = [Convert]::ToBase64String([IO.File]::ReadAllBytes($archive.FullName))
$template.Replace('__VERSION__',$package.version).Replace('__DATA__',$data) | Set-Content "$assets/FaceInstaller.cs" -Encoding Ascii
$log = "$output/export-$($package.version).log"
$process = Start-Process -FilePath $Unity -WindowStyle Hidden -Wait -PassThru -ArgumentList (
    '-batchmode -quit -projectPath "{0}" -exportPackage {1} "{0}/{2}" -logFile "{3}"' -f $project,$path,$name,$log
)
if ($process.ExitCode -ne 0 -or !(Test-Path "$project/$name")) { throw "Unity export failed. See $log" }
Copy-Item "$project/$name" "$output/$name" -Force
Get-Item "$output/$name"
