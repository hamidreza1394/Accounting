# Behaviour of deploy/Update-FaranoInstallation.ps1 with a stand-in for dotnet (no database, no service).
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$script = Join-Path $PSScriptRoot '../../deploy/Update-FaranoInstallation.ps1'
$root = Join-Path ([IO.Path]::GetTempPath()) ('farano-update-' + [Guid]::NewGuid().ToString('N'))
$failures = 0

function Check([string]$Name, [bool]$Condition) {
    if ($Condition) { Write-Host "  ok   $Name" } else { Write-Host "  FAIL $Name"; $script:failures++ }
}

function New-Case([int]$ExitCode) {
    $case = Join-Path $root ([Guid]::NewGuid().ToString('N'))
    $package = New-Item -ItemType Directory -Path (Join-Path $case 'package')
    $install = New-Item -ItemType Directory -Path (Join-Path $case 'install')
    Set-Content -Path (Join-Path $package 'Server.dll') -Value 'new'
    Set-Content -Path (Join-Path $install 'Server.dll') -Value 'old'
    Set-Content -Path (Join-Path $install 'appsettings.Production.json') -Value 'operator'
    $stub = Join-Path $case 'dotnet-stub.ps1'
    Set-Content -Path $stub -Value @"
Set-Content -Path '$(Join-Path $case 'call.txt')' -Value ((`$args -join ' ') + '|' + (Get-Content Server.dll) + '|' + (Get-Content appsettings.Production.json))
exit $ExitCode
"@
    @{ Case = $case; Package = $package.FullName; Install = $install.FullName; Stub = $stub }
}

function Invoke-Update($c, [string[]]$Control = @('-NoServiceControl')) {
    $shell = (Get-Process -Id $PID).Path
    $c.Output = & $shell -NoProfile -NonInteractive -File $script -Product Customer -PackageDirectory $c.Package -InstallDirectory $c.Install -DatabaseServer 'sql01' -DatabaseName 'farano' -BackupConfirmed -DotnetPath $c.Stub @Control 2>&1 | Out-String
    $code = $LASTEXITCODE
    Write-Host $c.Output
    return $code
}

try {
    $c = New-Case 0
    $code = Invoke-Update $c
    Check 'success: exit 0' ($code -eq 0)
    Check 'the staged NEW package upgrades the database with the operator configuration' ((Get-Content (Join-Path $c.Case 'call.txt')) -eq 'Server.dll --upgrade --expect-server=sql01 --expect-database=farano --backup-confirmed|new|operator')
    Check 'new version activated' ((Get-Content (Join-Path $c.Install 'Server.dll')) -eq 'new')
    Check 'operator configuration kept' ((Get-Content (Join-Path $c.Install 'appsettings.Production.json')) -eq 'operator')
    Check 'previous version kept' (@(Get-ChildItem $c.Case -Directory -Filter 'install.previous-*').Count -eq 1)

    foreach ($failureCode in 1, 6) {
        $c = New-Case $failureCode
        $code = Invoke-Update $c
        Check "exit $failureCode is passed on" ($code -eq $failureCode)
        Check "exit ${failureCode}: new version NOT activated" ((Get-Content (Join-Path $c.Install 'Server.dll')) -eq 'old')
        Check "exit ${failureCode}: no staging folder left" (-not (Test-Path "$($c.Install).staged"))
        $expected = if ($failureCode -eq 6) { 'before any change' } else { 'was NOT activated' }
        Check "exit ${failureCode}: the operator is told whether the database may have changed" ($c.Output -match $expected)
    }

    $c = New-Case 0
    $uploads = Join-Path $c.Install 'wwwroot/uploads'
    $null = New-Item -ItemType Directory -Path $uploads
    Set-Content -Path (Join-Path $uploads 'logo.png') -Value 'customer-data'
    $packageWeb = Join-Path $c.Package 'wwwroot'
    $null = New-Item -ItemType Directory -Path $packageWeb
    Set-Content -Path (Join-Path $packageWeb 'app.js') -Value 'bundle'
    $code = Invoke-Update $c
    Check 'runtime data: the update still succeeds' ($code -eq 0)
    Check 'runtime data: the operator is told that files of the old wwwroot stay behind' ($c.Output -match 'uploads.*logo\.png')
    $kept = @(Get-ChildItem $c.Case -Directory -Filter 'install.previous-*')
    Check 'runtime data: the old upload is kept in the previous folder, never deleted' ((Test-Path (Join-Path $kept[0].FullName 'wwwroot/uploads/logo.png')))
    Check 'runtime data: the package file is the one that is activated' ((Get-Content (Join-Path $c.Install 'wwwroot/app.js')) -eq 'bundle')

    $c = New-Case 0
    $code = Invoke-Update $c @()
    Check 'no service decision: refused' ($code -ne 0)
    Check 'no service decision: nothing ran' (-not (Test-Path (Join-Path $c.Case 'call.txt')))
    Check 'no service decision: installation untouched' ((Get-Content (Join-Path $c.Install 'Server.dll')) -eq 'old')
}
finally {
    Remove-Item -LiteralPath $root -Recurse -Force -ErrorAction SilentlyContinue
}

if ($failures -gt 0) { Write-Host "$failures check(s) failed"; exit 1 }
Write-Host 'update-installation tests passed'
exit 0
