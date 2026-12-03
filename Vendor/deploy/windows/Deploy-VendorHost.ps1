<#
.SYNOPSIS
    نصب/به‌روزرسانی تکرارپذیر سرویس ویندوزی Vendor Control Plane (Issue #768).

.DESCRIPTION
    این اسکریپت فقط پیش‌نیازهای میزبان را آماده و سرویس «Farano Vendor» را ثبت یا به‌روزرسانی می‌کند.
    هیچ Secret نمی‌سازد، هیچ Connection String را چاپ نمی‌کند و هیچ Migration، Bootstrap یا Key Ceremony
    را اجرا نمی‌کند. مراحل محرمانه طبق docs/VENDOR_DEPLOYMENT_AND_OPERATIONS_RUNBOOK.md توسط اپراتور
    مجاز و جداگانه انجام می‌شود.

    حالت‌ها:
      -WhatIfPlan : فقط گزارش اقدامات برنامه‌ریزی‌شده (پیش‌فرض و مقدم بر سایر حالت‌ها)
      -Install    : تنظیم DACL پوشهٔ کلیدها + ثبت/به‌روزرسانی سرویس
      -Verify     : بررسی اجرایی‌بودن سرویس، DACL پوشهٔ کلیدها، فایل اجرایی و پاسخ سلامت

    هشدار صادقانه: این اسکریپت روی هیچ میزبان واقعی اجرا و تأیید نشده است؛ اجرای آن روی
    Windows Server مقصد همچنان نیازمند صورت‌جلسهٔ عملیاتی است (Implemented / Not Verified on target host).

.PARAMETER InstallDirectory
    پوشهٔ نصب که خروجی Publish در آن قرار می‌گیرد.

.PARAMETER DataProtectionDirectory
    پوشهٔ کلیدهای Data Protection (باید خارج از پوشهٔ برنامه باشد و فقط SYSTEM و حساب سرویس به آن دسترسی داشته باشند).

.PARAMETER ServiceAccount
    حساب اجرای سرویس (پیش‌فرض: Virtual Account «NT SERVICE\Farano Vendor»).

.PARAMETER HealthUri
    نشانی بررسی سلامت؛ مسیر نگاشت‌شده در Host برابر `/health/live` است.

.EXAMPLE
    .\Deploy-VendorHost.ps1 -WhatIfPlan

.EXAMPLE
    .\Deploy-VendorHost.ps1 -Install -InstallDirectory 'C:\Program Files\Faranou\Vendor' -DataProtectionDirectory 'C:\ProgramData\Faranou\Vendor\DataProtectionKeys'
#>
[CmdletBinding(SupportsShouldProcess = $true)]
param(
    [switch]$Install,
    [switch]$Verify,
    [switch]$WhatIfPlan,
    [string]$ServiceName = 'Farano Vendor',
    [string]$InstallDirectory = 'C:\Program Files\Faranou\Vendor',
    [string]$DataProtectionDirectory = 'C:\ProgramData\Faranou\Vendor\DataProtectionKeys',
    [string]$ServiceAccount = 'NT SERVICE\Farano Vendor',
    [string]$HealthUri = 'http://127.0.0.1:5080/health/live',
    [string]$AllowedHostName = 'vendor.internal.faranou.ir'
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

# Principals that may hold any access to the Data Protection key ring.
$AllowedKeyDirectoryPrincipals = @('NT AUTHORITY\SYSTEM', $ServiceAccount)

function Assert-Administrator {
    $identity = [Security.Principal.WindowsIdentity]::GetCurrent()
    $principal = New-Object Security.Principal.WindowsPrincipal -ArgumentList $identity
    if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
        throw 'این اسکریپت باید در یک نشست PowerShell با دسترسی Administrator اجرا شود.'
    }
}

function Invoke-Native {
    <#
        Native commands (icacls.exe, sc.exe) report failure through $LASTEXITCODE and do not throw,
        even with $ErrorActionPreference = 'Stop'. Every invocation is checked here so a partial
        installation can never end with a success message.
    #>
    param(
        [Parameter(Mandatory = $true)][string]$FilePath,
        [Parameter(Mandatory = $true)][string[]]$Arguments,
        [Parameter(Mandatory = $true)][string]$Step
    )

    & $FilePath @Arguments | Out-Null
    $exitCode = $LASTEXITCODE
    if ($exitCode -ne 0) {
        throw "گام «$Step» با کد خروج $exitCode شکست خورد. تا رفع علت، نصب را ادامه ندهید."
    }
}

function Assert-NotInsideInstallDirectory {
    param([string]$Path, [string]$InstallRoot)

    $resolved = [IO.Path]::GetFullPath($Path).TrimEnd('\')
    $root = [IO.Path]::GetFullPath($InstallRoot).TrimEnd('\')
    if ($resolved.Equals($root, [StringComparison]::OrdinalIgnoreCase) -or
        $resolved.StartsWith($root + '\', [StringComparison]::OrdinalIgnoreCase)) {
        throw "مسیر کلیدهای Data Protection نباید داخل پوشهٔ برنامه باشد: $resolved"
    }
}

function Get-KeyDirectoryAcl {
    param([string]$Path)

    $acl = Get-Acl -LiteralPath $Path
    return @($acl.Access)
}

function Invoke-Install {
    # Advanced function so $PSCmdlet (and therefore ShouldProcess/-WhatIf) is available here;
    # a plain function would see a null $PSCmdlet and fail at the first ShouldProcess call.
    [CmdletBinding(SupportsShouldProcess = $true)]
    param()

    if (-not (Test-Path -LiteralPath $InstallDirectory)) {
        throw "پوشهٔ نصب پیدا نشد: $InstallDirectory (ابتدا خروجی Publish را در آن قرار دهید)."
    }

    $hostExe = Join-Path $InstallDirectory 'Vendor.Host.exe'
    if (-not (Test-Path -LiteralPath $hostExe)) {
        throw "فایل اجرایی سرویس پیدا نشد: $hostExe"
    }

    Assert-NotInsideInstallDirectory -Path $DataProtectionDirectory -InstallRoot $InstallDirectory

    if ($PSCmdlet.ShouldProcess($DataProtectionDirectory, 'بازسازی DACL پوشهٔ کلیدهای Data Protection')) {
        New-Item -ItemType Directory -Path $DataProtectionDirectory -Force | Out-Null

        # /reset drops every explicit ACE and re-enables inheritance from the parent, then
        # /inheritance:r removes those inherited ACEs. The result is an empty DACL, so any grant
        # left by an earlier manual step (for example BUILTIN\Users read) is gone before the
        # intended principals are added. /grant:r only *replaces* grants for the named principals
        # and on its own would preserve such stray entries.
        Invoke-Native -FilePath 'icacls.exe' -Arguments @($DataProtectionDirectory, '/reset') -Step 'بازنشانی DACL پوشهٔ کلیدها'
        Invoke-Native -FilePath 'icacls.exe' -Arguments @($DataProtectionDirectory, '/inheritance:r') -Step 'حذف دسترسی ارثی پوشهٔ کلیدها'

        foreach ($principal in $AllowedKeyDirectoryPrincipals) {
            Invoke-Native -FilePath 'icacls.exe' -Arguments @(
                $DataProtectionDirectory,
                '/grant:r',
                "${principal}:(OI)(CI)F"
            ) -Step "اعطای دسترسی به $principal"
        }
    }

    $existing = Get-Service -Name $ServiceName -ErrorAction SilentlyContinue
    if ($null -eq $existing) {
        if ($PSCmdlet.ShouldProcess($ServiceName, 'ثبت سرویس ویندوز')) {
            Invoke-Native -FilePath 'sc.exe' -Arguments @(
                'create', $ServiceName,
                'binPath=', "`"$hostExe`"",
                'start=', 'delayed-auto',
                'obj=', "`"$ServiceAccount`""
            ) -Step 'ثبت سرویس ویندوز'
        }
    }
    else {
        if ($PSCmdlet.ShouldProcess($ServiceName, 'به‌روزرسانی مسیر اجرا و حساب سرویس موجود')) {
            # The account is reconciled explicitly: granting the requested account access to the
            # key ring while the service still runs as another identity would lock the host out.
            Invoke-Native -FilePath 'sc.exe' -Arguments @(
                'config', $ServiceName,
                'binPath=', "`"$hostExe`"",
                'start=', 'delayed-auto',
                'obj=', "`"$ServiceAccount`""
            ) -Step 'به‌روزرسانی پیکربندی سرویس موجود'
        }
    }

    if ($PSCmdlet.ShouldProcess($ServiceName, 'اعمال سیاست restart')) {
        # Applied after both the create and the update branch so a retry after a failed create
        # still ends with the recovery policy that the runbook requires.
        Invoke-Native -FilePath 'sc.exe' -Arguments @(
            'failure', $ServiceName,
            'reset=', '86400',
            'actions=', 'restart/5000/restart/15000/restart/60000'
        ) -Step 'تنظیم سیاست restart سرویس'
    }

    Write-Host 'نصب انجام شد. پیش از شروع سرویس، متغیرهای محیطی الزامی را طبق بخش ۲.۳ Runbook تنظیم کنید:' -ForegroundColor Yellow
    Write-Host '  ASPNETCORE_ENVIRONMENT=Production   (پیشوند FARANO_VENDOR_ روی این متغیر اثر ندارد)'
    Write-Host "  FARANO_VENDOR_AllowedHosts=$AllowedHostName   (بدون *)"
    Write-Host "  FARANO_VENDOR_DataProtection__KeysDirectory=$DataProtectionDirectory"
    Write-Host '  FARANO_VENDOR_ConnectionStrings__VendorDb / __VendorMigrationDb (Secret، نه در این اسکریپت)'
    Write-Host '  FARANO_VENDOR_SchemaUpdate__Mode=Auto|Confirm'
    Write-Host '  FARANO_VENDOR_AuditCheckpoint__FilePath=<مسیر ذخیره‌گاه مستقل #107>'
    Write-Host "سپس: sc.exe start `"$ServiceName`" و بررسی GET /health/live و پنل «آمادگی عملیاتی»."
}

function Invoke-Verify {
    $problems = New-Object System.Collections.Generic.List[string]

    $hostExe = Join-Path $InstallDirectory 'Vendor.Host.exe'
    if (-not (Test-Path -LiteralPath $hostExe)) { $problems.Add("فایل اجرایی پیدا نشد: $hostExe") }

    if (-not (Test-Path -LiteralPath $DataProtectionDirectory)) {
        $problems.Add("پوشهٔ کلیدهای Data Protection پیدا نشد: $DataProtectionDirectory")
    }
    else {
        $entries = Get-KeyDirectoryAcl -Path $DataProtectionDirectory
        $inherited = @($entries | Where-Object { $_.IsInherited })
        if ($inherited.Count -gt 0) {
            $problems.Add('پوشهٔ کلیدها هنوز ACL ارثی دارد؛ icacls /inheritance:r اجرا نشده است.')
        }

        $unexpected = @($entries | Where-Object {
            -not $_.IsInherited -and ($AllowedKeyDirectoryPrincipals -notcontains $_.IdentityReference.Value)
        })
        if ($unexpected.Count -gt 0) {
            $names = ($unexpected | ForEach-Object { $_.IdentityReference.Value } | Sort-Object -Unique) -join '، '
            $problems.Add("پوشهٔ کلیدها به هویت‌های غیرمجاز دسترسی می‌دهد: $names")
        }

        foreach ($principal in $AllowedKeyDirectoryPrincipals) {
            $granted = @($entries | Where-Object {
                -not $_.IsInherited -and
                $_.IdentityReference.Value -eq $principal -and
                ($_.FileSystemRights -band [Security.AccessControl.FileSystemRights]::FullControl) -ne 0
            })
            if ($granted.Count -eq 0) {
                $problems.Add("دسترسی FullControl برای $principal روی پوشهٔ کلیدها تنظیم نشده است.")
            }
        }
    }

    $service = Get-Service -Name $ServiceName -ErrorAction SilentlyContinue
    if ($null -eq $service) {
        $problems.Add("سرویس «$ServiceName» نصب نشده است.")
    }
    else {
        Write-Host ("وضعیت سرویس: {0}" -f $service.Status)
        if ($service.Status -ne 'Running') {
            $problems.Add("سرویس «$ServiceName» در وضعیت $($service.Status) است، نه Running.")
        }
    }

    try {
        $response = Invoke-WebRequest -Uri $HealthUri -UseBasicParsing -TimeoutSec 10
        Write-Host ("بررسی سلامت ({0}) پاسخ داد: {1}" -f $HealthUri, [int]$response.StatusCode)
    }
    catch {
        $problems.Add("بررسی سلامت $HealthUri ناموفق بود: $($_.Exception.Message)")
    }

    if ($problems.Count -gt 0) {
        Write-Host 'یافته‌های بررسی:' -ForegroundColor Yellow
        $problems | ForEach-Object { Write-Host " - $_" }
        throw 'بررسی آمادگی میزبان ناموفق بود.'
    }

    Write-Host 'بررسی آمادگی میزبان بدون یافته بود. مراحل محرمانه (Key Ceremony، Bootstrap، Restore Drill) همچنان خارج از این اسکریپت است.' -ForegroundColor Green
}

# -WhatIfPlan takes precedence: a planning request must never change ACLs or service state even
# when it is combined with -Install/-Verify. The common -WhatIf switch only affects ShouldProcess.
if ($WhatIfPlan -or (-not ($Install -or $Verify))) {
    Write-Host 'برنامهٔ اقدام (بدون تغییر سیستم):'
    Write-Host "  - بررسی وجود پوشهٔ نصب و فایل اجرایی در: $InstallDirectory"
    Write-Host "  - بازسازی DACL پوشهٔ کلیدها (فقط SYSTEM و $ServiceAccount): $DataProtectionDirectory"
    Write-Host "  - ثبت یا به‌روزرسانی سرویس «$ServiceName» با حساب «$ServiceAccount» و سیاست restart"
    Write-Host "  - بررسی سلامت: $HealthUri"
    Write-Host '  - سپس تنظیم متغیرهای محیطی طبق بخش ۲.۳ Runbook (بدون Secret در این اسکریپت)'
    Write-Host 'اجرای واقعی: .\Deploy-VendorHost.ps1 -Install   |   بررسی: .\Deploy-VendorHost.ps1 -Verify'
    return
}

Assert-Administrator

if ($Install) { Invoke-Install }
if ($Verify) { Invoke-Verify }
