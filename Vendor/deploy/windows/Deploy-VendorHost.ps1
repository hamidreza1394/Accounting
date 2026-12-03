<#
.SYNOPSIS
    نصب/به‌روزرسانی تکرارپذیر سرویس ویندوزی Vendor Control Plane (Issue #768).

.DESCRIPTION
    این اسکریپت فقط پیش‌نیازهای میزبان را آماده و سرویس «Farano Vendor» را ثبت یا به‌روزرسانی می‌کند.
    این اسکریپت هیچ مقدار Secret نمی‌سازد، هیچ Connection String را چاپ نمی‌کند و هیچ Migration،
    Bootstrap یا Key Ceremony را اجرا نمی‌کند. مراحل محرمانه باید طبق
    docs/VENDOR_DEPLOYMENT_AND_OPERATIONS_RUNBOOK.md توسط اپراتور مجاز و جداگانه انجام شود.

    حالت‌ها:
      -Install  : ساخت پوشه‌ها + ACL + ثبت/به‌روزرسانی سرویس
      -Verify   : بررسی سلامت محلی (فایل اجرایی، ACL، وضعیت سرویس، پاسخ /health)
      -WhatIfPlan: فقط گزارش اقدامات برنامه‌ریزی‌شده بدون تغییر سیستم (پیش‌فرض)

    هشدار صادقانه: این اسکریپت روی هیچ میزبان واقعی اجرا و تأیید نشده است؛ اجرای آن روی
    Windows Server مقصد همچنان نیازمند صورت‌جلسهٔ عملیاتی است (وضعیت: Implemented / Not Verified on target host).

.PARAMETER InstallDirectory
    پوشهٔ نصب که خروجی Publish در آن قرار می‌گیرد.

.PARAMETER DataProtectionDirectory
    پوشهٔ کلیدهای Data Protection (باید خارج از پوشهٔ برنامه و فقط برای حساب سرویس قابل خواندن باشد).

.PARAMETER ServiceAccount
    حساب اجرای سرویس (پیش‌فرض: Virtual Account «NT SERVICE\Farano Vendor»).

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
    [string]$HealthUri = 'http://127.0.0.1:5080/health'
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

function Assert-Administrator {
    $identity = [Security.Principal.WindowsIdentity]::GetCurrent()
    $principal = New-Object Security.Principal.WindowsPrincipal($identity)
    if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
        throw 'این اسکریپت باید در یک نشست PowerShell با دسترسی Administrator اجرا شود.'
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

function Invoke-Install {
    if (-not (Test-Path -LiteralPath $InstallDirectory)) {
        throw "پوشهٔ نصب پیدا نشد: $InstallDirectory (ابتدا خروجی Publish را در آن قرار دهید)."
    }

    $hostExe = Join-Path $InstallDirectory 'Vendor.Host.exe'
    if (-not (Test-Path -LiteralPath $hostExe)) {
        throw "فایل اجرایی سرویس پیدا نشد: $hostExe"
    }

    Assert-NotInsideInstallDirectory -Path $DataProtectionDirectory -InstallRoot $InstallDirectory

    if ($PSCmdlet.ShouldProcess($DataProtectionDirectory, 'ساخت پوشهٔ کلیدهای Data Protection')) {
        New-Item -ItemType Directory -Path $DataProtectionDirectory -Force | Out-Null
        # حذف ارث‌بری و اعطای دسترسی انحصاری به SYSTEM و حساب سرویس (بدون دسترسی کاربران تعاملی).
        & icacls.exe $DataProtectionDirectory /inheritance:r | Out-Null
        & icacls.exe $DataProtectionDirectory /grant:r 'NT AUTHORITY\SYSTEM:(OI)(CI)F' "${ServiceAccount}:(OI)(CI)M" | Out-Null
    }

    $existing = Get-Service -Name $ServiceName -ErrorAction SilentlyContinue
    if ($null -eq $existing) {
        if ($PSCmdlet.ShouldProcess($ServiceName, 'ثبت سرویس ویندوز')) {
            & sc.exe create $ServiceName binPath= "`"$hostExe`"" start= delayed-auto obj= "`"$ServiceAccount`"" | Out-Null
            & sc.exe failure $ServiceName reset= 86400 actions= restart/5000/restart/15000/restart/60000 | Out-Null
        }
    }
    elseif ($PSCmdlet.ShouldProcess($ServiceName, 'به‌روزرسانی مسیر اجرای سرویس موجود')) {
        & sc.exe config $ServiceName binPath= "`"$hostExe`"" start= delayed-auto | Out-Null
    }

    Write-Host 'نصب انجام شد. پیش از شروع سرویس، متغیرهای محیطی الزامی را طبق بخش ۲.۳ Runbook تنظیم کنید:' -ForegroundColor Yellow
    Write-Host '  FARANO_VENDOR_ASPNETCORE_ENVIRONMENT=Production'
    Write-Host '  FARANO_VENDOR_AllowedHosts=<hostname>   (بدون *)'
    Write-Host '  FARANO_VENDOR_DataProtection__KeysDirectory=<DataProtectionDirectory>'
    Write-Host '  FARANO_VENDOR_ConnectionStrings__VendorDb / __VendorMigrationDb (Secret، نه در این اسکریپت)'
    Write-Host '  FARANO_VENDOR_SchemaUpdate__Mode=Auto|Confirm'
    Write-Host '  FARANO_VENDOR_AuditCheckpoint__FilePath=<مسیر ذخیره‌گاه مستقل #107>'
    Write-Host 'سپس: sc.exe start "Farano Vendor" و بررسی GET /health و پنل «آمادگی عملیاتی».'
}

function Invoke-Verify {
    $problems = New-Object System.Collections.Generic.List[string]

    $hostExe = Join-Path $InstallDirectory 'Vendor.Host.exe'
    if (-not (Test-Path -LiteralPath $hostExe)) { $problems.Add("فایل اجرایی پیدا نشد: $hostExe") }

    if (-not (Test-Path -LiteralPath $DataProtectionDirectory)) {
        $problems.Add("پوشهٔ کلیدهای Data Protection پیدا نشد: $DataProtectionDirectory")
    }
    else {
        $acl = Get-Acl -LiteralPath $DataProtectionDirectory
        $inherited = $acl.Access | Where-Object { $_.IsInherited }
        if ($inherited.Count -gt 0) {
            $problems.Add('پوشهٔ کلیدها هنوز ACL ارثی دارد؛ icacls /inheritance:r اجرا نشده است.')
        }
    }

    $service = Get-Service -Name $ServiceName -ErrorAction SilentlyContinue
    if ($null -eq $service) {
        $problems.Add("سرویس «$ServiceName» نصب نشده است.")
    }
    else {
        Write-Host ("وضعیت سرویس: {0}" -f $service.Status)
    }

    try {
        $response = Invoke-WebRequest -Uri $HealthUri -UseBasicParsing -TimeoutSec 10
        Write-Host ("/health پاسخ داد: {0}" -f [int]$response.StatusCode)
    }
    catch {
        $problems.Add("بررسی /health ناموفق بود: $($_.Exception.Message)")
    }

    if ($problems.Count -gt 0) {
        Write-Host 'یافته‌های بررسی:' -ForegroundColor Yellow
        $problems | ForEach-Object { Write-Host " - $_" }
        throw 'بررسی آمادگی میزبان ناموفق بود.'
    }

    Write-Host 'بررسی آمادگی میزبان بدون یافته بود. مراحل محرمانه (Key Ceremony، Bootstrap، Restore Drill) همچنان خارج از این اسکریپت است.' -ForegroundColor Green
}

if (-not ($Install -or $Verify -or $WhatIfPlan)) { $WhatIfPlan = $true }

if ($WhatIfPlan -and -not ($Install -or $Verify)) {
    Write-Host 'برنامهٔ اقدام (بدون تغییر سیستم):'
    Write-Host "  - ساخت/بررسی پوشهٔ نصب: $InstallDirectory"
    Write-Host "  - ساخت پوشهٔ کلیدها و محدودسازی ACL: $DataProtectionDirectory"
    Write-Host "  - ثبت یا به‌روزرسانی سرویس «$ServiceName» با حساب «$ServiceAccount»"
    Write-Host '  - سپس تنظیم متغیرهای محیطی و اجرای Get-Content Runbook بخش ۲.۳'
    Write-Host 'اجرای واقعی: .\Deploy-VendorHost.ps1 -Install'
    return
}

Assert-Administrator

if ($Install) { Invoke-Install }
if ($Verify) { Invoke-Verify }
