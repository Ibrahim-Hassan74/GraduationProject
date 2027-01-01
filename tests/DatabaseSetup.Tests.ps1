#Requires -Version 7.3
# Requires Docker and a Release build. Always creates an isolated SQL Server on a random loopback port.
[CmdletBinding()]
param(
    [string]$ApiDll = "$PSScriptRoot/../SmartMicrobus.API/bin/Release/net10.0/SmartMicrobus.API.dll",
    [string]$EfTool
)

$ErrorActionPreference = 'Stop'
$api = (Resolve-Path -LiteralPath $ApiDll).Path
$work = [IO.Directory]::CreateTempSubdirectory('wasla-db-')
$webRoot = $work.CreateSubdirectory('wwwroot')
function New-TestPassword { 'Test9!' + [guid]::NewGuid().ToString('N') }
function Assert-Check($Condition, $Name) {
    if (!$Condition) { throw "FAIL $Name" }
    Write-Host "PASS $Name"
}

function Invoke-Sql($Query) {
    $result = docker exec $container sh -c 'SQLCMDPASSWORD="$MSSQL_SA_PASSWORD" /opt/mssql-tools18/bin/sqlcmd -C -S localhost -U sa -I -b -h -1 -W -d SmartMicrobusDb -Q "$1"' sh "SET NOCOUNT ON; $Query"
    if ($LASTEXITCODE) { throw "SQL check failed: $result" }
    return ($result -join '').Trim()
}

function Test-TripReviewApi($AdminLogin, $LoginBody) {
    $endpoint = "$url/api/v1/Manager/trips"
    $denied = Invoke-WebRequest "$endpoint/overdue" -Headers @{ Authorization="Bearer $($AdminLogin.token)" } -SkipHttpErrorCheck
    Assert-Check ($denied.StatusCode -eq 403) 'trip review requires manager role'
    # Reuse the disposable bootstrap identity. Refresh its claims by signing in again.
    $trip = [guid]::NewGuid()
    $null = Invoke-Sql @"
DECLARE @user uniqueidentifier=(SELECT TOP 1 UserId FROM AspNetUserRoles),
 @origin uniqueidentifier=NEWID(), @destination uniqueidentifier=NEWID(),
 @route uniqueidentifier=NEWID(), @bus uniqueidentifier=NEWID(), @now datetimeoffset=SYSUTCDATETIME();
INSERT Stations (Id,CityAr,CityEn,NameAr,NameEn,Latitude,Longitude,IsActive)
VALUES (@origin,'A','A','A','A',0,0,1),(@destination,'B','B','B','B',0,1,1);
INSERT Managers (Id,StationId) VALUES (@user,@origin);
INSERT AspNetUserRoles (UserId,RoleId) SELECT @user,Id FROM AspNetRoles WHERE Name='Manager';
INSERT Drivers (Id,LicenseNumber) VALUES (@user,'Fixture');
INSERT Routes (Id,FromStationId,ToStationId,DistanceKm,Price,FromAr,FromEn,ToAr,ToEn)
VALUES (@route,@origin,@destination,15,12,'A','A','B','B');
INSERT Microbuses (Id,DriverId,RouteId,Color,Model,PassengerCount,PlateNumber,IsActive)
VALUES (@bus,@user,@route,'Blue','Fixture',12,'A001',1);
INSERT Trips (Id,DriverId,MicrobusId,StationId,RouteId,StartedAt,ExpectedEndAt,ExpiresAt,PassengerCount,DistanceKm,TotalAmount,Status)
VALUES ('$trip',@user,@bus,@origin,@route,DATEADD(minute,-40,@now),DATEADD(minute,-10,@now),DATEADD(minute,110,@now),12,15,144,1);
"@
    $manager = Invoke-RestMethod "$url/api/v1/Account/login" -Method Post -ContentType application/json -Body $LoginBody
    $auth = @{ Authorization="Bearer $($manager.token)" }
    $pending = Invoke-RestMethod "$endpoint/overdue" -Headers $auth
    Assert-Check ($pending.data.Count -eq 1 -and $pending.data[0].tripId -eq $trip) 'manager can list overdue trips'
    $post = @{ Method='Post'; Headers=$auth; ContentType='application/json' }
    $extension = '{"reason":"Traffic","extensionMinutes":60}'
    $extended = Invoke-RestMethod "$endpoint/$trip/extend" @post -Body $extension
    Assert-Check $extended.success 'manager can extend an overdue trip'
    $again = Invoke-WebRequest "$endpoint/$trip/extend" @post -Body $extension -SkipHttpErrorCheck
    Assert-Check ($again.StatusCode -eq 409) 'manager cannot extend a trip twice'
    $result = Invoke-RestMethod "$endpoint/$trip/confirm" @post -Body '{"reason":"Arrival verified"}'
    Assert-Check ($result.success -and (Invoke-Sql "SELECT COUNT(*) FROM Trips WHERE Id='$trip' AND Status=2 AND ExtendedBy=ReviewedBy AND ExtensionMinutes=60 AND ReviewReason='Arrival verified' AND CompletionReason='ManagerConfirmed'") -eq '1') 'manager confirmation and extension retain audit details'
}

function Start-ApiProcess([hashtable]$Settings, [string[]]$Flags) {
    $start = [Diagnostics.ProcessStartInfo]::new('dotnet')
    $start.WorkingDirectory = $work.FullName
    $start.UseShellExecute = $false
    $start.CreateNoWindow = $true
    $start.RedirectStandardOutput = $start.RedirectStandardError = $true
    $start.ArgumentList.Add($api)
    foreach ($flag in $Flags) { $start.ArgumentList.Add($flag) }
    foreach ($key in @($start.Environment.Keys)) {
        if ($key -match '^(ASPNETCORE_|DOTNET_ENVIRONMENT|ConnectionStrings__|Jwt__|RefreshToken__|QrToken__|Osrm__|CustomWhatsApp__|Hangfire__|WASLA_|MSSQL_)') {
            $null = $start.Environment.Remove($key)
        }
    }
    foreach ($key in $Settings.Keys) { $start.Environment[$key] = $Settings[$key] }
    $p = [Diagnostics.Process]::Start($start)
    return @{ Process=$p; Out=$p.StandardOutput.ReadToEndAsync(); Err=$p.StandardError.ReadToEndAsync() }
}

function Assert-Exit($Run, $Label, [switch]$Failure) {
    $p = $Run.Process
    try {
        if (!$p.WaitForExit(60000)) { $p.Kill($true); throw "$Label timed out" }
        $logs = $Run.Out.Result + $Run.Err.Result
        foreach ($secret in $secrets) {
            if ($logs.Contains($secret)) { throw "$Label disclosed a secret" }
        }
        if (($p.ExitCode -ne 0) -ne $Failure.IsPresent) { throw "$Label unexpected exit $($p.ExitCode) $logs" }
        Write-Host "PASS $Label"
    } finally { $p.Dispose() }
}

function Test-LegacyGuard {
    # Restore only inside this disposable container. Each script uses the real historical EF model.
    $null = Invoke-Sql "BACKUP DATABASE SmartMicrobusDb TO DISK='/tmp/empty.bak' WITH INIT"
    foreach ($boundary in '20260323064230_AddIndexerToPlateNumber','20260426130107_AddAddressArAndEn') {
        $script = Join-Path $work.FullName 'legacy.sql'
        $saved = @{}
        try {
            foreach ($key in @($runtime.Keys) + 'ConnectionStrings__DefaultConnection') { $saved[$key] = [Environment]::GetEnvironmentVariable($key) }
            foreach ($key in $runtime.Keys) { [Environment]::SetEnvironmentVariable($key, $runtime[$key]) }
            $env:ConnectionStrings__DefaultConnection = "Server=$server;Database=SmartMicrobusDb;User Id=wasla_app;Password=$app;TrustServerCertificate=true"
            & $EfTool migrations script 0 $boundary --project "$PSScriptRoot/../SmartMicrobus.Infrastructure" --startup-project "$PSScriptRoot/../SmartMicrobus.API" --configuration Release --no-build -o $script
            if ($LASTEXITCODE) { throw 'Legacy fixture generation failed' }
            Get-Content -Raw $script | docker exec -i $container sh -c 'SQLCMDPASSWORD="$MSSQL_SA_PASSWORD" /opt/mssql-tools18/bin/sqlcmd -C -S localhost -U sa -I -b -d SmartMicrobusDb' | Out-Null
            if ($LASTEXITCODE) { throw 'Could not apply legacy fixture' }
        } finally {
            foreach ($key in $saved.Keys) { [Environment]::SetEnvironmentVariable($key, $saved[$key]) }
            if (Test-Path -LiteralPath $script) { Remove-Item -LiteralPath $script }
        }
        $null = Invoke-Sql @'
DECLARE @d uniqueidentifier=NEWID(), @b uniqueidentifier=NEWID(), @s uniqueidentifier=NEWID(), @r uniqueidentifier=NEWID();
INSERT Stations(Id,NameAr,NameEn,CityAr,CityEn,IsActive) VALUES(@s,'A','A','A','A',1);
INSERT Routes(Id,FromAr,FromEn,ToAr,ToEn,Price,StationId,DistanceKm) VALUES(@r,'A','A','B','B',5,@s,10);
INSERT AspNetUsers(Id,DisplayName,Role,EmailConfirmed,PhoneNumberConfirmed,TwoFactorEnabled,LockoutEnabled,AccessFailedCount)
VALUES(@d,'Fixture',3,0,0,0,0,0);
INSERT Drivers(Id,LicenseNumber) VALUES(@d,'TEST');
INSERT Microbuses(Id,PlateNumber,QrCode,IsActive,RouteId,DriverId) VALUES(@b,'TEST','TEST',1,@r,@d);
IF COL_LENGTH('Trips','StationId') IS NULL
    INSERT Trips(Id,DriverId,MicrobusId,RouteId,StartedAt,Status) VALUES(NEWID(),@d,@b,@r,SYSDATETIMEOFFSET(),1);
'@
        $snapshot = 'SELECT MAX(MigrationId),(SELECT COUNT(*) FROM Trips),(SELECT TOP 1 StationId FROM Routes) FROM __EFMigrationsHistory'
        $before = Invoke-Sql $snapshot
        Assert-Exit (Start-ApiProcess $first $mode) "refuse populated history at $boundary" -Failure
        Assert-Check ((Invoke-Sql $snapshot) -eq $before) 'legacy records and migration history preserved'
        $null = Invoke-Sql "USE master; RESTORE DATABASE SmartMicrobusDb FROM DISK='/tmp/empty.bak' WITH REPLACE"
        Assert-Check ((Invoke-Sql "SELECT IIF(OBJECT_ID('dbo.Routes') IS NULL,1,0)") -eq '1') 'provisioned database restored'
    }
}

$oldSa = $env:MSSQL_SA_PASSWORD
$sa = New-TestPassword
$app = New-TestPassword
$migrator = New-TestPassword
$password = New-TestPassword
$phone = '201000000001'
$reasons = '[{"Id":7,"NameAr":"اختبار","NameEn":"Fixture"},{"Id":23,"NameAr":"ثان","NameEn":"Second"}]'
$secrets = @($sa,$app,$migrator,$password,$phone)
$container = $null
try {
    $env:MSSQL_SA_PASSWORD = $sa
    $container = docker run -d --rm -p 127.0.0.1::1433 -e ACCEPT_EULA=Y -e MSSQL_SA_PASSWORD mcr.microsoft.com/mssql/server:2022-latest
    if ($LASTEXITCODE -or $container -notmatch '^[a-f0-9]{64}$') { throw 'SQL container startup failed' }
    $server = '127.0.0.1,' + ((docker port $container 1433/tcp) -split ':')[-1]
    for ($i=0; $i -lt 60; $i++) {
        docker exec $container sh -c 'SQLCMDPASSWORD="$MSSQL_SA_PASSWORD" /opt/mssql-tools18/bin/sqlcmd -C -S localhost -U sa -b -Q "SELECT 1"' *> $null
        if (!$LASTEXITCODE) { break }
        Start-Sleep -Seconds 1
    }
    if ($LASTEXITCODE) { throw 'SQL readiness timed out' }
    $provision = @{ WASLA_DB_SERVER=$server; MSSQL_SA_PASSWORD=$sa; WASLA_APP_PASSWORD=$app; WASLA_MIGRATOR_PASSWORD=$migrator }
    $setup = @{ WASLA_DB_SERVER=$server; WASLA_MIGRATOR_PASSWORD=$migrator; WASLA_REPORT_REASONS_JSON=$reasons }
    $first = $setup + @{ WASLA_BOOTSTRAP_PHONE=$phone; WASLA_BOOTSTRAP_PASSWORD=$password; WASLA_BOOTSTRAP_NAME='Synthetic Admin' }
    $listener = [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback,0)
    $listener.Start()
    $url = "http://127.0.0.1:$($listener.LocalEndpoint.Port)"
    $listener.Stop()
    $runtime = @{
        ASPNETCORE_URLS=$url; WASLA_DB_SERVER=$server; WASLA_APP_PASSWORD=$app
        Jwt__Issuer='test'; Jwt__Audiences__0='test'; Jwt__Key=(New-TestPassword)
        Jwt__EXPIRATION_MINUTES='10'; RefreshToken__EXPIRATION_MINUTES='30'; RefreshToken__LONG_EXPIRATION_MINUTES='60'
        QrToken__AesKey=[Convert]::ToBase64String([Security.Cryptography.RandomNumberGenerator]::GetBytes(32))
        Osrm__BaseUrl='https://example.invalid/'; CustomWhatsApp__ApiUrl='https://example.invalid/send'
        CustomWhatsApp__Token=(New-TestPassword)
    }
    $mode = '--migrate-and-seed'
    Assert-Exit (Start-ApiProcess $provision '--provision-database') 'provision'
    Assert-Check ((Invoke-Sql "SELECT IIF(OBJECT_ID('HangFire.Job') IS NOT NULL AND OBJECT_ID('dbo.AspNetUsers') IS NULL,1,0)") -eq '1') 'only Hangfire provisioned'
    if ($EfTool) { Test-LegacyGuard }
    Assert-Exit (Start-ApiProcess $first @($mode,'--validate-config')) 'reject mixed modes' -Failure
    $invalid = $first.Clone()
    $invalid.WASLA_REPORT_REASONS_JSON = $reasons.Replace('23','7')
    Assert-Exit (Start-ApiProcess $invalid $mode) 'reject duplicate reason ID' -Failure
    Assert-Exit (Start-ApiProcess $runtime) 'API requires migrations' -Failure
    Assert-Exit (Start-ApiProcess $setup $mode) 'missing first admin' -Failure
    $weak = $first.Clone()
    $weak.WASLA_BOOTSTRAP_PASSWORD = 'weak'
    Assert-Exit (Start-ApiProcess $weak $mode) 'Identity rejects weak initial password' -Failure
    Assert-Check ((Invoke-Sql "SELECT COUNT(*) FROM dbo.AspNetUsers") -eq '0') 'no partial admin'
    Invoke-Sql "EXEC('CREATE TRIGGER FailSeed ON dbo.ReportReasons AFTER INSERT AS THROW 51000, ''test seed rollback'', 1;')"
    Assert-Exit (Start-ApiProcess $first $mode) 'seed failure' -Failure
    Assert-Check ((Invoke-Sql 'SELECT (SELECT COUNT(*) FROM dbo.AspNetUsers)+(SELECT COUNT(*) FROM dbo.AspNetRoles)+(SELECT COUNT(*) FROM dbo.ReportReasons)+(SELECT COUNT(*) FROM HangFire.Server)') -eq '0') 'transaction rolled back and no workers'
    Assert-Exit (Start-ApiProcess $runtime) 'API requires completed seed' -Failure
    Invoke-Sql 'DROP TRIGGER FailSeed'
    $a = Start-ApiProcess $first $mode
    $b = Start-ApiProcess $first $mode
    Assert-Exit $a 'concurrent setup A'
    Assert-Exit $b 'concurrent setup B'
    $state = "SELECT u.Id,u.PasswordHash,r.Id FROM dbo.AspNetUsers u JOIN dbo.AspNetUserRoles ur ON ur.UserId=u.Id JOIN dbo.AspNetRoles r ON r.Id=ur.RoleId WHERE r.Name='Admin' AND u.PhoneNumberConfirmed=1"
    $before = Invoke-Sql $state
    Assert-Check ($before.Length -gt 80) 'confirmed bootstrap admin'
    Assert-Exit (Start-ApiProcess $setup $mode) 'rerun without bootstrap credentials'
    Assert-Check ((Invoke-Sql $state) -ceq $before) 'same user, hash and role membership'
    $null = Invoke-Sql "INSERT AspNetUserRoles SELECT u.Id,r.Id FROM AspNetUsers u CROSS JOIN AspNetRoles r WHERE r.Name='Passenger'"
    $changed = $first.Clone()
    $changed.WASLA_BOOTSTRAP_PASSWORD = New-TestPassword
    Assert-Exit (Start-ApiProcess $changed $mode) 'rerun with changed password input'
    Assert-Check (((Invoke-Sql $state) -ceq $before) -and ((Invoke-Sql 'SELECT COUNT(*) FROM AspNetUserRoles') -eq '2')) 'preserve password and additional roles'
    $null = Invoke-Sql "DELETE FROM AspNetUserRoles WHERE RoleId IN (SELECT Id FROM AspNetRoles WHERE Name='Admin')"
    Assert-Exit (Start-ApiProcess $first $mode) 'reject collision with non-admin' -Failure
    Assert-Check ((Invoke-Sql $state) -eq '') 'no silent promotion'
    $null = Invoke-Sql "INSERT AspNetUserRoles SELECT u.Id,r.Id FROM AspNetUsers u CROSS JOIN AspNetRoles r WHERE r.Name='Admin'"
    Assert-Check ((Invoke-Sql "SELECT COUNT(*) FROM dbo.AspNetRoles WHERE Name IN ('Admin','Manager','Staff','Driver','Passenger','Owner')") -eq '6') 'six roles'
    Assert-Check ((Invoke-Sql 'SELECT COUNT(*) FROM dbo.ReportReasons WHERE Id IN (7,23)') -eq '2') 'stable reason IDs'
    $bad = $first.Clone()
    $bad.WASLA_REPORT_REASONS_JSON = $reasons.Replace('Fixture','Conflicting')
    Assert-Exit (Start-ApiProcess $bad $mode) 'conflicting catalog' -Failure
    Assert-Check ((Invoke-Sql "EXECUTE AS USER='wasla_app'; UPDATE dbo.ReportReasons SET NameEn=NameEn WHERE Id=7; SELECT HAS_PERMS_BY_NAME(DB_NAME(),'DATABASE','CREATE TABLE'); REVERT") -eq '0') 'runtime can write but cannot create tables'
    Assert-Check ((Invoke-Sql "SELECT COUNT(*) FROM HangFire.[Set] WHERE [Key]='recurring-jobs'") -eq '0') 'setup never scheduled jobs'
    foreach ($attempt in 1,2) {
        $run = Start-ApiProcess $runtime
        try {
            $en = $null
            for ($i=0; $i -lt 40; $i++) {
                if ($run.Process.HasExited) { throw "API exited unexpectedly $($run.Err.Result)" }
                try {
                    $en = Invoke-RestMethod "$url/api/v1/Report/reasons" -Headers @{'Accept-Language'='en'} -TimeoutSec 3
                    break
                } catch { Start-Sleep -Milliseconds 300 }
            }
            Assert-Check (($en | Where-Object Id -eq 7).Name -ceq 'Fixture') "English reasons after start $attempt"
            $ar = Invoke-RestMethod "$url/api/v1/Report/reasons" -Headers @{'Accept-Language'='ar'}
            Assert-Check (($ar | Where-Object Id -eq 7).Name -ceq 'اختبار') 'Arabic reasons'
            $body = @{PhoneNumber=$phone; Password=$password} | ConvertTo-Json
            $login = Invoke-RestMethod "$url/api/v1/Account/login" -Method Post -ContentType application/json -Body $body
            Assert-Check ($login.success -and $login.token) 'admin login'
            if ($attempt -eq 2) { Test-TripReviewApi $login $body }
            Assert-Check ((Invoke-Sql "SELECT COUNT(*) FROM HangFire.[Set] WHERE [Key]='recurring-jobs' AND Value='ResetDailyQueueAsync'") -eq '1') 'one daily queue reset'
            Assert-Check ((Invoke-Sql "SELECT Value FROM HangFire.[Hash] WHERE [Key]='recurring-job:ResetDailyQueueAsync' AND Field='TimeZoneId'") -eq 'Africa/Cairo') 'Cairo timezone'
            Assert-Check ((Invoke-Sql "SELECT COUNT(*) FROM HangFire.[Set] WHERE [Key]='recurring-jobs' AND Value='ReconcileTripSchedulesAsync'") -eq '1') 'one trip reconciliation job'
            Assert-Check ((Invoke-Sql "SELECT Value FROM HangFire.[Hash] WHERE [Key]='recurring-job:ReconcileTripSchedulesAsync' AND Field='Cron'") -eq '*/5 * * * *') 'reconciliation every five minutes'
        } finally {
            if (!$run.Process.HasExited) { $run.Process.Kill($true); $run.Process.WaitForExit() }
            $run.Process.Dispose()
        }
    }
} finally {
    $env:MSSQL_SA_PASSWORD = $oldSa
    if ($container -match '^[a-f0-9]{64}$') { docker rm -f $container | Out-Null }
    $webRoot.Delete()
    $work.Delete()
}
