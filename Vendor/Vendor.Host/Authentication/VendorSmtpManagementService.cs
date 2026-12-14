using System.Diagnostics;
using System.Globalization;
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
using Microsoft.Extensions.Logging;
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
    TimeProvider timeProvider,
    ILogger<VendorSmtpManagementService> logger)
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
        catch (CryptographicException ex)
        {
            logger.LogWarning("Failed to unprotect stored SMTP password ({ExceptionType}).", ex.GetType().Name);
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
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning("Falling back to static SMTP configuration because database lookup failed ({ExceptionType}).", ex.GetType().Name);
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
            Stream activeStream = tcp.GetStream();
            SslStream? upgradedSsl = null;

            try
            {
                if (string.Equals(settings.SecurityMode, "ImplicitTls", StringComparison.Ordinal))
                {
                    upgradedSsl = new SslStream(activeStream, leaveInnerStreamOpen: false);
                    await upgradedSsl.AuthenticateAsClientAsync(
                        new SslClientAuthenticationOptions { TargetHost = settings.SmtpHost },
                        timeoutCts.Token);
                    activeStream = upgradedSsl;
                }

                var banner = await ReadSmtpResponseAsync(activeStream, timeoutCts.Token);
                if (banner.StatusCode != 220)
                {
                    sw.Stop();
                    await AppendLogAsync(db, "connection_test", "smtp-server", "Failed", (int)sw.ElapsedMilliseconds, "unexpected_smtp_banner", triggeredByUserId, correlationId, cancellationToken);
                    return new SmtpDiagnosticOutcome(false, (int)sw.ElapsedMilliseconds, "unexpected_smtp_banner");
                }

                await WriteSmtpCommandAsync(activeStream, "EHLO vendor.faranou.local", timeoutCts.Token);
                var ehlo = await ReadSmtpResponseAsync(activeStream, timeoutCts.Token);
                if (ehlo.StatusCode != 250)
                {
                    sw.Stop();
                    await AppendLogAsync(db, "connection_test", "smtp-server", "Failed", (int)sw.ElapsedMilliseconds, "ehlo_rejected", triggeredByUserId, correlationId, cancellationToken);
                    return new SmtpDiagnosticOutcome(false, (int)sw.ElapsedMilliseconds, "ehlo_rejected");
                }

                if (string.Equals(settings.SecurityMode, "StartTls", StringComparison.Ordinal))
                {
                    var startTlsAdvertised = ehlo.Lines.Any(line => line.Contains("STARTTLS", StringComparison.OrdinalIgnoreCase));
                    if (!startTlsAdvertised)
                    {
                        sw.Stop();
                        await AppendLogAsync(db, "connection_test", "smtp-server", "Failed", (int)sw.ElapsedMilliseconds, "starttls_not_supported", triggeredByUserId, correlationId, cancellationToken);
                        return new SmtpDiagnosticOutcome(false, (int)sw.ElapsedMilliseconds, "starttls_not_supported");
                    }

                    // Actually perform the STARTTLS command and TLS certificate handshake so broken TLS servers fail here.
                    await WriteSmtpCommandAsync(activeStream, "STARTTLS", timeoutCts.Token);
                    var startTlsReady = await ReadSmtpResponseAsync(activeStream, timeoutCts.Token);
                    if (startTlsReady.StatusCode != 220)
                    {
                        sw.Stop();
                        await AppendLogAsync(db, "connection_test", "smtp-server", "Failed", (int)sw.ElapsedMilliseconds, "starttls_rejected", triggeredByUserId, correlationId, cancellationToken);
                        return new SmtpDiagnosticOutcome(false, (int)sw.ElapsedMilliseconds, "starttls_rejected");
                    }

                    upgradedSsl = new SslStream(activeStream, leaveInnerStreamOpen: false);
                    await upgradedSsl.AuthenticateAsClientAsync(
                        new SslClientAuthenticationOptions { TargetHost = settings.SmtpHost },
                        timeoutCts.Token);
                    activeStream = upgradedSsl;

                    await WriteSmtpCommandAsync(activeStream, "EHLO vendor.faranou.local", timeoutCts.Token);
                    var postTlsEhlo = await ReadSmtpResponseAsync(activeStream, timeoutCts.Token);
                    if (postTlsEhlo.StatusCode != 250)
                    {
                        sw.Stop();
                        await AppendLogAsync(db, "connection_test", "smtp-server", "Failed", (int)sw.ElapsedMilliseconds, "post_tls_ehlo_rejected", triggeredByUserId, correlationId, cancellationToken);
                        return new SmtpDiagnosticOutcome(false, (int)sw.ElapsedMilliseconds, "post_tls_ehlo_rejected");
                    }
                }

                await WriteSmtpCommandAsync(activeStream, "QUIT", timeoutCts.Token);
                sw.Stop();
                await AppendLogAsync(db, "connection_test", "smtp-server", "Sent", (int)sw.ElapsedMilliseconds, null, triggeredByUserId, correlationId, cancellationToken);
                return new SmtpDiagnosticOutcome(true, (int)sw.ElapsedMilliseconds, null);
            }
            finally
            {
                if (upgradedSsl is not null)
                {
                    await upgradedSsl.DisposeAsync();
                }
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            sw.Stop();
            logger.LogWarning("SMTP connection test timed out after {ElapsedMs}ms.", sw.ElapsedMilliseconds);
            await AppendLogAsync(db, "connection_test", "smtp-server", "Failed", (int)sw.ElapsedMilliseconds, "connection_timeout", triggeredByUserId, correlationId, cancellationToken);
            return new SmtpDiagnosticOutcome(false, (int)sw.ElapsedMilliseconds, "connection_timeout");
        }
        catch (SocketException ex)
        {
            sw.Stop();
            logger.LogWarning("SMTP connection test failed due to network error ({SocketErrorCode}).", ex.SocketErrorCode);
            await AppendLogAsync(db, "connection_test", "smtp-server", "Failed", (int)sw.ElapsedMilliseconds, "network_unreachable", triggeredByUserId, correlationId, cancellationToken);
            return new SmtpDiagnosticOutcome(false, (int)sw.ElapsedMilliseconds, "network_unreachable");
        }
        catch (Exception ex)
        {
            sw.Stop();
            logger.LogWarning("SMTP connection test failed during TLS or protocol negotiation ({ExceptionType}).", ex.GetType().Name);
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
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(settings.TimeoutSeconds, 3, 30)));

        try
        {
            if (string.Equals(settings.SecurityMode, "ImplicitTls", StringComparison.Ordinal))
            {
                await SendOverImplicitTlsAsync(settings, recipientEmail.Trim(), subject, plainTextBody, timeoutCts.Token);
            }
            else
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

                await client.SendMailAsync(message, timeoutCts.Token);
            }

            sw.Stop();
            await AppendLogAsync(db, category, maskedRecipient, "Sent", (int)sw.ElapsedMilliseconds, null, triggeredByUserId, correlationId, cancellationToken);
            return new SmtpDiagnosticOutcome(true, (int)sw.ElapsedMilliseconds, null);
        }
        catch (SmtpException ex)
        {
            sw.Stop();
            logger.LogWarning("SMTP delivery failed for category {Category} ({StatusCode}).", category, ex.StatusCode);
            await AppendLogAsync(db, category, maskedRecipient, "Failed", (int)sw.ElapsedMilliseconds, "smtp_delivery_failed", triggeredByUserId, correlationId, cancellationToken);
            return new SmtpDiagnosticOutcome(false, (int)sw.ElapsedMilliseconds, "smtp_delivery_failed");
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            sw.Stop();
            logger.LogWarning("SMTP delivery timed out for category {Category}.", category);
            await AppendLogAsync(db, category, maskedRecipient, "Failed", (int)sw.ElapsedMilliseconds, "delivery_timeout", triggeredByUserId, correlationId, cancellationToken);
            return new SmtpDiagnosticOutcome(false, (int)sw.ElapsedMilliseconds, "delivery_timeout");
        }
        catch (Exception ex)
        {
            sw.Stop();
            logger.LogWarning("SMTP transport error for category {Category} ({ExceptionType}).", category, ex.GetType().Name);
            await AppendLogAsync(db, category, maskedRecipient, "Failed", (int)sw.ElapsedMilliseconds, "delivery_transport_error", triggeredByUserId, correlationId, cancellationToken);
            return new SmtpDiagnosticOutcome(false, (int)sw.ElapsedMilliseconds, "delivery_transport_error");
        }
    }

    /// <summary>
    /// Delivers an RFC 5322 UTF-8 Base64 message over implicit TLS (port 465 / SMTPS), which
    /// <see cref="SmtpClient"/> does not support natively because <c>EnableSsl</c> only performs STARTTLS.
    /// </summary>
    private async Task SendOverImplicitTlsAsync(
        ResolvedSmtpSettings settings,
        string recipientAddress,
        string subject,
        string plainTextBody,
        CancellationToken cancellationToken)
    {
        var fromMail = new MailAddress(settings.FromAddress);
        var toMail = new MailAddress(recipientAddress);

        using var tcp = new TcpClient();
        await tcp.ConnectAsync(settings.SmtpHost, settings.SmtpPort, cancellationToken);
        await using var ssl = new SslStream(tcp.GetStream(), leaveInnerStreamOpen: false);
        await ssl.AuthenticateAsClientAsync(
            new SslClientAuthenticationOptions { TargetHost = settings.SmtpHost },
            cancellationToken);

        var banner = await ReadSmtpResponseAsync(ssl, cancellationToken);
        if (banner.StatusCode != 220)
        {
            throw new SmtpException(SmtpStatusCode.ServiceNotAvailable, "Unexpected SMTPS greeting.");
        }

        await WriteSmtpCommandAsync(ssl, "EHLO vendor.faranou.local", cancellationToken);
        var ehlo = await ReadSmtpResponseAsync(ssl, cancellationToken);
        if (ehlo.StatusCode != 250)
        {
            throw new SmtpException(SmtpStatusCode.GeneralFailure, "SMTPS EHLO rejected.");
        }

        if (!string.IsNullOrWhiteSpace(settings.UserName))
        {
            var authPlainBytes = Encoding.UTF8.GetBytes($"\0{settings.UserName}\0{settings.Password ?? string.Empty}");
            await WriteSmtpCommandAsync(ssl, $"AUTH PLAIN {Convert.ToBase64String(authPlainBytes)}", cancellationToken);
            var authResp = await ReadSmtpResponseAsync(ssl, cancellationToken);
            if (authResp.StatusCode != 235)
            {
                throw new SmtpException(SmtpStatusCode.ClientNotPermitted, "SMTPS authentication rejected.");
            }
        }

        await WriteSmtpCommandAsync(ssl, $"MAIL FROM:<{fromMail.Address}>", cancellationToken);
        if ((await ReadSmtpResponseAsync(ssl, cancellationToken)).StatusCode != 250)
        {
            throw new SmtpException(SmtpStatusCode.GeneralFailure, "SMTPS MAIL FROM rejected.");
        }

        await WriteSmtpCommandAsync(ssl, $"RCPT TO:<{toMail.Address}>", cancellationToken);
        var rcptCode = (await ReadSmtpResponseAsync(ssl, cancellationToken)).StatusCode;
        if (rcptCode is not (250 or 251))
        {
            throw new SmtpException(SmtpStatusCode.MailboxUnavailable, "SMTPS RCPT TO rejected.");
        }

        await WriteSmtpCommandAsync(ssl, "DATA", cancellationToken);
        if ((await ReadSmtpResponseAsync(ssl, cancellationToken)).StatusCode != 354)
        {
            throw new SmtpException(SmtpStatusCode.GeneralFailure, "SMTPS DATA rejected.");
        }

        var encodedSubject = $"=?UTF-8?B?{Convert.ToBase64String(Encoding.UTF8.GetBytes(subject))}?=";
        var encodedFromName = string.IsNullOrWhiteSpace(settings.FromDisplayName)
            ? fromMail.Address
            : $"=?UTF-8?B?{Convert.ToBase64String(Encoding.UTF8.GetBytes(settings.FromDisplayName))}?= <{fromMail.Address}>";
        var encodedBody = Convert.ToBase64String(
            Encoding.UTF8.GetBytes(plainTextBody),
            Base64FormattingOptions.InsertLineBreaks);

        var mimeBuilder = new StringBuilder()
            .Append("Date: ").Append(timeProvider.GetUtcNow().ToString("R", CultureInfo.InvariantCulture)).Append("\r\n")
            .Append("From: ").Append(encodedFromName).Append("\r\n")
            .Append("To: <").Append(toMail.Address).Append(">\r\n")
            .Append("Message-ID: <").Append(Guid.NewGuid().ToString("N")).Append("@vendor.faranou.local>\r\n")
            .Append("Subject: ").Append(encodedSubject).Append("\r\n")
            .Append("MIME-Version: 1.0\r\n")
            .Append("Content-Type: text/plain; charset=utf-8\r\n")
            .Append("Content-Transfer-Encoding: base64\r\n\r\n")
            .Append(encodedBody)
            .Append("\r\n.\r\n");

        var payloadBytes = Encoding.ASCII.GetBytes(mimeBuilder.ToString());
        await ssl.WriteAsync(payloadBytes, cancellationToken);
        await ssl.FlushAsync(cancellationToken);

        if ((await ReadSmtpResponseAsync(ssl, cancellationToken)).StatusCode != 250)
        {
            throw new SmtpException(SmtpStatusCode.TransactionFailed, "SMTPS message body rejected.");
        }

        await WriteSmtpCommandAsync(ssl, "QUIT", cancellationToken);
    }

    private static async Task WriteSmtpCommandAsync(Stream stream, string command, CancellationToken cancellationToken)
    {
        var bytes = Encoding.ASCII.GetBytes(command + "\r\n");
        await stream.WriteAsync(bytes, cancellationToken);
        await stream.FlushAsync(cancellationToken);
    }

    private static async Task<(int StatusCode, List<string> Lines)> ReadSmtpResponseAsync(Stream stream, CancellationToken cancellationToken)
    {
        var lines = new List<string>();
        var statusCode = 0;
        while (true)
        {
            var line = await ReadAsciiLineAsync(stream, cancellationToken);
            if (line is null)
            {
                break;
            }

            lines.Add(line);
            if (line.Length >= 3 && int.TryParse(line.AsSpan(0, 3), NumberStyles.None, CultureInfo.InvariantCulture, out var parsed))
            {
                statusCode = parsed;
            }

            if (line.Length < 4 || line[3] != '-')
            {
                break;
            }
        }

        return (statusCode, lines);
    }

    private static async Task<string?> ReadAsciiLineAsync(Stream stream, CancellationToken cancellationToken)
    {
        var bytes = new List<byte>(128);
        var single = new byte[1];
        while (bytes.Count < 4096)
        {
            var read = await stream.ReadAsync(single.AsMemory(0, 1), cancellationToken);
            if (read == 0)
            {
                return bytes.Count == 0 ? null : Encoding.ASCII.GetString(bytes.ToArray());
            }

            if (single[0] == (byte)'\n')
            {
                if (bytes.Count > 0 && bytes[^1] == (byte)'\r')
                {
                    bytes.RemoveAt(bytes.Count - 1);
                }

                return Encoding.ASCII.GetString(bytes.ToArray());
            }

            bytes.Add(single[0]);
        }

        return Encoding.ASCII.GetString(bytes.ToArray());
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
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning("Failed to persist SMTP delivery log entry for category {Category} ({ExceptionType}).", category, ex.GetType().Name);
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
    IOptions<VendorEmailOptions> fallbackOptions,
    ILogger<DatabaseAwareVendorEmailSender> logger) : IVendorEmailSender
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
            catch (Exception ex)
            {
                logger.LogWarning("Falling back to static email readiness check ({ExceptionType}).", ex.GetType().Name);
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
