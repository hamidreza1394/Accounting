# Helper functions of scripts/Start-TradeDevelopment.ps1 (Development launcher of the Foreign Trade module).
# Dot-source this file; it defines functions only and has no side effects when loaded.
#
# Design rules (see docs/DEVELOPMENT.md, section "Trade development launcher"):
#   * Windows PowerShell 5.1 and PowerShell 7 compatible; this file is ASCII only. Persian texts live in
#     scripts/lib/TradeDevelopment.messages.txt (UTF-8) and are read with an explicit encoding.
#   * Nothing here writes a tracked file, a password or a connection string. Configuration for the started
#     server is passed only through environment variables of the launcher process (and its child).
#   * Every failure ends in Stop-DevLauncher, which carries a stable exit code (see $script:DevExit).

Set-StrictMode -Version 2.0

$script:DevExit = @{
    Ok             = 0
    Prerequisite   = 10   # .NET SDK missing or not matching global.json
    NodeNpm        = 11   # Node.js / npm missing or too old
    SqlConnection  = 12   # SQL Server cannot be reached / client library missing
    NotDevelopment = 13   # the environment is not Development
    UnsafeDatabase = 14   # database name / server is not a Development target
    ForeignDatabase = 15  # a database with that name exists but was not created for development
    Build          = 16   # dotnet restore/build failed
    Frontend       = 17   # npm ci / npm run build failed
    ServerStart    = 19   # the server stopped with an error
    BadArgument    = 20   # invalid parameter or connection string
}

$script:DevLogFile = $null
$script:DevSecrets = New-Object System.Collections.Generic.List[string]
$script:DevMessages = $null

# ---------------------------------------------------------------- messages and logging

function Initialize-DevMessages {
    param([Parameter(Mandatory)][string]$Path)
    $table = @{}
    if (Test-Path -LiteralPath $Path) {
        foreach ($line in [System.IO.File]::ReadAllLines($Path, (New-Object System.Text.UTF8Encoding($false)))) {
            if ($line -match '^\s*#' -or $line -notmatch '=') { continue }
            $index = $line.IndexOf('=')
            $table[$line.Substring(0, $index).Trim()] = $line.Substring($index + 1)
        }
    }
    $script:DevMessages = $table
}

function Add-DevSecret {
    param([string]$Value)
    if (-not [string]::IsNullOrEmpty($Value) -and -not $script:DevSecrets.Contains($Value)) { [void]$script:DevSecrets.Add($Value) }
}

function Hide-DevSecret {
    param([AllowNull()][string]$Text)
    if ($null -eq $Text) { return '' }
    foreach ($secret in $script:DevSecrets) { $Text = $Text.Replace($secret, '***') }
    return [regex]::Replace($Text, '(?i)\b(password|pwd)\s*=\s*[^;"''\s]*', '$1=***')
}

function Set-DevLogFile {
    param([Parameter(Mandatory)][string]$Directory)
    if (-not (Test-Path -LiteralPath $Directory)) { New-Item -ItemType Directory -Path $Directory -Force | Out-Null }
    $script:DevLogFile = Join-Path $Directory ("trade-dev-{0}.log" -f (Get-Date -Format 'yyyyMMdd-HHmmss'))
    return $script:DevLogFile
}

function Write-DevLog {
    param(
        [Parameter(Mandatory)][AllowEmptyString()][string]$Text,
        [ValidateSet('INFO', 'WARN', 'ERROR', 'STEP', 'RAW')][string]$Level = 'INFO',
        [switch]$NoConsole
    )
    $clean = Hide-DevSecret $Text
    if ($script:DevLogFile) {
        $stamp = (Get-Date).ToString('yyyy-MM-dd HH:mm:ss')
        [System.IO.File]::AppendAllText($script:DevLogFile, ("{0} [{1}] {2}{3}" -f $stamp, $Level, $clean, [Environment]::NewLine), (New-Object System.Text.UTF8Encoding($true)))
    }
    if ($NoConsole) { return }
    switch ($Level) {
        'ERROR' { Write-Host $clean -ForegroundColor Red }
        'WARN'  { Write-Host $clean -ForegroundColor Yellow }
        'STEP'  { Write-Host $clean -ForegroundColor Cyan }
        default { Write-Host $clean }
    }
}

# Writes the English and the Persian text of a catalog entry (scripts/lib/TradeDevelopment.messages.txt).
function Write-DevMessage {
    param(
        [Parameter(Mandatory)][string]$Key,
        [object[]]$Arguments = @(),
        [ValidateSet('INFO', 'WARN', 'ERROR', 'STEP')][string]$Level = 'INFO'
    )
    foreach ($language in 'en', 'fa') {
        $template = $null
        if ($script:DevMessages -and $script:DevMessages.ContainsKey("$Key.$language")) { $template = $script:DevMessages["$Key.$language"] }
        if (-not $template) { if ($language -eq 'en') { $template = $Key } else { continue } }
        $text = $template
        if ($Arguments.Count -gt 0) { $text = [string]::Format($template, $Arguments) }
        Write-DevLog -Text $text -Level $Level
    }
}

# Reports an error with its catalog message and ends the launcher with a stable exit code.
function Stop-DevLauncher {
    param(
        [Parameter(Mandatory)][int]$Code,
        [Parameter(Mandatory)][string]$Key,
        [object[]]$Arguments = @()
    )
    Write-DevMessage -Key $Key -Arguments $Arguments -Level ERROR
    $exception = New-Object System.Exception("trade-dev:$Key")
    $exception.Data['ExitCode'] = $Code
    throw $exception
}

# ---------------------------------------------------------------- environment guard

# The launcher only ever runs the server as Development. An already configured other environment
# (for example a shell where ASPNETCORE_ENVIRONMENT=Production) is refused, never overridden silently.
function Assert-DevDevelopmentEnvironment {
    foreach ($name in 'ASPNETCORE_ENVIRONMENT', 'DOTNET_ENVIRONMENT') {
        $value = [Environment]::GetEnvironmentVariable($name)
        if (-not [string]::IsNullOrWhiteSpace($value) -and $value.Trim() -ne 'Development') {
            Stop-DevLauncher -Code $script:DevExit.NotDevelopment -Key 'env_not_development' -Arguments @($name, $value)
        }
    }
}

# ---------------------------------------------------------------- database target rules

# A Development database name must end in _Dev, _TradeDev or _Development and use plain identifier
# characters only. This keeps the launcher away from the main database (for example "Farano") and
# from system databases, and makes the name safe for a QUOTENAME-d CREATE DATABASE.
function Test-DevDatabaseName {
    param([AllowNull()][string]$Name)
    if ([string]::IsNullOrWhiteSpace($Name)) { return $false }
    return ($Name -match '^(?i)[A-Za-z][A-Za-z0-9_]{0,40}_(Dev|TradeDev|Development)$')
}

function Test-DevLocalSqlServer {
    param([AllowNull()][string]$DataSource)
    if ([string]::IsNullOrWhiteSpace($DataSource)) { return $false }
    $host_ = $DataSource.Trim()
    $host_ = $host_ -replace '^(?i)(tcp|np|lpc):', ''
    $host_ = ($host_ -split '[\\,]')[0].Trim().Trim('[', ']')
    if ($host_ -match '^(?i)\(localdb\)$') { return $true }
    $locals = @('.', 'localhost', '(local)', '127.0.0.1', '::1', [Environment]::MachineName)
    foreach ($candidate in $locals) { if ($host_ -ieq $candidate) { return $true } }
    return $false
}

function Test-DevSqlClientAvailable {
    try { [void][System.Data.SqlClient.SqlConnection]; return $true } catch {
        try { Add-Type -AssemblyName System.Data.SqlClient -ErrorAction Stop; return $true } catch { return $false }
    }
}

# Builds the Development connection description. The connection string value is registered as a secret
# so that it is masked in every console line and log line; only server and database names are shown.
function Resolve-DevConnection {
    param(
        [string]$ConnectionString,
        [string]$ServerInstance,
        [string]$DatabaseName,
        [switch]$AllowRemoteSqlServer
    )
    if (-not (Test-DevSqlClientAvailable)) {
        Stop-DevLauncher -Code $script:DevExit.SqlConnection -Key 'sql_client_missing'
    }
    $explicit = -not [string]::IsNullOrWhiteSpace($ConnectionString)
    if ($explicit) {
        Add-DevSecret $ConnectionString
        # The constructor parses the string; assigning .ConnectionString from PowerShell is treated as a
        # dictionary key by the builder's IDictionary adapter and fails.
        try { $builder = New-Object System.Data.SqlClient.SqlConnectionStringBuilder($ConnectionString) } catch {
            Stop-DevLauncher -Code $script:DevExit.BadArgument -Key 'connection_string_invalid'
        }
        if ([string]::IsNullOrWhiteSpace($builder['Data Source'])) {
            Stop-DevLauncher -Code $script:DevExit.BadArgument -Key 'connection_string_invalid'
        }
        if (-not [string]::IsNullOrWhiteSpace($builder['Password'])) { Add-DevSecret ([string]$builder['Password']) }
        if ([string]::IsNullOrWhiteSpace($builder['Initial Catalog'])) { $builder['Initial Catalog'] = $DatabaseName }
    }
    else {
        $builder = New-Object System.Data.SqlClient.SqlConnectionStringBuilder
        $builder['Data Source'] = $ServerInstance
        $builder['Initial Catalog'] = $DatabaseName
        $builder['Integrated Security'] = $true
        $builder['TrustServerCertificate'] = $true
        $builder['MultipleActiveResultSets'] = $true
    }
    $database = [string]$builder['Initial Catalog']
    if (-not (Test-DevDatabaseName $database)) {
        Stop-DevLauncher -Code $script:DevExit.UnsafeDatabase -Key 'database_name_not_dev' -Arguments @($database)
    }
    $server = [string]$builder['Data Source']
    if (-not $AllowRemoteSqlServer -and -not (Test-DevLocalSqlServer $server)) {
        Stop-DevLauncher -Code $script:DevExit.UnsafeDatabase -Key 'sql_server_not_local' -Arguments @($server)
    }
    return [pscustomobject]@{ Server = $server; Database = $database; Builder = $builder; Explicit = $explicit }
}

function New-DevMasterConnectionString {
    param([Parameter(Mandatory)]$Connection, [int]$TimeoutSeconds = 5)
    $copy = New-Object System.Data.SqlClient.SqlConnectionStringBuilder($Connection.Builder.ConnectionString)
    $copy['Initial Catalog'] = 'master'
    $copy['Connect Timeout'] = $TimeoutSeconds
    return $copy.ConnectionString
}

function Invoke-DevSqlScalar {
    param(
        [Parameter(Mandatory)][string]$ConnectionString,
        [Parameter(Mandatory)][string]$Sql,
        [hashtable]$Parameters = @{}
    )
    $connection = New-Object System.Data.SqlClient.SqlConnection($ConnectionString)
    try {
        $connection.Open()
        $command = $connection.CreateCommand()
        $command.CommandText = $Sql
        $command.CommandTimeout = 60
        foreach ($key in $Parameters.Keys) { [void]$command.Parameters.AddWithValue("@$key", $Parameters[$key]) }
        return $command.ExecuteScalar()
    }
    finally { $connection.Dispose() }
}

# Tries the candidate servers (explicit one only when given) and returns the first reachable instance.
function Find-DevSqlServer {
    param([string]$Requested)
    if (-not (Test-DevSqlClientAvailable)) { return $null }
    $candidates = @()
    if (-not [string]::IsNullOrWhiteSpace($Requested)) { $candidates = @($Requested) }
    elseif (-not [string]::IsNullOrWhiteSpace($env:FARANO_DEV_SQLSERVER)) { $candidates = @($env:FARANO_DEV_SQLSERVER) }
    else { $candidates = @('localhost', '.\SQLEXPRESS', 'localhost\SQLSERVER2025', '(localdb)\MSSQLLocalDB') }
    foreach ($candidate in $candidates) {
        $builder = New-Object System.Data.SqlClient.SqlConnectionStringBuilder
        $builder['Data Source'] = $candidate
        $builder['Initial Catalog'] = 'master'
        $builder['Integrated Security'] = $true
        $builder['TrustServerCertificate'] = $true
        $builder['Connect Timeout'] = 3
        try { [void](Invoke-DevSqlScalar -ConnectionString $builder.ConnectionString -Sql 'SELECT 1'); return $candidate } catch { }
    }
    return $null
}

# Reads the state of the development database without changing anything.
#   Missing  - no database with that name
#   Marked   - exists and carries the Farano.DevDatabase marker (created by this launcher)
#   Empty    - exists without marker and without user tables (can be adopted safely)
#   Foreign  - exists without marker and with user tables
function Get-DevDatabaseState {
    param([Parameter(Mandatory)]$Connection)
    $master = New-DevMasterConnectionString -Connection $Connection
    $exists = Invoke-DevSqlScalar -ConnectionString $master -Sql 'SELECT DB_ID(@n)' -Parameters @{ n = $Connection.Database }
    if ($null -eq $exists -or $exists -is [System.DBNull]) { return 'Missing' }
    $inner = New-Object System.Data.SqlClient.SqlConnectionStringBuilder($master)
    $inner['Initial Catalog'] = $Connection.Database
    $marker = Invoke-DevSqlScalar -ConnectionString $inner.ConnectionString -Sql "SELECT CAST(value AS nvarchar(100)) FROM sys.extended_properties WHERE class = 0 AND name = N'Farano.DevDatabase'"
    if ($marker -and -not ($marker -is [System.DBNull])) { return 'Marked' }
    $tables = Invoke-DevSqlScalar -ConnectionString $inner.ConnectionString -Sql 'SELECT COUNT(*) FROM sys.tables WHERE is_ms_shipped = 0'
    if ([int]$tables -eq 0) { return 'Empty' }
    return 'Foreign'
}

function Set-DevDatabaseMarker {
    param([Parameter(Mandatory)]$Connection)
    $inner = New-Object System.Data.SqlClient.SqlConnectionStringBuilder((New-DevMasterConnectionString -Connection $Connection))
    $inner['Initial Catalog'] = $Connection.Database
    [void](Invoke-DevSqlScalar -ConnectionString $inner.ConnectionString -Sql "EXEC sys.sp_addextendedproperty @name = N'Farano.DevDatabase', @value = N'TradeDevelopment'")
}

# Creates the database when missing and identifies it otherwise. Never drops, truncates or recreates.
function Confirm-DevDatabase {
    param([Parameter(Mandatory)]$Connection, [switch]$AdoptExistingDatabase, [switch]$CheckOnly)
    $state = Get-DevDatabaseState -Connection $Connection
    switch ($state) {
        'Missing' {
            if ($CheckOnly) { return 'WouldCreate' }
            if (-not (Test-DevDatabaseName $Connection.Database)) { Stop-DevLauncher -Code $script:DevExit.UnsafeDatabase -Key 'database_name_not_dev' -Arguments @($Connection.Database) }
            [void](Invoke-DevSqlScalar -ConnectionString (New-DevMasterConnectionString -Connection $Connection) -Sql 'DECLARE @sql nvarchar(max) = N''CREATE DATABASE '' + QUOTENAME(@n); EXEC sys.sp_executesql @sql;' -Parameters @{ n = $Connection.Database })
            Set-DevDatabaseMarker -Connection $Connection
            return 'Created'
        }
        'Marked' { return 'Identified' }
        'Empty' {
            if ($CheckOnly) { return 'WouldAdopt' }
            Set-DevDatabaseMarker -Connection $Connection
            return 'Adopted'
        }
        default {
            if ($AdoptExistingDatabase) {
                if ($CheckOnly) { return 'WouldAdopt' }
                Set-DevDatabaseMarker -Connection $Connection
                return 'Adopted'
            }
            Stop-DevLauncher -Code $script:DevExit.ForeignDatabase -Key 'database_foreign' -Arguments @($Connection.Database)
        }
    }
}

# ---------------------------------------------------------------- tool versions

# Runs a native command with stderr merged into the result. Windows PowerShell 5.1 turns native stderr
# into terminating errors under $ErrorActionPreference = 'Stop'; the preference is relaxed locally.
function Invoke-DevNativeQuiet {
    param([Parameter(Mandatory)][string]$FilePath, [string[]]$Arguments = @())
    $previous = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try {
        $lines = @(& $FilePath @Arguments 2>&1 | ForEach-Object { if ($_ -is [System.Management.Automation.ErrorRecord]) { $_.ToString() } else { [string]$_ } })
        $code = $LASTEXITCODE
        return [pscustomobject]@{ Code = $code; Output = (($lines -join "`n").Trim()) }
    }
    finally { $ErrorActionPreference = $previous }
}

function ConvertTo-DevVersion {
    param([string]$Text)
    if ($Text -match '(\d+)\.(\d+)(?:\.(\d+))?') {
        $patch = 0
        if ($Matches[3]) { $patch = [int]$Matches[3] }
        return New-Object System.Version([int]$Matches[1], [int]$Matches[2], $patch)
    }
    return $null
}

function Get-DevRequiredSdk {
    param([Parameter(Mandatory)][string]$RepoRoot)
    $path = Join-Path $RepoRoot 'global.json'
    if (-not (Test-Path -LiteralPath $path)) { return $null }
    $json = Get-Content -LiteralPath $path -Raw | ConvertFrom-Json
    return [pscustomobject]@{
        Version         = [string]$json.sdk.version
        RollForward     = [string]$json.sdk.rollForward
        AllowPrerelease = [bool]$json.sdk.allowPrerelease
    }
}

# Asks the dotnet host itself which SDK global.json resolves to (it implements rollForward), then
# double-checks the result against the requested minimum.
function Test-DevDotnetSdk {
    param([Parameter(Mandatory)][string]$RepoRoot)
    $required = Get-DevRequiredSdk -RepoRoot $RepoRoot
    $requiredText = '(none)'
    if ($required) { $requiredText = $required.Version }
    if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) {
        Stop-DevLauncher -Code $script:DevExit.Prerequisite -Key 'dotnet_missing' -Arguments @($requiredText)
    }
    Push-Location $RepoRoot
    try {
        $query = Invoke-DevNativeQuiet -FilePath 'dotnet' -Arguments @('--version')
        if ($query.Code -ne 0) {
            $installed = (Invoke-DevNativeQuiet -FilePath 'dotnet' -Arguments @('--list-sdks')).Output
            Stop-DevLauncher -Code $script:DevExit.Prerequisite -Key 'dotnet_sdk_mismatch' -Arguments @($requiredText, $installed)
        }
        $resolved = $query.Output
    }
    finally { Pop-Location }
    $have = ConvertTo-DevVersion $resolved
    $need = $null
    if ($required) { $need = ConvertTo-DevVersion $required.Version }
    if ($required -and -not $required.AllowPrerelease -and $resolved -match '-') {
        Stop-DevLauncher -Code $script:DevExit.Prerequisite -Key 'dotnet_sdk_mismatch' -Arguments @($requiredText, $resolved)
    }
    if ($need -and (-not $have -or $have -lt $need)) {
        Stop-DevLauncher -Code $script:DevExit.Prerequisite -Key 'dotnet_sdk_mismatch' -Arguments @($requiredText, $resolved)
    }
    return $resolved
}

function Get-DevRequiredNode {
    param([Parameter(Mandatory)][string]$RepoRoot)
    $path = Join-Path $RepoRoot 'ClientApp/package.json'
    if (Test-Path -LiteralPath $path) {
        $json = Get-Content -LiteralPath $path -Raw | ConvertFrom-Json
        if ($json.engines -and $json.engines.node -match '>=\s*(\d+)\.(\d+)') {
            return New-Object System.Version([int]$Matches[1], [int]$Matches[2], 0)
        }
    }
    return New-Object System.Version(22, 12, 0)
}

function Test-DevNodeNpm {
    param([Parameter(Mandatory)][string]$RepoRoot)
    $need = Get-DevRequiredNode -RepoRoot $RepoRoot
    $needText = "{0}.{1}" -f $need.Major, $need.Minor
    if (-not (Get-Command node -ErrorAction SilentlyContinue)) {
        Stop-DevLauncher -Code $script:DevExit.NodeNpm -Key 'node_missing' -Arguments @($needText)
    }
    if (-not (Get-Command npm -ErrorAction SilentlyContinue)) {
        Stop-DevLauncher -Code $script:DevExit.NodeNpm -Key 'npm_missing'
    }
    $nodeText = (Invoke-DevNativeQuiet -FilePath 'node' -Arguments @('--version')).Output
    $have = ConvertTo-DevVersion $nodeText
    if (-not $have -or $have -lt $need) {
        Stop-DevLauncher -Code $script:DevExit.NodeNpm -Key 'node_too_old' -Arguments @($nodeText, $needText)
    }
    $npmText = (Invoke-DevNativeQuiet -FilePath 'npm' -Arguments @('--version')).Output
    return [pscustomobject]@{ Node = $nodeText; Npm = $npmText }
}

# ---------------------------------------------------------------- HTTPS development certificate

# Returns Trusted, NotTrusted or Missing. It only inspects; it never creates, trusts or cleans anything.
function Get-DevCertificateState {
    if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) { return 'Missing' }
    if ((Invoke-DevNativeQuiet -FilePath 'dotnet' -Arguments @('dev-certs', 'https', '--check')).Code -ne 0) { return 'Missing' }
    if ((Invoke-DevNativeQuiet -FilePath 'dotnet' -Arguments @('dev-certs', 'https', '--check', '--trust')).Code -ne 0) { return 'NotTrusted' }
    return 'Trusted'
}

function Test-DevWindows {
    return ([Environment]::OSVersion.Platform -eq [PlatformID]::Win32NT)
}

# ---------------------------------------------------------------- native commands

# Runs a native command, writes its masked output to console and log, and returns the exit code.
# $OnLine receives every masked output line (used to detect that the server has started).
function Invoke-DevCommand {
    param(
        [Parameter(Mandatory)][string]$Title,
        [Parameter(Mandatory)][string]$FilePath,
        [string[]]$Arguments = @(),
        [string]$WorkingDirectory,
        [scriptblock]$OnLine
    )
    Write-DevLog -Text "==> $Title" -Level STEP
    $previous = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    if ($WorkingDirectory) { Push-Location $WorkingDirectory }
    try {
        & $FilePath @Arguments 2>&1 | ForEach-Object {
            $line = $_
            if ($line -is [System.Management.Automation.ErrorRecord]) { $line = $line.ToString() }
            $masked = Hide-DevSecret ([string]$line)
            Write-DevLog -Text $masked -Level RAW
            if ($OnLine) { & $OnLine $masked }
        }
        return $LASTEXITCODE
    }
    finally {
        if ($WorkingDirectory) { Pop-Location }
        $ErrorActionPreference = $previous
    }
}

# ---------------------------------------------------------------- Frontend

function Get-DevLockHash {
    param([Parameter(Mandatory)][string]$Path)
    return (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash
}

# npm ci runs only when node_modules is missing or package-lock.json changed since the last launcher
# install, so a re-run is fast and never reinstalls needlessly. Only ClientApp/node_modules is touched.
function Test-DevNpmInstallNeeded {
    param([Parameter(Mandatory)][string]$ClientDirectory)
    $modules = Join-Path $ClientDirectory 'node_modules'
    $marker = Join-Path $modules '.faranou-dev-lock.sha256'
    if (-not (Test-Path -LiteralPath $modules)) { return $true }
    if (-not (Test-Path -LiteralPath $marker)) { return $true }
    $lock = Join-Path $ClientDirectory 'package-lock.json'
    return ((Get-Content -LiteralPath $marker -Raw).Trim() -ne (Get-DevLockHash -Path $lock))
}

function Save-DevNpmInstallMarker {
    param([Parameter(Mandatory)][string]$ClientDirectory)
    $marker = Join-Path (Join-Path $ClientDirectory 'node_modules') '.faranou-dev-lock.sha256'
    Set-Content -LiteralPath $marker -Value (Get-DevLockHash -Path (Join-Path $ClientDirectory 'package-lock.json')) -Encoding ASCII
}

# ---------------------------------------------------------------- URLs

function Get-DevApplicationUrls {
    param([Parameter(Mandatory)][string]$RepoRoot)
    $https = 'https://localhost:7301'
    $http = 'http://localhost:7300'
    $path = Join-Path $RepoRoot 'Server/Properties/launchSettings.json'
    if (Test-Path -LiteralPath $path) {
        try {
            $json = Get-Content -LiteralPath $path -Raw | ConvertFrom-Json
            $configured = [string]$json.profiles.Server.applicationUrl
            foreach ($url in ($configured -split ';')) {
                if ($url -like 'https://*') { $https = $url.Trim() } elseif ($url -like 'http://*') { $http = $url.Trim() }
            }
        } catch { }
    }
    return [pscustomobject]@{ Https = $https; Http = $http }
}

function Test-DevPortFree {
    param([Parameter(Mandatory)][int]$Port)
    try {
        $listeners = [System.Net.NetworkInformation.IPGlobalProperties]::GetIPGlobalProperties().GetActiveTcpListeners()
        foreach ($listener in $listeners) { if ($listener.Port -eq $Port) { return $false } }
    } catch { }
    return $true
}
