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

function Invoke-Update($c, [string[]]$Control = @('-NoServiceControl'), [string]$Product = 'Customer') {
    $shell = (Get-Process -Id $PID).Path
    $c.Output = & $shell -NoProfile -NonInteractive -File $script -Product $Product -PackageDirectory $c.Package -InstallDirectory $c.Install -DatabaseServer 'sql01' -DatabaseName 'farano' -BackupConfirmed -DotnetPath $c.Stub @Control 2>&1 | Out-String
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
    Check 'runtime data: the operator is told which files were carried over' ($c.Output -match 'uploads.*logo\.png')
    Check 'runtime data: the upload is available in the activated installation' ((Test-Path (Join-Path $c.Install 'wwwroot/uploads/logo.png')) -and (Get-Content (Join-Path $c.Install 'wwwroot/uploads/logo.png')) -eq 'customer-data')
    $kept = @(Get-ChildItem $c.Case -Directory -Filter 'install.previous-*')
    Check 'runtime data: the old upload is kept in the previous folder, never deleted' ((Test-Path (Join-Path $kept[0].FullName 'wwwroot/uploads/logo.png')))
    Check 'runtime data: the package file is the one that is activated' ((Get-Content (Join-Path $c.Install 'wwwroot/app.js')) -eq 'bundle')

    # A later update knows what the previous package shipped: retired package files are not brought back,
    # runtime data still is, and a package file the operator changed is reported.
    $c = New-Case 0
    $packageWeb = New-Item -ItemType Directory -Path (Join-Path $c.Package 'wwwroot')
    Set-Content -Path (Join-Path $packageWeb 'retired.js') -Value 'v1'
    Set-Content -Path (Join-Path $packageWeb 'logo.svg') -Value 'v1'
    $null = Invoke-Update $c
    $null = New-Item -ItemType Directory -Path (Join-Path $c.Install 'wwwroot/files/empty')
    Set-Content -Path (Join-Path $c.Install 'wwwroot/files/contract.pdf') -Value 'upload'
    Set-Content -Path (Join-Path $c.Install 'wwwroot/logo.svg') -Value 'operator-logo'
    Remove-Item -LiteralPath (Join-Path $packageWeb 'retired.js')
    Set-Content -Path (Join-Path $packageWeb 'logo.svg') -Value 'v2'
    Start-Sleep -Seconds 1
    $code = Invoke-Update $c
    Check 'second update: succeeds' ($code -eq 0)
    Check 'second update: the upload is carried over' (Test-Path (Join-Path $c.Install 'wwwroot/files/contract.pdf'))
    Check 'second update: an empty folder of the operator is carried over' (Test-Path (Join-Path $c.Install 'wwwroot/files/empty'))
    Check 'second update: a file the new package retired is not brought back' (-not (Test-Path (Join-Path $c.Install 'wwwroot/retired.js')))
    Check 'second update: the package version wins over a changed package file' ((Get-Content (Join-Path $c.Install 'wwwroot/logo.svg')) -eq 'v2')
    Check 'second update: the changed package file is reported' ($c.Output -match 'changed.*logo\.svg')

    $c = New-Case 1
    $null = New-Item -ItemType Directory -Path (Join-Path $c.Install 'wwwroot/uploads')
    Set-Content -Path (Join-Path $c.Install 'wwwroot/uploads/a.txt') -Value 'upload'
    $null = Invoke-Update $c
    Check 'failed upgrade: the upload stays in the active installation' (Test-Path (Join-Path $c.Install 'wwwroot/uploads/a.txt'))
    Check 'failed upgrade: no staging folder or lock is left' (-not (Test-Path "$($c.Install).staged") -and -not (Test-Path "$($c.Install).update-lock"))
    Check 'failed upgrade: the operator is told to start the service after a successful retry' ($c.Output -match 'start the service yourself')

    # Only one run may own an installation, from staging until activation.
    $c = New-Case 0
    Set-Content -Path "$($c.Install).update-lock" -Value ''
    $code = Invoke-Update $c
    Check 'overlapping run: refused' ($code -ne 0)
    Check 'overlapping run: nothing staged, run or changed' (-not (Test-Path (Join-Path $c.Case 'call.txt')) -and -not (Test-Path "$($c.Install).staged") -and (Get-Content (Join-Path $c.Install 'Server.dll')) -eq 'old')
    Check 'overlapping run: the lock of the other run is left alone' (Test-Path "$($c.Install).update-lock")

    $c = New-Case 0
    Set-Content -Path $c.Stub -Value @"
Set-Content -Path '$(Join-Path $c.Case 'lock.txt')' -Value (Test-Path -LiteralPath '$($c.Install).update-lock')
exit 0
"@
    $code = Invoke-Update $c
    Check 'lock: held while the database is upgraded' ((Get-Content (Join-Path $c.Case 'lock.txt')) -eq 'True')
    Check 'lock: released after activation' (-not (Test-Path "$($c.Install).update-lock"))

    # A runtime that cannot be started never reached the database.
    $c = New-Case 0
    $broken = Join-Path $c.Case 'broken-dotnet.exe'
    Set-Content -Path $broken -Value 'this is not a program'
    if ($PSVersionTable.PSEdition -eq 'Core' -and -not $IsWindows) { chmod +x $broken }
    $c.Stub = $broken
    $code = Invoke-Update $c
    Check 'unstartable runtime: the update fails' ($code -ne 0)
    Check 'unstartable runtime: the old version stays active' ((Get-Content (Join-Path $c.Install 'Server.dll')) -eq 'old')
    Check 'unstartable runtime: no staging folder or lock is left' (-not (Test-Path "$($c.Install).staged") -and -not (Test-Path "$($c.Install).update-lock"))

    # A retired package file that the operator changed is the operator's data; hidden files are data too.
    $c = New-Case 0
    $packageWeb = New-Item -ItemType Directory -Path (Join-Path $c.Package 'wwwroot')
    Set-Content -Path (Join-Path $packageWeb 'terms.html') -Value 'v1'
    $null = Invoke-Update $c
    Set-Content -Path (Join-Path $c.Install 'wwwroot/terms.html') -Value 'operator-terms'
    Set-Content -Path (Join-Path $c.Install 'wwwroot/.hidden-upload') -Value 'upload'
    if ($PSVersionTable.PSEdition -ne 'Core' -or $IsWindows) {
        (Get-Item -LiteralPath (Join-Path $c.Install 'wwwroot/.hidden-upload')).Attributes = 'Hidden'
    }
    Remove-Item -LiteralPath (Join-Path $packageWeb 'terms.html')
    Start-Sleep -Seconds 1
    $null = Invoke-Update $c
    Check 'retired but changed package file: kept' ((Get-Content (Join-Path $c.Install 'wwwroot/terms.html')) -eq 'operator-terms')
    Check 'hidden upload: carried over' (Test-Path -LiteralPath (Join-Path $c.Install 'wwwroot/.hidden-upload'))

    # Only a runtime that never started proves the database was not reached.
    $c = New-Case 0
    Set-Content -Path $c.Stub -Value "throw 'interrupted half way'"
    $code = Invoke-Update $c
    Check 'interrupted upgrade: fails and the old version is not replaced' (($code -ne 0) -and (Get-Content (Join-Path $c.Install 'Server.dll')) -eq 'old')
    Check 'interrupted upgrade: reported as possibly changed' ($c.Output -match 'whether the database changed is not guaranteed')
    Check 'interrupted upgrade: no staging folder or lock is left' (-not (Test-Path "$($c.Install).staged") -and -not (Test-Path "$($c.Install).update-lock"))

    # A staging folder of an earlier (possibly still running) update belongs to that run: refuse and keep it.
    $c = New-Case 0
    $null = New-Item -ItemType Directory -Path "$($c.Install).staged"
    Set-Content -Path (Join-Path "$($c.Install).staged" 'left-over.txt') -Value 'earlier-run'
    $code = Invoke-Update $c
    Check 'foreign staging folder: refused' ($code -ne 0)
    Check 'foreign staging folder: kept untouched' ((Get-Content (Join-Path "$($c.Install).staged" 'left-over.txt')) -eq 'earlier-run')
    Check 'foreign staging folder: nothing ran and the old version is active' ((-not (Test-Path (Join-Path $c.Case 'call.txt'))) -and ((Get-Content (Join-Path $c.Install 'Server.dll')) -eq 'old'))
    Check 'foreign staging folder: this run left no lock behind' (-not (Test-Path "$($c.Install).update-lock"))

    # The Vendor package uses its own entry point and command; a first Vendor installation also passes
    # -InitializeEmpty. The lock is held here too.
    $c = New-Case 0
    Set-Content -Path (Join-Path $c.Package 'Faranou.Vendor.Host.dll') -Value 'new-vendor'
    Set-Content -Path (Join-Path $c.Install 'Faranou.Vendor.Host.dll') -Value 'old-vendor'
    $vendorStub = Join-Path $c.Case 'vendor-stub.ps1'
    Set-Content -Path $vendorStub -Value @"
Set-Content -Path '$(Join-Path $c.Case 'vendor-call.txt')' -Value ((`$args -join ' ') + '|' + (Get-Content Faranou.Vendor.Host.dll) + '|lock=' + (Test-Path -LiteralPath '$($c.Install).update-lock'))
exit 7
"@
    $c.Stub = $vendorStub
    $code = Invoke-Update $c @('-NoServiceControl', '-InitializeEmpty') 'Vendor'
    Check 'vendor: the Vendor entry point, command and -InitializeEmpty are used' ((Get-Content (Join-Path $c.Case 'vendor-call.txt')) -eq 'Faranou.Vendor.Host.dll upgrade-database --expect-server=sql01 --expect-database=farano --backup-confirmed --initialize-empty|new-vendor|lock=True')
    Check 'vendor: exit 7 is a documented no-change code and is passed on' ($code -eq 7)
    Check 'vendor: no staging folder or lock is left' (-not (Test-Path "$($c.Install).staged") -and -not (Test-Path "$($c.Install).update-lock"))
    Check 'vendor: the previous version stays active' ((Get-Content (Join-Path $c.Install 'Faranou.Vendor.Host.dll')) -eq 'old-vendor')

    # A first installation below a folder that does not exist yet must not be mistaken for a locked one.
    $c = New-Case 0
    $c.Install = Join-Path $c.Case 'not-yet/there/install'
    # A first installation has no settings of an earlier version: the package brings them (the stand-in reads them).
    Set-Content -Path (Join-Path $c.Package 'appsettings.Production.json') -Value 'package'
    $code = Invoke-Update $c
    Check 'missing parent folder: the first installation succeeds' (($code -eq 0) -and (Test-Path (Join-Path $c.Install 'Server.dll')))

    $c = New-Case 3
    $null = Invoke-Update $c
    Check 'exit 3 (database lock held): reported as stopped before any change' ($c.Output -match 'before any change')

    # A package folder where the operator has a file of the same name: the package is not written into.
    $c = New-Case 0
    $null = New-Item -ItemType Directory -Path (Join-Path $c.Package 'wwwroot/docs/docs')
    Set-Content -Path (Join-Path $c.Package 'wwwroot/docs/docs/page.txt') -Value 'package'
    $null = New-Item -ItemType Directory -Path (Join-Path $c.Install 'wwwroot')
    Set-Content -Path (Join-Path $c.Install 'wwwroot/docs') -Value 'operator-file'
    $code = Invoke-Update $c
    Check 'file over package folder: the update succeeds and nothing is written into the package folder' (($code -eq 0) -and (@(Get-ChildItem (Join-Path $c.Install 'wwwroot/docs') -Recurse -File).Count -eq 1))
    Check 'file over package folder: reported' ($c.Output -match 'replaced by the new package.*docs')

    # Windows: access rules an operator set on the installation survive the folder swap.
    if ($PSVersionTable.PSEdition -ne 'Core' -or $IsWindows) {
        $c = New-Case 0
        $settingsFile = Join-Path $c.Install 'appsettings.Production.json'
        foreach ($path in @($c.Install, $settingsFile)) {
            $null = & icacls $path /inheritance:d
            $null = & icacls $path /grant '*S-1-5-32-546:(R)'
        }
        $code = Invoke-Update $c
        foreach ($path in @($c.Install, $settingsFile)) {
            $acl = Get-Acl -LiteralPath $path
            $guests = @($acl.GetAccessRules($true, $false, [Security.Principal.SecurityIdentifier]) | Where-Object { $_.IdentityReference.Value -eq 'S-1-5-32-546' })
            Check "access rules: kept on $(Split-Path -Leaf $path)" (($code -eq 0) -and $acl.AreAccessRulesProtected -and $guests.Count -gt 0)
        }
    }

    $c = New-Case 0
    $code = Invoke-Update $c @()
    Check 'no service decision: refused' ($code -ne 0)
    Check 'no service decision: nothing ran' (-not (Test-Path (Join-Path $c.Case 'call.txt')))
    Check 'no service decision: installation untouched' ((Get-Content (Join-Path $c.Install 'Server.dll')) -eq 'old')

    # The packaged public trust anchors survive an update and are never silently dropped or replaced.
    # Real P-256 public keys: the package file also has to pass the server's strict rules.
    # (Variable names are case-insensitive: $keyC, never $C, next to the case variable $c.)
    function New-PublicKey {
        $key = [System.Security.Cryptography.ECDsa]::Create([System.Security.Cryptography.ECCurve+NamedCurves]::nistP256)
        try { [Convert]::ToBase64String($key.ExportSubjectPublicKeyInfo()) } finally { $key.Dispose() }
    }
    $keyA = New-PublicKey; $keyB = New-PublicKey; $keyC = New-PublicKey; $keyD = New-PublicKey; $keyE = New-PublicKey
    $trust = '{"formatVersion":1,"licenseKeys":{"l1":"' + $keyA + '"},"provisioningKeys":{"p1":"' + $keyB + '"},"revocationKeys":{"r1":"' + $keyC + '"}}'
    $c = New-Case 0
    Set-Content -Path (Join-Path $c.Install 'vendor-trust.json') -Value $trust
    $code = Invoke-Update $c
    Check 'vendor trust: a package without the file keeps the installed one' (($code -eq 0) -and
        (Get-Content (Join-Path $c.Install 'vendor-trust.json')) -ceq $trust)

    foreach ($replacement in $trust.Replace('"l1":"' + $keyA + '"', '"l2":"' + $keyA + '"'), $trust.Replace('"r1":"' + $keyC + '"', '"r1":"' + $keyD + '"')) {
        $c = New-Case 0
        Set-Content -Path (Join-Path $c.Install 'vendor-trust.json') -Value $trust
        Set-Content -Path (Join-Path $c.Package 'vendor-trust.json') -Value $replacement
        $code = Invoke-Update $c
        Check 'vendor trust: a missing or changed key is refused' (($code -ne 0) -and ($c.Output -match 'vendor-trust'))
        Check 'vendor trust: refused before anything ran or changed' (-not (Test-Path (Join-Path $c.Case 'call.txt')) -and
            -not (Test-Path "$($c.Install).staged") -and (Get-Content (Join-Path $c.Install 'Server.dll')) -eq 'old')
    }

    # A package file the server would refuse at start (VendorTrustFile.Parse) is refused here, before anything
    # ran or changed - also when no trust file is installed yet.
    $invalid = @(
        $trust.Replace('"formatVersion":1', '"formatVersion":2'),
        $trust.Replace('"revocationKeys":{"r1":"' + $keyC + '"}', '"revocationKeys":{}'),
        $trust.Replace('"l1":"' + $keyA + '"', '"l1":"not-a-key"'),
        $trust.Replace('"l1":"' + $keyA + '"', '"l 1":"' + $keyA + '"'),
        $trust.Replace('"p1":"' + $keyB + '"', '"p1":"' + $keyB + '","extra":1'),
        '{ half',
        $trust.Replace('"l1":"' + $keyA + '"', '"l\u0031":"' + $keyA + '","l1":"' + $keyA + '"'),
        $trust.Replace('"formatVersion":1', '"formatVersion":1,"formatVersion":1.0'),
        $trust.Replace('"formatVersion":1', '"formatVersion":1.0')
    )
    foreach ($packaged in $invalid) {
        $c = New-Case 0
        Set-Content -Path (Join-Path $c.Package 'vendor-trust.json') -Value $packaged
        $code = Invoke-Update $c
        Check 'vendor trust: a file the server would refuse is refused' (($code -ne 0) -and ($c.Output -match 'vendor-trust.json was refused'))
        Check 'vendor trust: the invalid file changed nothing' (-not (Test-Path (Join-Path $c.Case 'call.txt')) -and
            -not (Test-Path "$($c.Install).staged") -and (Get-Content (Join-Path $c.Install 'Server.dll')) -eq 'old' -and
            -not (Test-Path (Join-Path $c.Install 'vendor-trust.json')))
    }

    $c = New-Case 0
    Set-Content -Path (Join-Path $c.Install 'vendor-trust.json') -Value $trust
    $rotated = $trust.Replace('"l1":"' + $keyA + '"', '"l1":"' + $keyA + '","l2":"' + $keyE + '"')
    Set-Content -Path (Join-Path $c.Package 'vendor-trust.json') -Value $rotated
    $code = Invoke-Update $c
    Check 'vendor trust: added keys are installed' (($code -eq 0) -and
        (Get-Content (Join-Path $c.Install 'vendor-trust.json')) -ceq $rotated)
}
finally {
    Remove-Item -LiteralPath $root -Recurse -Force -ErrorAction SilentlyContinue
}

if ($failures -gt 0) { Write-Host "$failures check(s) failed"; exit 1 }
Write-Host 'update-installation tests passed'
exit 0
