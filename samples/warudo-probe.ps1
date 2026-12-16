# Run against a dedicated Warudo VMC receiver. No modules required.
param(
    [ValidateNotNullOrEmpty()][string]$Name = 'FT_JawOpen',
    [ValidateRange(1,65535)][int]$Port = 39549,
    [switch]$Signed,
    [switch]$SelfTest
)
$ErrorActionPreference = 'Stop'
if ($Name.Contains([char]0)) { throw 'OSC names cannot contain NUL.' }

function ConvertTo-OscString([string]$Text) {
    $bytes = [Text.Encoding]::UTF8.GetBytes($Text)
    $bytes + [byte[]]::new(4 - $bytes.Length % 4)
}

function New-BlendPacket([string]$Key, [single]$Value) {
    $bits = [BitConverter]::GetBytes($Value)
    if ([BitConverter]::IsLittleEndian) { [Array]::Reverse($bits) }
    [byte[]]$packet = (ConvertTo-OscString '/VMC/Ext/Blend/Val') +
        (ConvertTo-OscString ',sf') + (ConvertTo-OscString $Key) + $bits
    return ,$packet
}

[byte[]]$apply = (ConvertTo-OscString '/VMC/Ext/Blend/Apply') + (ConvertTo-OscString ',')
if ($SelfTest) {
    $test = New-BlendPacket 'Test' 0.5
    if ($test.Length -ne 36 -or $apply.Length -ne 28 -or
        [BitConverter]::ToString($test, 20) -ne '2C-73-66-00-54-65-73-74-00-00-00-00-3F-00-00-00' -or
        [BitConverter]::ToString((New-BlendPacket 'A' -1), 28) -ne 'BF-80-00-00') {
        throw 'Unexpected OSC encoding'
    }
    'OSC encoding OK'
    return
}

$udp = [Net.Sockets.UdpClient]::new()
$udp.Connect('127.0.0.1', $Port)
function Send-BlendValue([single]$Value) {
    $data = New-BlendPacket $Name $Value
    [void]$udp.Send($data, $data.Length)
    [void]$udp.Send($apply, $apply.Length)
}
try {
    $levels = @(0, 0.5, 1, 0)
    if ($Signed) { $levels += @(-0.5, -1, 0) }
    foreach ($level in $levels) {
        Write-Host "127.0.0.1:$Port  $Name = $level"
        for ($i = 0; $i -lt 30; $i++) {
            Send-BlendValue $level
            Start-Sleep -Milliseconds 50
        }
    }
} finally {
    try { Send-BlendValue 0 } finally { $udp.Dispose() }
}
