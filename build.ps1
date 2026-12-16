<#
.SYNOPSIS
  编译 VrMocapBox 的 App 和 CLI，输出到 artifacts\<rid>\。

.EXAMPLE
  .\build.ps1                      # Release，win-x64，自包含单文件
  .\build.ps1 -FrameworkDependent  # 依赖本机已安装的 .NET 10 运行时，体积小
  .\build.ps1 -SkipTests
#>
param(
    [string]$Configuration = "Release",
    [string]$Runtime = "win-x64",
    [switch]$FrameworkDependent,
    [switch]$Official,
    [switch]$SkipTests
)

$ErrorActionPreference = "Stop"
$root = $PSScriptRoot

# 查找 dotnet SDK：优先用户目录下的安装，其次 PATH
$userDotnet = Join-Path $env:USERPROFILE ".dotnet\dotnet.exe"
if (Test-Path $userDotnet) {
    $dotnet = $userDotnet
    $env:DOTNET_ROOT = Split-Path $userDotnet
} else {
    $dotnet = (Get-Command dotnet -ErrorAction SilentlyContinue).Source
}
if (-not $dotnet -or -not (& $dotnet --list-sdks)) {
    throw "找不到 .NET SDK。请安装 .NET 10 SDK：https://dotnet.microsoft.com/download"
}
$env:DOTNET_NOLOGO = "1"
$env:DOTNET_CLI_TELEMETRY_OPTOUT = "1"

function Invoke-Dotnet {
    & $dotnet @args
    if ($LASTEXITCODE -ne 0) { throw "dotnet $($args -join ' ') 失败（退出码 $LASTEXITCODE）" }
}

$sln = Join-Path $root "VrMocapBox.slnx"
$out = Join-Path $root "artifacts\$Runtime"
if (Test-Path $out) { Remove-Item -Recurse -Force $out }

if (-not $SkipTests) {
    Write-Host "== 运行测试 ==" -ForegroundColor Cyan
    # 单个测试卡住超过 2 分钟就中止并写出 dump，而不是一直挂着
    Invoke-Dotnet run --project "$root/integrations/warudo/VmbFaceTracking/Tests/ReceiverTests.csproj" -c $Configuration
    Invoke-Dotnet test $sln -c $Configuration --blame-hang-timeout 2m --results-directory (Join-Path $root "artifacts\TestResults")
}

$selfContained = if ($FrameworkDependent) { "false" } else { "true" }
$common = @(
    "-c", $Configuration, "-r", $Runtime,
    "--self-contained", $selfContained,
    "-p:VmbOfficialBuild=$Official",
    "-p:PublishSingleFile=true",
    "-p:IncludeNativeLibrariesForSelfExtract=true",
    "-p:DebugType=none"
)

foreach ($p in @(
    @{ Name = "App"; Project = "src\VrMocapBox.App\VrMocapBox.App.csproj" },
    @{ Name = "CLI"; Project = "src\VrMocapBox.Cli\VrMocapBox.Cli.csproj" }
)) {
    Write-Host "== 发布 $($p.Name) ==" -ForegroundColor Cyan
    Invoke-Dotnet publish (Join-Path $root $p.Project) @common -o $out
}

Write-Host "== 完成：$out ==" -ForegroundColor Green
Get-ChildItem $out | Format-Table Name, @{ N = "MB"; E = { [math]::Round($_.Length / 1MB, 1) } }
