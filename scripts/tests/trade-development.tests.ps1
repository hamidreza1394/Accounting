# Tests of scripts/Start-TradeDevelopment.ps1 and scripts/lib/TradeDevelopment.ps1 (Trade development launcher).
# Runs on PowerShell 7 (CI: Linux) and Windows. ASCII only.
#
#   * unit tests of the guards (database name, server locality, environment, secret masking, npm marker);
#   * launcher runs in a child PowerShell with stub dotnet/node/npm executables, so no SDK, no build and no
#     server start is needed: missing prerequisites, SDK mismatch, SQL Server unreachable, non-Development
#     environment, non-development database, secrets never printed;
#   * SQL Server tests (first run, re-run keeps data, decoy and foreign databases untouched) run only when
#     FARANOU_TEST_SQLSERVER is set (CI service container or scripts/dev/test-sqlserver.sh). Without it they are
#     reported as NOT RUN, never as passed.
# Usage: pwsh -NoProfile -File scripts/tests/trade-development.tests.ps1
$ErrorActionPreference = 'Stop'
$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '../..')).ProviderPath
$launcher = Join-Path $repoRoot 'scripts/Start-TradeDevelopment.ps1'
. (Join-Path $repoRoot 'scripts/lib/TradeDevelopment.ps1')
Initialize-DevMessages -Path (Join-Path $repoRoot 'scripts/lib/TradeDevelopment.messages.txt')
$pwshPath = (Get-Process -Id $PID).Path
$onWindows = ([Environment]::OSVersion.Platform -eq [PlatformID]::Win32NT)
$sandbox = Join-Path ([System.IO.Path]::GetTempPath()) ("faranou-tradedev-" + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $sandbox -Force | Out-Null
$script:passed = 0
$script:failed = 0
$script:notRun = New-Object System.Collections.Generic.List[string]

function Assert-True([string]$Name, [bool]$Condition, [string]$Detail = '') {
    if ($Condition) { Write-Host "ok   $Name"; $script:passed++ }
    else { Write-Host "FAIL $Name $Detail"; $script:failed++ }
}

function Use-Environment([hashtable]$Values, [scriptblock]$Body) {
    $saved = @{}
    foreach ($key in $Values.Keys) { $saved[$key] = [Environment]::GetEnvironmentVariable($key); [Environment]::SetEnvironmentVariable($key, $Values[$key]) }
    try { & $Body } finally { foreach ($key in $saved.Keys) { [Environment]::SetEnvironmentVariable($key, $saved[$key]) } }
}

# Stub executables: log their arguments to $STUB_LOG and answer the few queries the launcher makes.
function New-StubDirectory([string]$Name, [string]$DotnetVersion = '10.0.405', [string]$NodeVersion = 'v22.12.0', [switch]$WithoutDotnet, [switch]$WithoutNode, [switch]$DotnetFails) {
    $dir = Join-Path $sandbox $Name
    New-Item -ItemType Directory -Path $dir -Force | Out-Null
    function Write-Stub([string]$File, [string]$UnixBody, [string]$WindowsBody) {
        if ($onWindows) { Set-Content -LiteralPath (Join-Path $dir "$File.cmd") -Value $WindowsBody -Encoding ASCII }
        else {
            $path = Join-Path $dir $File
            Set-Content -LiteralPath $path -Value $UnixBody -Encoding ASCII
            & chmod +x $path
        }
    }
    if (-not $WithoutDotnet) {
        if ($DotnetFails) {
            Write-Stub 'dotnet' "#!/bin/sh`necho `"`$@`" >> `"`$STUB_LOG`"`ncase `"`$1`" in --version) echo 'A compatible .NET SDK was not found.' >&2; exit 145;; --list-sdks) echo '9.0.100 [/stub]';; esac`nexit 0`n" "@echo off`r`necho %* >> `"%STUB_LOG%`"`r`nif `"%1`"==`"--version`" (echo A compatible .NET SDK was not found. 1>&2 & exit /b 145)`r`nexit /b 0`r`n"
        }
        else {
            Write-Stub 'dotnet' "#!/bin/sh`necho `"`$@`" >> `"`$STUB_LOG`"`ncase `"`$1`" in --version) echo '$DotnetVersion';; --list-sdks) echo '$DotnetVersion [/stub]';; esac`nexit 0`n" "@echo off`r`necho %* >> `"%STUB_LOG%`"`r`nif `"%1`"==`"--version`" echo $DotnetVersion`r`nexit /b 0`r`n"
        }
    }
    if (-not $WithoutNode) {
        Write-Stub 'node' "#!/bin/sh`necho '$NodeVersion'`n" "@echo off`r`necho $NodeVersion`r`n"
        Write-Stub 'npm' "#!/bin/sh`necho `"`$@`" >> `"`$STUB_LOG`"`necho '10.9.0'`n" "@echo off`r`necho %* >> `"%STUB_LOG%`"`r`necho 10.9.0`r`n"
    }
    return $dir
}

function Invoke-Launcher([string[]]$Arguments, [hashtable]$Environment = @{}, [string]$StubDirectory) {
    $logDir = Join-Path $sandbox ("logs-" + [guid]::NewGuid().ToString('N'))
    $stubLog = Join-Path $sandbox ("stub-" + [guid]::NewGuid().ToString('N') + '.log')
    $values = @{ STUB_LOG = $stubLog; ASPNETCORE_ENVIRONMENT = $null; DOTNET_ENVIRONMENT = $null; FARANO_DEV_CONNECTIONSTRING = $null; FARANO_DEV_SQLSERVER = $null }
    foreach ($key in $Environment.Keys) { $values[$key] = $Environment[$key] }
    if ($StubDirectory) { $values['PATH'] = $StubDirectory }
    $result = @{ Code = -1; Output = '' }
    Use-Environment $values {
        $all = @('-NoProfile', '-NonInteractive', '-File', $launcher, '-LogDirectory', $logDir, '-NonInteractive') + $Arguments
        $text = & $pwshPath @all 2>&1 | Out-String
        $result['Code'] = $LASTEXITCODE
        $result['Output'] = $text
    }
    $log = ''
    if (Test-Path -LiteralPath $logDir) { $log = (Get-ChildItem -LiteralPath $logDir -Filter '*.log' | ForEach-Object { Get-Content -LiteralPath $_.FullName -Raw }) -join "`n" }
    $stub = ''
    if (Test-Path -LiteralPath $stubLog) { $stub = Get-Content -LiteralPath $stubLog -Raw }
    $result['Log'] = $log
    $result['Stub'] = $stub
    return $result
}

function Assert-ThrowsExit([string]$Name, [int]$Code, [scriptblock]$Body) {
    $actual = $null
    try { & $Body } catch { if ($_.Exception.Data.Contains('ExitCode')) { $actual = [int]$_.Exception.Data['ExitCode'] } else { $actual = "other: $($_.Exception.Message)" } }
    Assert-True $Name ($actual -eq $Code) "(expected exit $Code, got '$actual')"
}

try {
    Write-Host '== unit tests'
    foreach ($ok in 'Farano_TradeDev', 'Farano_Dev', 'faranou_tradedev', 'My_Farano_Development', 'FaranouTests_0123abcd_Dev') {
        Assert-True "database name accepted: $ok" (Test-DevDatabaseName $ok)
    }
    foreach ($bad in 'Farano', 'Faranou', 'TarazAvaDb', 'master', 'tempdb', 'Farano_Test', 'Farano_Dev;DROP DATABASE Farano', 'Farano Dev_Dev', '_Dev', '1Farano_Dev', 'Farano_Dev ', '', $null, ('A' * 60 + '_Dev')) {
        Assert-True "database name refused: '$bad'" (-not (Test-DevDatabaseName $bad))
    }
    foreach ($local in 'localhost', '.\SQLEXPRESS', '(localdb)\MSSQLLocalDB', 'tcp:127.0.0.1,1433', '(local)', [Environment]::MachineName) {
        Assert-True "server is local: $local" (Test-DevLocalSqlServer $local)
    }
    foreach ($remote in 'db.example.com', 'prod-sql\INST', '10.0.0.5,1433', '') {
        Assert-True "server is not local: '$remote'" (-not (Test-DevLocalSqlServer $remote))
    }

    $fxUnit = 'u' * 9
    $fxRegistered = 'r' * 9
    $fxPassword = 'p' * 9
    $fxPwd = 'w' * 9
    Add-DevSecret $fxRegistered
    $masked = Hide-DevSecret "x Server=a;Password=$fxPassword;Pwd = $fxPwd; y $fxRegistered z"
    Assert-True 'secrets are masked (Password=, Pwd=, registered value)' (($masked -notmatch $fxPassword) -and ($masked -notmatch $fxPwd) -and ($masked -notmatch $fxRegistered)) "-> $masked"

    $sdkInfo = Get-DevRequiredSdk -RepoRoot $repoRoot
    $globalJson = Get-Content -LiteralPath (Join-Path $repoRoot 'global.json') -Raw | ConvertFrom-Json
    Assert-True 'global.json version is read' ($sdkInfo.Version -eq $globalJson.sdk.version) "($($sdkInfo.Version))"
    $nodeNeed = Get-DevRequiredNode -RepoRoot $repoRoot
    Assert-True 'Node requirement is read from ClientApp/package.json' (($nodeNeed.Major -ge 22)) "($nodeNeed)"

    Use-Environment @{ ASPNETCORE_ENVIRONMENT = 'Production'; DOTNET_ENVIRONMENT = $null } { Assert-ThrowsExit 'Production environment is refused (13)' 13 { Assert-DevDevelopmentEnvironment } }
    Use-Environment @{ ASPNETCORE_ENVIRONMENT = $null; DOTNET_ENVIRONMENT = 'Staging' } { Assert-ThrowsExit 'DOTNET_ENVIRONMENT=Staging is refused (13)' 13 { Assert-DevDevelopmentEnvironment } }
    $guard = @{ Ok = $true }
    Use-Environment @{ ASPNETCORE_ENVIRONMENT = 'Development'; DOTNET_ENVIRONMENT = $null } { try { Assert-DevDevelopmentEnvironment } catch { $guard.Ok = $false } }
    Assert-True 'Development environment is accepted' $guard.Ok

    Assert-ThrowsExit 'explicit connection string with a non-development database is refused (14)' 14 {
        [void](Resolve-DevConnection -ConnectionString "Server=localhost;Database=Farano;User Id=sa;Password=$fxUnit" -ServerInstance 'localhost' -DatabaseName 'Farano_TradeDev')
    }
    Assert-ThrowsExit 'remote SQL Server is refused without -AllowRemoteSqlServer (14)' 14 {
        [void](Resolve-DevConnection -ConnectionString "Server=db.example.com;Database=Farano_Dev;User Id=sa;Password=$fxUnit" -ServerInstance 'localhost' -DatabaseName 'Farano_TradeDev')
    }
    $remoteAllowed = Resolve-DevConnection -ConnectionString "Server=db.example.com;Database=Farano_Dev;User Id=sa;Password=$fxUnit" -ServerInstance 'localhost' -DatabaseName 'Farano_TradeDev' -AllowRemoteSqlServer
    Assert-True 'remote SQL Server is accepted with -AllowRemoteSqlServer' ($remoteAllowed.Database -eq 'Farano_Dev')
    Assert-ThrowsExit 'malformed connection string is refused (20)' 20 { [void](Resolve-DevConnection -ConnectionString 'this is not a connection string' -ServerInstance 'localhost' -DatabaseName 'Farano_TradeDev') }
    $defaultName = Resolve-DevConnection -ConnectionString "Server=localhost;User Id=sa;Password=$fxUnit" -ServerInstance 'localhost' -DatabaseName 'Farano_TradeDev'
    Assert-True 'a connection string without database uses the development database name' ($defaultName.Database -eq 'Farano_TradeDev')

    $client = Join-Path $sandbox 'client'
    New-Item -ItemType Directory -Path $client -Force | Out-Null
    Set-Content -LiteralPath (Join-Path $client 'package-lock.json') -Value '{"v":1}' -Encoding ASCII
    Assert-True 'npm install needed when node_modules is missing' (Test-DevNpmInstallNeeded -ClientDirectory $client)
    New-Item -ItemType Directory -Path (Join-Path $client 'node_modules') -Force | Out-Null
    Assert-True 'npm install needed when the marker is missing' (Test-DevNpmInstallNeeded -ClientDirectory $client)
    Save-DevNpmInstallMarker -ClientDirectory $client
    Assert-True 'npm install skipped when package-lock.json is unchanged' (-not (Test-DevNpmInstallNeeded -ClientDirectory $client))
    Set-Content -LiteralPath (Join-Path $client 'package-lock.json') -Value '{"v":2}' -Encoding ASCII
    Assert-True 'npm install needed again when package-lock.json changed' (Test-DevNpmInstallNeeded -ClientDirectory $client)

    Write-Host '== launcher runs (stub dotnet/node/npm)'
    $good = New-StubDirectory 'stubs-good'
    $r = Invoke-Launcher @('-CheckOnly') @{ ASPNETCORE_ENVIRONMENT = 'Production' } $good
    Assert-True 'outside Development: exit 13, nothing else runs' (($r.Code -eq 13) -and ($r.Output -match 'Refusing to run') -and (-not $r.Stub)) "(exit $($r.Code))"
    Assert-True 'messages are printed in English and Persian' (($r.Output -match 'Refusing to run') -and ($r.Output -match '\u0627\u062C\u0631\u0627 \u0645\u062A\u0648\u0642\u0641 \u0634\u062F'))

    $r = Invoke-Launcher @('-CheckOnly', '-DatabaseName', 'Farano', '-ServerInstance', '127.0.0.1,1') @{} $good
    Assert-True 'main database name: exit 14 before any SQL connection' (($r.Code -eq 14) -and ($r.Output -match "Refusing database 'Farano'") -and ($r.Output -notmatch 'could not be reached')) "(exit $($r.Code))"

    $r = Invoke-Launcher @('-CheckOnly', '-ServerInstance', 'db.example.com') @{} $good
    Assert-True 'remote SQL Server is refused (14)' (($r.Code -eq 14) -and ($r.Output -match 'not a local instance')) "(exit $($r.Code))"

    $none = New-StubDirectory 'stubs-none' -WithoutDotnet -WithoutNode
    $r = Invoke-Launcher @('-CheckOnly') @{} $none
    Assert-True 'missing .NET SDK: exit 10 with a clear message' (($r.Code -eq 10) -and ($r.Output -match '\.NET SDK was not found') -and ($r.Output -match $globalJson.sdk.version)) "(exit $($r.Code))"

    $noNode = New-StubDirectory 'stubs-no-node' -WithoutNode
    $r = Invoke-Launcher @('-CheckOnly') @{} $noNode
    Assert-True 'missing Node.js: exit 11 with a clear message' (($r.Code -eq 11) -and ($r.Output -match 'Node\.js was not found')) "(exit $($r.Code))"

    $oldNode = New-StubDirectory 'stubs-old-node' -NodeVersion 'v18.0.0'
    $r = Invoke-Launcher @('-CheckOnly') @{} $oldNode
    Assert-True 'Node.js older than ClientApp requires: exit 11' (($r.Code -eq 11) -and ($r.Output -match 'too old')) "(exit $($r.Code))"

    $failing = New-StubDirectory 'stubs-sdk-fails' -DotnetFails
    $r = Invoke-Launcher @('-CheckOnly') @{} $failing
    Assert-True 'no SDK matches global.json: exit 10' (($r.Code -eq 10) -and ($r.Output -match 'global\.json')) "(exit $($r.Code))"

    $oldSdk = New-StubDirectory 'stubs-old-sdk' -DotnetVersion '9.0.100'
    $r = Invoke-Launcher @('-CheckOnly') @{} $oldSdk
    Assert-True 'resolved SDK older than global.json: exit 10' (($r.Code -eq 10) -and ($r.Output -match 'global\.json')) "(exit $($r.Code))"

    $r = Invoke-Launcher @('-CheckOnly', '-ServerInstance', '127.0.0.1,1') @{} $good
    Assert-True 'SQL Server connection failure: exit 12 with a clear message' (($r.Code -eq 12) -and ($r.Output -match 'SQL Server could not be reached')) "(exit $($r.Code))"
    Assert-True 'SQL Server connection failure: nothing was built or started' (($r.Stub -notmatch 'build') -and ($r.Stub -notmatch '(^|\s)run(\s|$)') -and ($r.Stub -notmatch 'ci')) "(stub log: $($r.Stub))"
    Assert-True 'a log file with the failure exists' ($r.Log -match 'SQL Server could not be reached')

    $fixtureSecret = 'z' * 11
    $conn = "Server=127.0.0.1,1;Database=Farano_TradeDev;User Id=fixture_user;Password=$fixtureSecret;Connect Timeout=3"
    $r = Invoke-Launcher @('-CheckOnly') @{ FARANO_DEV_CONNECTIONSTRING = $conn } $good
    Assert-True 'explicit connection string that cannot connect: exit 12' ($r.Code -eq 12) "(exit $($r.Code))"
    Assert-True 'the password never appears in the console output or in the log' (($r.Output -notmatch $fixtureSecret) -and ($r.Log -notmatch $fixtureSecret))

    Write-Host '== SQL Server tests'
    if ([string]::IsNullOrWhiteSpace($env:FARANOU_TEST_SQLSERVER)) {
        $script:notRun.Add('SQL Server tests (first run, re-run keeps data, decoy and foreign databases): FARANOU_TEST_SQLSERVER is not set')
        Write-Host 'NOT RUN SQL Server tests: FARANOU_TEST_SQLSERVER is not set'
    }
    elseif (-not (Test-DevSqlClientAvailable)) {
        $script:notRun.Add('SQL Server tests: no SQL client library in this PowerShell')
        Write-Host 'NOT RUN SQL Server tests: no SQL client library in this PowerShell'
    }
    else {
        $run = [guid]::NewGuid().ToString('N').Substring(0, 8)
        $base = New-Object System.Data.SqlClient.SqlConnectionStringBuilder($env:FARANOU_TEST_SQLSERVER)
        $base['Initial Catalog'] = 'master'
        $master = $base.ConnectionString
        $created = New-Object System.Collections.Generic.List[string]
        function New-ConnFor([string]$Database) {
            $b = New-Object System.Data.SqlClient.SqlConnectionStringBuilder($master)
            $b['Initial Catalog'] = $Database
            return $b.ConnectionString
        }
        function Invoke-InDb([string]$Database, [string]$Sql) { return Invoke-DevSqlScalar -ConnectionString (New-ConnFor $Database) -Sql $Sql }
        function Get-DatabaseNames { $c = New-Object System.Data.SqlClient.SqlConnection($master); $c.Open(); $cmd = $c.CreateCommand(); $cmd.CommandText = 'SELECT name FROM sys.databases ORDER BY name'; $reader = $cmd.ExecuteReader(); $names = @(); while ($reader.Read()) { $names += $reader.GetString(0) }; $c.Dispose(); return ($names -join ',') }
        function Test-DevMarker([string]$Database) { return ($null -ne (Invoke-InDb $Database "SELECT CAST(value AS nvarchar(100)) FROM sys.extended_properties WHERE class = 0 AND name = N'Farano.DevDatabase'")) }
        function Invoke-DbLauncher([string]$Database, [string[]]$Extra = @()) {
            return Invoke-Launcher (@('-NoRun', '-SkipFrontend', '-SkipBackendBuild', '-NoBrowser') + $Extra) @{ FARANO_DEV_CONNECTIONSTRING = (New-ConnFor $Database) } $good
        }
        try {
            $devDb = "FaranoTests_${run}_TradeDev"
            $decoy = "FaranoTests_${run}_main"
            $foreignDb = "FaranoTests_${run}_Foreign_Dev"
            $emptyDb = "FaranoTests_${run}_Empty_Dev"

            # a non-development database with data that must never change
            [void](Invoke-DevSqlScalar -ConnectionString $master -Sql "CREATE DATABASE [$decoy]"); $created.Add($decoy)
            [void](Invoke-InDb $decoy 'CREATE TABLE dbo.Customer (Id int NOT NULL, Name nvarchar(50) NOT NULL); INSERT dbo.Customer VALUES (1, N''row-a''), (2, N''row-b'');')
            $before = Get-DatabaseNames

            $r = Invoke-DbLauncher $devDb
            $created.Add($devDb)
            Assert-True 'first run: exit 0 and the development database is created' (($r.Code -eq 0) -and ($r.Output -match 'was created') -and ($null -ne (Invoke-DevSqlScalar -ConnectionString $master -Sql 'SELECT DB_ID(@n)' -Parameters @{ n = $devDb }))) "(exit $($r.Code))`n$($r.Output)"
            Assert-True 'first run: the development marker is set' (Test-DevMarker $devDb)
            Assert-True 'first run: nothing was built or started (stub log has no build/run)' (($r.Stub -notmatch 'build') -and ($r.Stub -notmatch '(^|\s)run(\s|$)'))
            $sqlPassword = [string]$base['Password']
            Assert-True 'first run: the SQL password is neither in the output nor in the log' ((-not $sqlPassword) -or (($r.Output.IndexOf($sqlPassword) -lt 0) -and ($r.Log.IndexOf($sqlPassword) -lt 0)))
            Assert-True 'first run: only the secrets-hint wording mentions Password (no value)' (@($r.Output -split "`n" | Where-Object { $_ -match 'Password' } | Where-Object { $_ -notmatch 'MasterPassword' }).Count -eq 0)

            [void](Invoke-InDb $devDb 'CREATE TABLE dbo.Sentinel (Id int NOT NULL); INSERT dbo.Sentinel VALUES (41), (42);')
            $r = Invoke-DbLauncher $devDb
            $rows = [int](Invoke-InDb $devDb 'SELECT COUNT(*) FROM dbo.Sentinel')
            Assert-True 're-run: exit 0, database identified, existing data kept' (($r.Code -eq 0) -and ($r.Output -match 'already exists') -and ($rows -eq 2)) "(exit $($r.Code), rows $rows)"
            $r = Invoke-DbLauncher $devDb @('-CheckOnly')
            Assert-True 're-run with -CheckOnly: exit 0 and no change' (($r.Code -eq 0) -and ([int](Invoke-InDb $devDb 'SELECT COUNT(*) FROM dbo.Sentinel') -eq 2))

            $decoyRows = [int](Invoke-InDb $decoy 'SELECT COUNT(*) FROM dbo.Customer')
            $r = Invoke-DbLauncher $decoy
            Assert-True 'a non-development database name is refused (14) and its data is unchanged' (($r.Code -eq 14) -and ($decoyRows -eq 2) -and ([int](Invoke-InDb $decoy 'SELECT COUNT(*) FROM dbo.Customer') -eq 2) -and (-not (Test-DevMarker $decoy))) "(exit $($r.Code))"
            Assert-True 'non-development database was not marked' (-not (Test-DevMarker $decoy))

            # existing, unmarked, non-empty database with a development-looking name: refused, untouched
            [void](Invoke-DevSqlScalar -ConnectionString $master -Sql "CREATE DATABASE [$foreignDb]"); $created.Add($foreignDb)
            [void](Invoke-InDb $foreignDb 'CREATE TABLE dbo.Orders (Id int NOT NULL); INSERT dbo.Orders VALUES (7);')
            $r = Invoke-DbLauncher $foreignDb
            Assert-True 'foreign non-empty database: exit 15, not marked, data intact' (($r.Code -eq 15) -and (-not (Test-DevMarker $foreignDb)) -and ([int](Invoke-InDb $foreignDb 'SELECT COUNT(*) FROM dbo.Orders') -eq 1)) "(exit $($r.Code))"
            $r = Invoke-DbLauncher $foreignDb @('-AdoptExistingDatabase')
            Assert-True '-AdoptExistingDatabase marks it and keeps the data' (($r.Code -eq 0) -and (Test-DevMarker $foreignDb) -and ([int](Invoke-InDb $foreignDb 'SELECT COUNT(*) FROM dbo.Orders') -eq 1)) "(exit $($r.Code))"

            # existing empty database is adopted without a flag
            [void](Invoke-DevSqlScalar -ConnectionString $master -Sql "CREATE DATABASE [$emptyDb]"); $created.Add($emptyDb)
            $r = Invoke-DbLauncher $emptyDb
            Assert-True 'empty existing database is adopted' (($r.Code -eq 0) -and (Test-DevMarker $emptyDb)) "(exit $($r.Code))"

            # no database other than the ones this test created changed (names), and the decoy kept its rows
            $after = Get-DatabaseNames
            Assert-True 'the set of databases only differs by the databases this test created' ((($after -split ',' | Where-Object { $_ -notmatch "^FaranoTests_${run}_" }) -join ',') -eq (($before -split ',' | Where-Object { $_ -notmatch "^FaranoTests_${run}_" }) -join ','))
        }
        finally {
            foreach ($name in $created) {
                try { [void](Invoke-DevSqlScalar -ConnectionString $master -Sql 'DECLARE @s nvarchar(max) = N''ALTER DATABASE '' + QUOTENAME(@n) + N'' SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE '' + QUOTENAME(@n); EXEC sys.sp_executesql @s;' -Parameters @{ n = $name }) } catch { Write-Host "cleanup of $name failed: $($_.Exception.Message)" }
            }
        }
    }
}
finally {
    if (Test-Path -LiteralPath $sandbox) { Remove-Item -LiteralPath $sandbox -Recurse -Force -ErrorAction SilentlyContinue }
}

Write-Host ''
Write-Host "passed: $($script:passed), failed: $($script:failed), not run: $($script:notRun.Count)"
foreach ($item in $script:notRun) { Write-Host "NOT RUN: $item" }
if ($script:failed -gt 0) { exit 1 }
exit 0
