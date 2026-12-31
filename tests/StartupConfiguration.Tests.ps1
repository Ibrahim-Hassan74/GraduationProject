#Requires -Version 7.3
# Run after dotnet build Wasla.slnx -c Release, from any working directory.
[CmdletBinding()]
param(
    [string]$ApiDll = "$PSScriptRoot/../SmartMicrobus.API/bin/Release/net10.0/SmartMicrobus.API.dll"
)

$ErrorActionPreference = 'Stop'
$apiPath = (Resolve-Path -LiteralPath $ApiDll).Path
$work = [IO.Directory]::CreateTempSubdirectory('wasla-config-')
$settings = @{
    ConnectionStrings__DefaultConnection = 'Server=127.0.0.1,1;Database=WaslaSmoke;User Id=smoke;Password=private-canary;Connect Timeout=1'
    Jwt__Issuer = 'smoke'
    Jwt__Audiences__0 = 'wasla'
    Jwt__Key = [Convert]::ToBase64String([Security.Cryptography.RandomNumberGenerator]::GetBytes(48))
    Jwt__EXPIRATION_MINUTES = '30'
    RefreshToken__EXPIRATION_MINUTES = '1440'
    RefreshToken__LONG_EXPIRATION_MINUTES = '10080'
    QrToken__AesKey = [Convert]::ToBase64String([Security.Cryptography.RandomNumberGenerator]::GetBytes(32))
    Osrm__BaseUrl = 'https://example.invalid/route/v1/'
    CustomWhatsApp__ApiUrl = 'https://gateway.invalid/send'
    CustomWhatsApp__Token = 'fake-credential-canary'
}

function Test-StartupConfiguration {
    param([string]$Name, [hashtable]$Overrides, [string]$InvalidField, [string[]]$CommandLine, [switch]$Empty)

    $start = [Diagnostics.ProcessStartInfo]::new('dotnet')
    $start.WorkingDirectory = $work.FullName
    $start.UseShellExecute = $false
    $start.RedirectStandardOutput = $true
    $start.RedirectStandardError = $true
    $start.CreateNoWindow = $true
    $start.ArgumentList.Add($apiPath)
    $start.ArgumentList.Add('--validate-config')
    foreach ($item in $CommandLine) { $start.ArgumentList.Add($item) }
    foreach ($key in @($start.Environment.Keys)) {
        if ($key -match '^(ASPNETCORE_|DOTNET_ENVIRONMENT|ConnectionStrings__|Jwt__|RefreshToken__|QrToken__|Osrm__|CustomWhatsApp__|WASLA_)') {
            $null = $start.Environment.Remove($key)
        }
    }
    if (!$Empty) {
        foreach ($key in $settings.Keys) { $start.Environment[$key] = $settings[$key] }
    }
    foreach ($key in $Overrides.Keys) { $start.Environment[$key] = $Overrides[$key] }

    $process = [Diagnostics.Process]::Start($start)
    try {
        $stdout = $process.StandardOutput.ReadToEndAsync()
        $stderr = $process.StandardError.ReadToEndAsync()
        if (!$process.WaitForExit(15000)) {
            $process.Kill($true)
            throw "$Name timed out"
        }
        $output = $stdout.Result + $stderr.Result
        foreach ($secret in @($settings.Jwt__Key, $settings.QrToken__AesKey, $settings.CustomWhatsApp__Token, 'private-canary')) {
            if ($output.Contains($secret)) { throw "$Name exposed a secret" }
        }
        if ($InvalidField) {
            if ($process.ExitCode -eq 0 -or !$output.Contains($InvalidField)) {
                throw "$Name expected an error for $InvalidField"
            }
        } elseif ($process.ExitCode -ne 0) {
            throw "$Name failed with code $($process.ExitCode)"
        }
        Write-Output "PASS $Name"
    } finally {
        $process.Dispose()
    }
}

$config = $null
try {
    Test-StartupConfiguration 'missing settings' @{} 'Jwt' -Empty
    Test-StartupConfiguration 'valid environment without a running database' @{}
    Test-StartupConfiguration 'short signing key' @{Jwt__Key='short'} 'Jwt'
    Test-StartupConfiguration 'blank audience' @{Jwt__Audiences__0=' '} 'Audiences'
    Test-StartupConfiguration 'malformed QR key' @{QrToken__AesKey='!'} 'QrToken'
    Test-StartupConfiguration 'wrong QR key length' @{QrToken__AesKey='YQ=='} 'QrToken'
    Test-StartupConfiguration 'shared key' @{Jwt__Key=$settings.QrToken__AesKey} 'QrToken'
    Test-StartupConfiguration 'blank token' @{CustomWhatsApp__Token='  '} 'CustomWhatsApp'
    Test-StartupConfiguration 'invalid header' @{CustomWhatsApp__Token="invalid`nheader"} 'CustomWhatsApp'
    Test-StartupConfiguration 'blank issuer' @{Jwt__Issuer=' '} 'Jwt:Issuer'
    Test-StartupConfiguration 'multiple audiences' @{Jwt__Audiences__1='dashboard'}
    Test-StartupConfiguration 'blank second audience' @{Jwt__Audiences__1=' '} 'Audiences'
    Test-StartupConfiguration 'invalid scheme' @{CustomWhatsApp__ApiUrl='file:///nope'} 'CustomWhatsApp'
    Test-StartupConfiguration 'missing trailing slash' @{Osrm__BaseUrl='https://example.invalid/path'} 'Osrm'
    Test-StartupConfiguration 'routing query' @{Osrm__BaseUrl='https://example.invalid/path?arg=/'} 'Osrm'
    Test-StartupConfiguration 'fractional minutes' @{Jwt__EXPIRATION_MINUTES='1.5'} 'EXPIRATION'
    Test-StartupConfiguration 'negative lifetime' @{RefreshToken__LONG_EXPIRATION_MINUTES='-1'} 'EXPIRATION'
    Test-StartupConfiguration 'excessive lifetime' @{RefreshToken__EXPIRATION_MINUTES='525601'} 'EXPIRATION'
    Test-StartupConfiguration 'malformed connection' @{ConnectionStrings__DefaultConnection='invalid=private-canary'} 'DefaultConnection'
    Test-StartupConfiguration 'unspecified database' @{ConnectionStrings__DefaultConnection='Server=localhost'} 'DefaultConnection'
    Test-StartupConfiguration 'unspecified server' @{ConnectionStrings__DefaultConnection='Database=Smoke'} 'DefaultConnection'
    Test-StartupConfiguration 'Compose password with punctuation' @{
        ConnectionStrings__DefaultConnection=''
        WASLA_APP_PASSWORD="private-canary;'=x"
    }
    Test-StartupConfiguration 'validation never provisions' @{} 'separately' @('--provision-database')

    $config = $work.CreateSubdirectory('Configurations')
    Set-Content "$config/appsettings.json" '{"Jwt":{"EXPIRATION_MINUTES":"invalid"}}'
    $jsonSettings = @{}
    foreach ($key in $settings.Keys) { $jsonSettings[$key.Replace('__', ':')] = $settings[$key] }
    Set-Content "$config/appsettings.Production.json" ($jsonSettings | ConvertTo-Json)
    Test-StartupConfiguration 'environment-specific JSON overrides base JSON' @{} '' -Empty
    Set-Content "$config/appsettings.Production.json" '{}'

    Test-StartupConfiguration 'environment overrides JSON' @{Jwt__EXPIRATION_MINUTES='30'} ''
    Test-StartupConfiguration 'CLI overrides invalid environment' @{Jwt__EXPIRATION_MINUTES='-5'} '' @('--Jwt:EXPIRATION_MINUTES=60')
    Test-StartupConfiguration 'bad CLI overrides valid environment' @{} 'EXPIRATION' @('--Jwt:EXPIRATION_MINUTES=0')
    Set-Content "$config/appsettings.json" '{"private-canary":'
    Test-StartupConfiguration 'malformed JSON' @{} 'Invalid startup configuration'
} finally {
    if ($config) {
        foreach ($file in 'appsettings.json', 'appsettings.Production.json') {
            $path = Join-Path $config.FullName $file
            if (Test-Path -LiteralPath $path) { Remove-Item -LiteralPath $path }
        }
        $config.Delete()
    }
    $work.Delete()
}
