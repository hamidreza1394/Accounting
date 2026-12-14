<#
.SYNOPSIS
    Prepares the Development environment of Farano and starts the server for Foreign Trade (Trade) testing.

.DESCRIPTION
    One command instead of a list of manual steps: checks the prerequisites (.NET SDK per global.json, Node.js,
    npm, SQL Server), creates or identifies a dedicated development database, installs and builds ClientApp,
    builds the server and starts it as Development with the Development-only settings enabled for that process:
        DevelopmentLicenseBypass__EnableTrade=true, Database__ApplyMigrations=true, Database__ApplyTradeMigrations=true.

    Safety (see docs/DEVELOPMENT.md): the server only ever runs as Development; the database name must end in
    _Dev, _TradeDev or _Development; an existing database is only used when this launcher created it (marker) or
    when it is empty; nothing is dropped, reset or recreated; no file, password or connection string is written;
    Production licensing is not touched; certificates are never removed and are trusted only with your approval.
    The launcher can be re-run at any time.

    Exit codes: 0 ok, 10 .NET SDK, 11 Node/npm, 12 SQL Server, 13 not Development, 14 unsafe database target,
    15 foreign database, 16 build failed, 17 ClientApp failed, 19 server failed, 20 bad argument.

.PARAMETER ServerInstance   SQL Server instance (default: first reachable of localhost, .\SQLEXPRESS, localhost\SQLSERVER2025, (localdb)\MSSQLLocalDB, or $env:FARANO_DEV_SQLSERVER).
.PARAMETER DatabaseName     Development database (default Farano_TradeDev); must end in _Dev, _TradeDev or _Development.
.PARAMETER ConnectionString Full connection string for SQL Login setups. Prefer the environment variable FARANO_DEV_CONNECTIONSTRING (a command line is visible to other users).
.PARAMETER AllowRemoteSqlServer   Allows a non-local SQL Server (the database name rule still applies).
.PARAMETER AdoptExistingDatabase  Marks an existing non-empty database with the development marker (only if it really is yours).
.PARAMETER TrustDevCertificate    Runs "dotnet dev-certs https --trust" when the HTTPS development certificate is not trusted.
.PARAMETER NonInteractive  Never asks questions.
.PARAMETER NoBrowser       Does not open the browser.
.PARAMETER CheckOnly       Only checks prerequisites, SQL Server and the database state; creates and builds nothing.
.PARAMETER NoRun           Prepares everything (database, ClientApp, build) but does not start the server.
.PARAMETER SkipFrontend    Skips the ClientApp install and build (diagnostics and tests).
.PARAMETER SkipBackendBuild Skips dotnet build and starts with --no-build (diagnostics and tests).
.PARAMETER LogDirectory    Log directory (default artifacts/dev-logs, ignored by Git).
#>
[CmdletBinding()]
param(
    [string]$ServerInstance,
    [string]$DatabaseName = 'Farano_TradeDev',
    [string]$ConnectionString,
    [switch]$AllowRemoteSqlServer,
    [switch]$AdoptExistingDatabase,
    [switch]$TrustDevCertificate,
    [switch]$NonInteractive,
    [switch]$NoBrowser,
    [switch]$CheckOnly,
    [switch]$NoRun,
    [switch]$SkipFrontend,
    [switch]$SkipBackendBuild,
    [string]$LogDirectory
)

$ErrorActionPreference = 'Stop'
$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..')).ProviderPath
. (Join-Path $PSScriptRoot 'lib/TradeDevelopment.ps1')
try { [Console]::OutputEncoding = New-Object System.Text.UTF8Encoding($false) } catch { }
Initialize-DevMessages -Path (Join-Path $PSScriptRoot 'lib/TradeDevelopment.messages.txt')
if (-not $LogDirectory) { $LogDirectory = Join-Path $repoRoot 'artifacts/dev-logs' }
$logFile = Set-DevLogFile -Directory $LogDirectory

# Environment variables set for the started server only; restored when the launcher ends.
$serverEnvironment = [ordered]@{}
$savedEnvironment = @{}
$exitCode = 0

try {
    Write-DevMessage -Key banner -Level STEP
    Write-DevMessage -Key log_path -Arguments @($logFile)

    # 1. Never outside Development.
    Assert-DevDevelopmentEnvironment

    # 2. Database target rules are checked before anything connects.
    if ([string]::IsNullOrWhiteSpace($ConnectionString)) { $ConnectionString = $env:FARANO_DEV_CONNECTIONSTRING }
    $requestedServer = $ServerInstance
    if ([string]::IsNullOrWhiteSpace($requestedServer)) { $requestedServer = $env:FARANO_DEV_SQLSERVER }
    $placeholderServer = $requestedServer
    if ([string]::IsNullOrWhiteSpace($placeholderServer)) { $placeholderServer = 'localhost' }
    $connection = Resolve-DevConnection -ConnectionString $ConnectionString -ServerInstance $placeholderServer -DatabaseName $DatabaseName -AllowRemoteSqlServer:$AllowRemoteSqlServer

    # 3. Prerequisites.
    Write-DevLog -Text '==> Prerequisites' -Level STEP
    $sdk = Test-DevDotnetSdk -RepoRoot $repoRoot
    $tools = Test-DevNodeNpm -RepoRoot $repoRoot
    Write-DevMessage -Key prerequisites_ok -Arguments @($sdk, $tools.Node, $tools.Npm)

    # 4. SQL Server and the dedicated development database.
    Write-DevLog -Text '==> SQL Server' -Level STEP
    if ($connection.Explicit) {
        try { [void](Invoke-DevSqlScalar -ConnectionString (New-DevMasterConnectionString -Connection $connection) -Sql 'SELECT 1') }
        catch { Stop-DevLauncher -Code $script:DevExit.SqlConnection -Key 'sql_unreachable' -Arguments @($connection.Server, $_.Exception.Message) }
    }
    else {
        $found = Find-DevSqlServer -Requested $requestedServer
        if (-not $found) {
            $tried = $requestedServer
            if ([string]::IsNullOrWhiteSpace($tried)) { $tried = 'localhost, .\SQLEXPRESS, localhost\SQLSERVER2025, (localdb)\MSSQLLocalDB' }
            Stop-DevLauncher -Code $script:DevExit.SqlConnection -Key 'sql_unreachable' -Arguments @($tried, 'no instance accepted a Windows-authenticated connection')
        }
        $connection.Builder['Data Source'] = $found
        $connection.Server = $found
    }
    Write-DevMessage -Key sql_server_found -Arguments @($connection.Server, $connection.Database)
    try {
        $dbResult = Confirm-DevDatabase -Connection $connection -AdoptExistingDatabase:$AdoptExistingDatabase -CheckOnly:$CheckOnly
    }
    catch {
        if ($_.Exception.Data.Contains('ExitCode')) { throw }
        Stop-DevLauncher -Code $script:DevExit.SqlConnection -Key 'sql_unreachable' -Arguments @($connection.Server, $_.Exception.Message)
    }
    $dbKeys = @{ Created = 'database_created'; Identified = 'database_identified'; Adopted = 'database_adopted'; WouldCreate = 'database_would_create'; WouldAdopt = 'database_would_adopt' }
    Write-DevMessage -Key $dbKeys[$dbResult] -Arguments @($connection.Database)

    # 5. HTTPS development certificate: detect, explain, never delete or weaken without approval.
    Write-DevLog -Text '==> HTTPS' -Level STEP
    $urls = Get-DevApplicationUrls -RepoRoot $repoRoot
    $certState = Get-DevCertificateState
    Write-DevMessage -Key https_status -Arguments @($certState)
    if ($certState -ne 'Trusted') {
        Write-DevMessage -Key https_problem -Level WARN
        $approved = [bool]$TrustDevCertificate
        $canAsk = (-not $NonInteractive) -and (-not $CheckOnly) -and (-not $NoRun) -and [Environment]::UserInteractive
        if ($canAsk) { try { $canAsk = -not [Console]::IsInputRedirected } catch { $canAsk = $false } }
        if (-not $approved -and $canAsk) {
            Write-DevMessage -Key https_prompt
            $answer = Read-Host
            $approved = ($answer -match '^(?i)\s*(y|yes)\s*$')
        }
        if ($approved -and -not $CheckOnly) {
            if (Test-DevWindows) {
                Write-DevMessage -Key https_trusting
                $trustExit = Invoke-DevCommand -Title 'dotnet dev-certs https --trust' -FilePath 'dotnet' -Arguments @('dev-certs', 'https', '--trust')
                $certState = Get-DevCertificateState
                if ($trustExit -ne 0 -or $certState -ne 'Trusted') { Write-DevMessage -Key https_trust_failed -Level WARN }
            }
            else { Write-DevMessage -Key https_trust_failed -Level WARN }
        }
    }
    $listen = "$($urls.Https);$($urls.Http)"
    $primaryUrl = $urls.Https
    if ($certState -eq 'Missing') {
        $listen = $urls.Http
        $primaryUrl = $urls.Http
        Write-DevMessage -Key https_http_only -Level WARN
    }
    elseif ($certState -eq 'NotTrusted') { Write-DevMessage -Key https_untrusted_browser -Level WARN }
    foreach ($url in ($listen -split ';')) {
        $port = ([uri]$url).Port
        if (-not (Test-DevPortFree -Port $port)) { Write-DevMessage -Key port_busy -Arguments @($port) -Level WARN }
    }

    if ($CheckOnly) {
        Write-DevMessage -Key url_line -Arguments @($primaryUrl)
        Write-DevMessage -Key check_done
        return
    }

    # 6. ClientApp (npm ci only when needed) and server build.
    $client = Join-Path $repoRoot 'ClientApp'
    if (-not $SkipFrontend) {
        if (Test-DevNpmInstallNeeded -ClientDirectory $client) {
            Write-DevMessage -Key frontend_install -Level STEP
            $code = Invoke-DevCommand -Title 'npm ci' -FilePath 'npm' -Arguments @('ci', '--no-fund', '--no-audit') -WorkingDirectory $client
            if ($code -ne 0) { Stop-DevLauncher -Code $script:DevExit.Frontend -Key 'npm_ci_failed' -Arguments @($code, $logFile) }
            Save-DevNpmInstallMarker -ClientDirectory $client
        }
        else { Write-DevMessage -Key frontend_install_skipped }
        Write-DevMessage -Key frontend_build -Level STEP
        $code = Invoke-DevCommand -Title 'npm run build' -FilePath 'npm' -Arguments @('run', 'build') -WorkingDirectory $client
        if ($code -ne 0) { Stop-DevLauncher -Code $script:DevExit.Frontend -Key 'npm_build_failed' -Arguments @($code, $logFile) }
    }
    if (-not $SkipBackendBuild) {
        Write-DevMessage -Key backend_build -Level STEP
        $code = Invoke-DevCommand -Title 'dotnet build' -FilePath 'dotnet' -WorkingDirectory $repoRoot -Arguments @('build', 'Server/Server.csproj', '--configuration', 'Debug', '-p:FaranouSkipClientAppBuild=true', '--nologo')
        if ($code -ne 0) { Stop-DevLauncher -Code $script:DevExit.Build -Key 'build_failed' -Arguments @($code, $logFile) }
    }

    # 7. Development-only settings, for the server process only (never written to a file).
    $serverEnvironment['ASPNETCORE_ENVIRONMENT'] = 'Development'
    $serverEnvironment['DOTNET_ENVIRONMENT'] = 'Development'
    $serverEnvironment['DevelopmentLicenseBypass__EnableTrade'] = 'true'
    $serverEnvironment['Database__ApplyMigrations'] = 'true'
    $serverEnvironment['Database__ApplyTradeMigrations'] = 'true'
    $serverEnvironment['ConnectionStrings__ConnectionString'] = $connection.Builder.ConnectionString
    # The startup upgrade rejects a migration connection that points at another database; keep both on the selected one.
    $serverEnvironment['ConnectionStrings__MigrationConnectionString'] = $connection.Builder.ConnectionString
    Add-DevSecret $connection.Builder.ConnectionString
    foreach ($name in $serverEnvironment.Keys) {
        $savedEnvironment[$name] = [Environment]::GetEnvironmentVariable($name)
        [Environment]::SetEnvironmentVariable($name, [string]$serverEnvironment[$name])
    }
    Write-DevMessage -Key settings_header -Level STEP
    foreach ($name in $serverEnvironment.Keys) {
        if ($name -like 'ConnectionStrings__*') { Write-DevLog -Text "  $name = <$($connection.Server) / $($connection.Database)>" }
        else { Write-DevLog -Text "  $name = $($serverEnvironment[$name])" }
    }
    Write-DevMessage -Key settings_licensing
    Write-DevMessage -Key login_hint

    if ($NoRun) {
        Write-DevMessage -Key url_line -Arguments @($primaryUrl)
        Write-DevMessage -Key prepared
        return
    }

    # 8. Run. The address is printed again, and the browser opened, when the server reports it has started.
    Write-DevMessage -Key url_line -Arguments @($primaryUrl) -Level STEP
    Write-DevMessage -Key starting
    $state = @{ Announced = $false }
    $onLine = {
        param($line)
        if (-not $state.Announced -and $line -match 'Application started') {
            $state.Announced = $true
            Write-DevMessage -Key server_started -Level STEP
            Write-DevMessage -Key url_line -Arguments @($primaryUrl) -Level STEP
            if (-not $NoBrowser -and -not $NonInteractive) {
                try {
                    if (Test-DevWindows) { Start-Process $primaryUrl }
                    elseif (Get-Command xdg-open -ErrorAction SilentlyContinue) { Start-Process xdg-open -ArgumentList $primaryUrl }
                    elseif (Get-Command open -ErrorAction SilentlyContinue) { Start-Process open -ArgumentList $primaryUrl }
                } catch { Write-DevLog -Text "Browser could not be opened: $($_.Exception.Message)" -Level WARN }
            }
        }
    }
    $serverDirectory = Join-Path $repoRoot 'Server'
    $code = Invoke-DevCommand -Title 'dotnet run (Development)' -FilePath 'dotnet' -WorkingDirectory $serverDirectory -OnLine $onLine `
        -Arguments @('run', '--no-build', '--no-launch-profile', '--urls', $listen)
    if ($state.Announced) {
        # A stop after startup (Ctrl+C or a normal shutdown) is not a failure; a crash with another code is.
        $interrupted = @(0, 130, 143, -1073741510)
        if ($code -in $interrupted) { Write-DevMessage -Key server_stopped }
        else { Stop-DevLauncher -Code $script:DevExit.ServerStart -Key 'server_crashed' -Arguments @($code, $logFile) }
    }
    elseif ($code -ne 0) { Stop-DevLauncher -Code $script:DevExit.ServerStart -Key 'server_failed' -Arguments @($code, $logFile) }
}
catch {
    if ($_.Exception.Data.Contains('ExitCode')) {
        $exitCode = [int]$_.Exception.Data['ExitCode']
    }
    else {
        $exitCode = $script:DevExit.ServerStart
        Write-DevMessage -Key unexpected -Arguments @((Hide-DevSecret $_.Exception.Message), $logFile) -Level ERROR
    }
}
finally {
    foreach ($name in $savedEnvironment.Keys) { [Environment]::SetEnvironmentVariable($name, $savedEnvironment[$name]) }
}
if ($exitCode -ne 0) { Write-DevLog -Text "Exit code: $exitCode (log: $logFile)" -Level ERROR }
exit $exitCode
