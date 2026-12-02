using System.Diagnostics;
using System.Net;
using System.Net.Mail;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using Faranou.Vendor.Persistence;
using Faranou.Vendor.Persistence.Identity;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace Faranou.Vendor.Host.Authentication;

public sealed record ResolvedSmtpSettings(
    bool Enabled,
    string Source,
    string SmtpHost,
    int SmtpPort,
    string SecurityMode,
    string? UserName,
    string? Password,
    string FromAddress,
    string FromDisplayName,
    int TimeoutSeconds);

public sealed record SmtpDiagnosticOutcome(
    bool Succeeded,
    int DurationMs,
    string? ErrorCode);

public sealed class VendorSmtpManagementService(
    IDataProtectionProvider dataProtectionProvider,
    IOptions<VendorEmailOptions> fallbackOptions,
    IHostEnvironment hostEnvironment,
    TimeProvider timeProvider)
{
    public const string ProtectorPurpose = "Faranou.Vendor.SmtpSecret.v1";
    public const string PrimaryConfigKey = "primary";

    private readonly IDataProtector _protector = dataProtectionProvider.CreateProtector(ProtectorPurpose);

    public bool AllowPlaintextDevSmtp =>
        hostEnvironment.IsDevelopment() || hostEnvironment.IsEnvironment("Testing");

    public string ProtectPassword(string plaintextPassword)
    {
        ArgumentException.ThrowIfNullOrEmpty(plaintextPassword);
        return _protector.Protect(plaintextPassword);
    }

    public string? TryUnprotectPassword(string? protectedPassword)
    {
        if (string.IsNullOrWhiteSpace(protectedPassword))
        {
            return null;
        }

        try
        {
            return _protector.Unprotect(protectedPassword);
        }
        catch (CryptographicException)
        {
            return null;
        }
    }

    public async Task<ResolvedSmtpSettings> ResolveAsync(VendorDbContext db, CancellationToken cancellationToken)
    {
        try
        {
            var row = await db.SmtpConfigurations
                .AsNoTracking()
                .SingleOrDefaultAsync(item => item.ConfigKey == PrimaryConfigKey, cancellationToken);

            if (row is not null)
            {
                var password = TryUnprotectPassword(row.ProtectedPassword);
                var validTls = AllowPlaintextDevSmtp || !string.Equals(row.SecurityMode, "NoneDevOnly", StringComparison.Ordinal);
                var enabled = row.Enabled &&
                              validTls &&
                              !string.IsNullOrWhiteSpace(row.SmtpHost) &&
                              row.SmtpPort is >= 1 and <= 65535 &&
                              !string.IsNullOrWhiteSpace(row.FromAddress);

                return new ResolvedSmtpSettings(
                    enabled,
                    "database",
                    row.SmtpHost,
                    row.SmtpPort,
                    row.SecurityMode,
                    row.UserName,
                    password,
                    row.FromAddress,
                    row.FromDisplayName,
                    Math.Clamp(row.TimeoutSeconds, 3, 30));
            }
        }
        catch
        {
            // Fall back cleanly if the table has not been migrated yet during startup checks.
        }

        var cfg = fallbackOptions.Value;
        if (cfg.HasValidConfiguration())
        {
            var mode = cfg.UseTls ? "StartTls" : (AllowPlaintextDevSmtp ? "NoneDevOnly" : "StartTls");
            var validInEnv = cfg.UseTls || AllowPlaintextDevSmtp;
            return new ResolvedSmtpSettings(
                validInEnv,
                "configuration",
                cfg.SmtpHost ?? string.Empty,
                cfg.SmtpPort,
                mode,
                cfg.UserName,
                cfg.Password,
                cfg.FromAddress ?? string.Empty,
                cfg.FromDisplayName,
                15);
        }

        return new ResolvedSmtpSettings(
            false,
            "unconfigured",
            string.Empty,
            587,
            "StartTls",
            null,
            null,
            string.Empty,
            "Faranou Vendor Control Plane",
            15);
    }

    public async Task<SmtpDiagnosticOutcome> TestConnectionAsync(
        VendorDbContext db,
        Guid? triggeredByUserId,
        string? correlationId,
        CancellationToken cancellationToken)
    {
        var settings = await ResolveAsync(db, cancellationToken);
        if (string.IsNullOrWhiteSpace(settings.SmtpHost) || settings.SmtpPort is < 1 or > 65535)
        {
            await AppendLogAsync(db, "connection_test", "smtp-server", "SkippedUnconfigured", 0, "smtp_not_configured", triggeredByUserId, correlationId, cancellationToken);
            return new SmtpDiagnosticOutcome(false, 0, "smtp_not_configured");
        }

        if (!AllowPlaintextDevSmtp && string.Equals(settings.SecurityMode, "NoneDevOnly", StringComparison.Ordinal))
        {
            await AppendLogAsync(db, "connection_test", "smtp-server", "Failed", 0, "plaintext_smtp_forbidden_in_production", triggeredByUserId, correlationId, cancellationToken);
            return new SmtpDiagnosticOutcome(false, 0, "plaintext_smtp_forbidden_in_production");
        }

        var sw = Stopwatch.StartNew();
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(settings.TimeoutSeconds, 3, 20)));

        try
        {
            using var tcp = new TcpClient();
            await tcp.ConnectAsync(settings.SmtpHost, settings.SmtpPort, timeoutCts.Token);
            Stream network = tcp.GetStream();

            if (string.Equals(settings.SecurityMode, "ImplicitTls", StringComparison.Ordinal))
            {
                var ssl = new SslStream(network, leaveInnerStreamOpen: false);
                await ssl.AuthenticateAsClientAsync(settings.SmtpHost);
                network = ssl;
            }

            using var reader = new StreamReader(network, Encoding.ASCII, detectEncodingFromByteOrderMarks: false, bufferSize: 1024, leaveOpen: true);
            await using var writer = new StreamWriter(network, Encoding.ASCII, bufferSize: 1024, leaveOpen: true) { NewLine = "\r\n", AutoFlush = true };

            var banner = await reader.ReadLineAsync(timeoutCts.Token);
            if (string.IsNullOrWhiteSpace(banner) || !banner.StartsWith("220", StringComparison.Ordinal))
            {
                sw.Stop();
                await AppendLogAsync(db, "connection_test", "smtp-server", "Failed", (int)sw.ElapsedMilliseconds, "unexpected_smtp_banner", triggeredByUserId, correlationId, cancellationToken);
                return new SmtpDiagnosticOutcome(false, (int)sw.ElapsedMilliseconds, "unexpected_smtp_banner");
            }

            await writer.WriteLineAsync("EHLO vendor.faranou.local");
            var ehloAccepted = false;
            var startTlsAdvertised = false;
            while (true)
            {
                var line = await reader.ReadLineAsync(timeoutCts.Token);
                if (line is null)
                {
                    break;
                }

                if (line.StartsWith("250", StringComparison.Ordinal))
                {
                    ehloAccepted = true;
                    if (line.Contains("STARTTLS", StringComparison.OrdinalIgnoreCase))
                    {
                        startTlsAdvertised = true;
                    }

                    if (line.Length < 4 || line[3] == ' ')
                    {
                        break;
                    }
                }
                else
                {
                    break;
                }
            }

            if (!ehloAccepted)
            {
                sw.Stop();
                await AppendLogAsync(db, "connection_test", "smtp-server", "Failed", (int)sw.ElapsedMilliseconds, "ehlo_rejected", triggeredByUserId, correlationId, cancellationToken);
                return new SmtpDiagnosticOutcome(false, (int)sw.ElapsedMilliseconds, "ehlo_rejected");
            }

            if (string.Equals(settings.SecurityMode, "StartTls", StringComparison.Ordinal) && !startTlsAdvertised)
            {
                sw.Stop();
                await AppendLogAsync(db, "connection_test", "smtp-server", "Failed", (int)sw.ElapsedMilliseconds, "starttls_not_supported", triggeredByUserId, correlationId, cancellationToken);
                return new SmtpDiagnosticOutcome(false, (int)sw.ElapsedMilliseconds, "starttls_not_supported");
            }

            await writer.WriteLineAsync("QUIT");
            sw.Stop();
            await AppendLogAsync(db, "connection_test", "smtp-server", "Sent", (int)sw.ElapsedMilliseconds, null, triggeredByUserId, correlationId, cancellationToken);
            return new SmtpDiagnosticOutcome(true, (int)sw.ElapsedMilliseconds, null);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            sw.Stop();
            await AppendLogAsync(db, "connection_test", "smtp-server", "Failed", (int)sw.ElapsedMilliseconds, "connection_timeout", triggeredByUserId, correlationId, cancellationToken);
            return new SmtpDiagnosticOutcome(false, (int)sw.ElapsedMilliseconds, "connection_timeout");
        }
        catch (SocketException)
        {
            sw.Stop();
            await AppendLogAsync(db, "connection_test", "smtp-server", "Failed", (int)sw.ElapsedMilliseconds, "network_unreachable", triggeredByUserId, correlationId, cancellationToken);
            return new SmtpDiagnosticOutcome(false, (int)sw.ElapsedMilliseconds, "network_unreachable");
        }
        catch
        {
            sw.Stop();
            await AppendLogAsync(db, "connection_test", "smtp-server", "Failed", (int)sw.ElapsedMilliseconds, "tls_or_protocol_error", triggeredByUserId, correlationId, cancellationToken);
            return new SmtpDiagnosticOutcome(false, (int)sw.ElapsedMilliseconds, "tls_or_protocol_error");
        }
    }

    public async Task<SmtpDiagnosticOutcome> DeliverMessageAsync(
        VendorDbContext db,
        string category,
        string recipientEmail,
        string subject,
        string plainTextBody,
        Guid? triggeredByUserId,
        string? correlationId,
        CancellationToken cancellationToken)
    {
        var maskedRecipient = VendorClientTelemetryMasking.MaskEmail(recipientEmail);
        var settings = await ResolveAsync(db, cancellationToken);
        if (!settings.Enabled)
        {
            await AppendLogAsync(db, category, maskedRecipient, "SkippedUnconfigured", 0, "smtp_not_configured", triggeredByUserId, correlationId, cancellationToken);
            return new SmtpDiagnosticOutcome(false, 0, "smtp_not_configured");
        }

        if (string.IsNullOrWhiteSpace(recipientEmail) ||
            recipientEmail.Contains('\r', StringComparison.Ordinal) ||
            recipientEmail.Contains('\n', StringComparison.Ordinal) ||
            subject.Contains('\r', StringComparison.Ordinal) ||
            subject.Contains('\n', StringComparison.Ordinal))
        {
            await AppendLogAsync(db, category, maskedRecipient, "Failed", 0, "invalid_email_headers", triggeredByUserId, correlationId, cancellationToken);
            return new SmtpDiagnosticOutcome(false, 0, "invalid_email_headers");
        }

        var sw = Stopwatch.StartNew();
        try
        {
            using var message = new MailMessage
            {
                From = new MailAddress(settings.FromAddress, settings.FromDisplayName, Encoding.UTF8),
                Subject = subject,
                SubjectEncoding = Encoding.UTF8,
                Body = plainTextBody,
                BodyEncoding = Encoding.UTF8,
                IsBodyHtml = false
            };
            message.To.Add(new MailAddress(recipientEmail.Trim()));

            using var client = new SmtpClient(settings.SmtpHost, settings.SmtpPort)
            {
                EnableSsl = !string.Equals(settings.SecurityMode, "NoneDevOnly", StringComparison.Ordinal),
                DeliveryMethod = SmtpDeliveryMethod.Network,
                Timeout = Math.Clamp(settings.TimeoutSeconds, 3, 30) * 1000
            };

            if (!string.IsNullOrWhiteSpace(settings.UserName))
            {
                client.Credentials = new NetworkCredential(settings.UserName, settings.Password ?? string.Empty);
            }

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(settings.TimeoutSeconds, 3, 30)));
            await client.SendMailAsync(message, timeoutCts.Token);

            sw.Stop();
            await AppendLogAsync(db, category, maskedRecipient, "Sent", (int)sw.ElapsedMilliseconds, null, triggeredByUserId, correlationId, cancellationToken);
            return new SmtpDiagnosticOutcome(true, (int)sw.ElapsedMilliseconds, null);
        }
        catch (SmtpException)
        {
            sw.Stop();
            await AppendLogAsync(db, category, maskedRecipient, "Failed", (int)sw.ElapsedMilliseconds, "smtp_delivery_failed", triggeredByUserId, correlationId, cancellationToken);
            return new SmtpDiagnosticOutcome(false, (int)sw.ElapsedMilliseconds, "smtp_delivery_failed");
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            sw.Stop();
            await AppendLogAsync(db, category, maskedRecipient, "Failed", (int)sw.ElapsedMilliseconds, "delivery_timeout", triggeredByUserId, correlationId, cancellationToken);
            return new SmtpDiagnosticOutcome(false, (int)sw.ElapsedMilliseconds, "delivery_timeout");
        }
        catch
        {
            sw.Stop();
            await AppendLogAsync(db, category, maskedRecipient, "Failed", (int)sw.ElapsedMilliseconds, "delivery_transport_error", triggeredByUserId, correlationId, cancellationToken);
            return new SmtpDiagnosticOutcome(false, (int)sw.ElapsedMilliseconds, "delivery_transport_error");
        }
    }

    private async Task AppendLogAsync(
        VendorDbContext db,
        string category,
        string recipientMasked,
        string status,
        int durationMs,
        string? errorCode,
        Guid? triggeredByUserId,
        string? correlationId,
        CancellationToken cancellationToken)
    {
        try
        {
            db.EmailDeliveryLogs.Add(new VendorEmailDeliveryLog
            {
                Id = Guid.NewGuid(),
                CreatedAtUtc = timeProvider.GetUtcNow(),
                Category = category,
                RecipientMasked = recipientMasked,
                Status = status,
                DurationMs = Math.Max(0, durationMs),
                ErrorCode = errorCode,
                TriggeredByUserId = triggeredByUserId,
                CorrelationId = correlationId is { Length: > 100 } ? correlationId[..100] : correlationId
            });
            await db.SaveChangesAsync(cancellationToken);
        }
        catch
        {
            db.ChangeTracker.Clear();
        }
    }
}

/// <summary>
/// Default runtime <see cref="IVendorEmailSender"/> backed by encrypted <see cref="VendorSmtpConfiguration"/>
/// with automatic fallback to <see cref="VendorEmailOptions"/> and secret-free delivery logging.
/// </summary>
public sealed class DatabaseAwareVendorEmailSender(
    IServiceScopeFactory scopeFactory,
    VendorSmtpManagementService smtpService,
    IOptions<VendorEmailOptions> fallbackOptions) : IVendorEmailSender
{
    public bool IsConfigured
    {
        get
        {
            try
            {
                using var scope = scopeFactory.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<VendorDbContext>();
                var resolved = smtpService.ResolveAsync(db, CancellationToken.None).GetAwaiter().GetResult();
                return resolved.Enabled;
            }
            catch
            {
                return fallbackOptions.Value.HasValidConfiguration();
            }
        }
    }

    public async Task SendUsernameReminderAsync(
        string recipientEmail,
        string userName,
        CancellationToken cancellationToken = default)
    {
        var body = new StringBuilder()
            .AppendLine("درخواست یادآوری نام کاربری پنل مرکزی فرانو ثبت شد.")
            .AppendLine()
            .Append("نام کاربری فعال شما: ")
            .AppendLine(userName)
            .AppendLine()
            .AppendLine("اگر این درخواست از سوی شما نبوده است، هیچ تغییری در حساب شما ایجاد نشده و ورود همچنان نیازمند رمز عبور و عامل دوم (MFA) است.")
            .ToString();

        await SendTrackedAsync("username_reminder", recipientEmail, "یادآوری نام کاربری — پنل مرکزی فرانو", body, cancellationToken);
    }

    public async Task SendPasswordResetLinkAsync(
        string recipientEmail,
        Uri resetUri,
        DateTimeOffset expiresAtUtc,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(resetUri);
        var body = new StringBuilder()
            .AppendLine("درخواست بازنشانی رمز عبور حساب مدیر مرکزی فرانو ثبت شد.")
            .AppendLine("این پیوند یک‌بارمصرف است و پس از ۱۵ دقیقه یا اولین استفاده منقضی می‌شود:")
            .AppendLine()
            .AppendLine(resetUri.AbsoluteUri)
            .AppendLine()
            .Append("زمان انقضا (UTC): ")
            .AppendLine(expiresAtUtc.ToString("O"))
            .AppendLine("توجه: بازنشانی رمز عبور، احراز هویت دومرحله‌ای (MFA) حساب شما را غیرفعال نمی‌کند.")
            .ToString();

        await SendTrackedAsync("password_reset", recipientEmail, "بازنشانی یک‌بارمصرف رمز عبور — پنل مرکزی فرانو", body, cancellationToken);
    }

    public async Task SendEmailOtpAsync(
        string recipientEmail,
        string otpCode,
        DateTimeOffset expiresAtUtc,
        CancellationToken cancellationToken = default)
    {
        var body = new StringBuilder()
            .AppendLine("درخواست کد یک‌بارمصرف بازیابی حساب مدیر مرکزی فرانو ثبت شد.")
            .AppendLine()
            .Append("کد تأیید یک‌بارمصرف شما (معتبر به مدت ۱۰ دقیقه): ")
            .AppendLine(otpCode)
            .Append("زمان انقضا (UTC): ")
            .AppendLine(expiresAtUtc.ToString("O"))
            .AppendLine()
            .AppendLine("توجه امنیتی: این کد پس از اولین استفاده باطل می‌شود و هرگز احراز هویت دومرحله‌ای (MFA) حساب شما را غیرفعال نمی‌کند.")
            .ToString();

        await SendTrackedAsync("email_otp", recipientEmail, "کد یک‌بارمصرف بازیابی امنیتی — پنل مرکزی فرانو", body, cancellationToken);
    }

    public async Task SendSecurityAlertAsync(
        string recipientEmail,
        string subject,
        string plainTextBody,
        CancellationToken cancellationToken = default) =>
        await SendTrackedAsync("security_alert", recipientEmail, subject, plainTextBody, cancellationToken);

    private async Task SendTrackedAsync(
        string category,
        string recipientEmail,
        string subject,
        string body,
        CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<VendorDbContext>();
        var outcome = await smtpService.DeliverMessageAsync(
            db,
            category,
            recipientEmail,
            subject,
            body,
            triggeredByUserId: null,
            correlationId: Activity.Current?.TraceId.ToString(),
            cancellationToken);
        if (!outcome.Succeeded)
        {
            throw new InvalidOperationException($"Email delivery failed ({outcome.ErrorCode ?? "unknown"}).");
        }
    }
}
