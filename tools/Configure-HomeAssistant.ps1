[CmdletBinding()]
param(
    [string]$Broker = 'homeassistant.local',
    [ValidateRange(1, 65535)][int]$Port = 1883,
    [switch]$UseTls
)

$ErrorActionPreference = 'Stop'
if ([uri]::CheckHostName($Broker) -eq [UriHostNameType]::Unknown) {
    throw 'Enter a broker hostname or IP address without http:// or a path.'
}
if ($UseTls -and !$PSBoundParameters.ContainsKey('Port')) {
    $Port = 8883
}

$folder = Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'Wattkin'
$path = Join-Path $folder 'home-assistant.json'
$id = [guid]::NewGuid().ToString('N')
if (Test-Path -LiteralPath $path) {
    $existing = Get-Content -LiteralPath $path -Raw | ConvertFrom-Json
    $savedId = [guid]::Empty
    if ([guid]::TryParseExact($existing.DeviceId, 'N', [ref]$savedId)) {
        $id = $savedId.ToString('N')
    }
}

Write-Host "Wattkin will publish laptop and CPU package power to ${Broker}:$Port."
$username = (Read-Host 'MQTT username').Trim()
if ([string]::IsNullOrWhiteSpace($username)) {
    throw 'MQTT username is required.'
}
$password = Read-Host 'MQTT password' -AsSecureString
if ($password.Length -eq 0) {
    $password.Dispose()
    throw 'MQTT password is required.'
}

if ($PSVersionTable.PSEdition -eq 'Desktop') {
    Add-Type -AssemblyName System.Security
} else {
    Add-Type -AssemblyName System.Security.Cryptography.ProtectedData
}
$handle = [Runtime.InteropServices.Marshal]::SecureStringToBSTR($password)
$bytes = $null
try {
    $bytes = [Text.Encoding]::UTF8.GetBytes([Runtime.InteropServices.Marshal]::PtrToStringBSTR($handle))
    $protectedBytes = [Security.Cryptography.ProtectedData]::Protect($bytes, $null, 'CurrentUser')
    $settings = [ordered]@{
        Host = $Broker
        Port = $Port
        Username = $username
        EncryptedPassword = [Convert]::ToBase64String($protectedBytes)
        DeviceId = $id
        UseTls = $UseTls.IsPresent
    }
    New-Item -Path $folder -ItemType Directory -Force | Out-Null
    $settings | ConvertTo-Json | Set-Content -LiteralPath $path -Encoding UTF8
} finally {
    [Runtime.InteropServices.Marshal]::ZeroFreeBSTR($handle)
    $password.Dispose()
    if ($null -ne $bytes) { [Array]::Clear($bytes, 0, $bytes.Length) }
}

Write-Host 'Settings saved for this Windows account. Restart Wattkin to start publishing.'
