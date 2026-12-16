param([switch]$Test009)
$ErrorActionPreference = 'Stop'
$source = Join-Path $PSScriptRoot 'io.dregg.vmb.face'
$package = Get-Content "$source/package.json" -Raw | ConvertFrom-Json
$output = [IO.Directory]::CreateDirectory("$PSScriptRoot/../../artifacts/unity").FullName
if ($Test009) { $package.version = '0.0.9' }
$zip = Join-Path $output "$($package.name)-$($package.version).zip"
Compress-Archive -Path "$source/*" -DestinationPath $zip -Force
if ($Test009) {
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $archive = [IO.Compression.ZipFile]::Open($zip, 'Update')
    try {
        $archive.GetEntry('package.json').Delete()
        $writer = [IO.StreamWriter]::new($archive.CreateEntry('package.json').Open())
        try { $writer.Write(($package | ConvertTo-Json)) } finally { $writer.Dispose() }
    } finally { $archive.Dispose() }
}
Get-Item $zip
