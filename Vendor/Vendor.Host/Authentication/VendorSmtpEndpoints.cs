using System.Diagnostics;
using System.Net.Mail;
using System.Security.Claims;
using Faranou.Vendor.Host.Authorization;
using Faranou.Vendor.Persistence;
using Faranou.Vendor.Persistence.Auditing;
using Faranou.Vendor.Persistence.Identity;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;

namespace Faranou.Vendor.Host.Authentication;

public static class VendorSmtpEndpoints
{
    private static readonly HashSet<string> AllowedSecurityModes = new(StringComparer.Ordinal)
    {
        "StartTls",
        "ImplicitTls",
        "NoneDevOnly"
    };

    public static IEndpointRouteBuilder MapVendorSmtpEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints
            .MapGroup("/api/admin/smtp")
            .RequireAuthorization(VendorPermissionCatalog.PolicyFor(VendorPermissionCatalog.AdministratorsManage));

        group.MapGet("/", async (
            HttpContext context,
            VendorDbContext db,
            VendorSmtpManagementService smtpService,
            IHostEnvironment hostEnvironment,
            CancellationToken cancellationToken) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            var row = await db.SmtpConfigurations
                .AsNoTracking()
                .SingleOrDefaultAsync(
                    item => item.ConfigKey == VendorSmtpManagementService.PrimaryConfigKey,
                    cancellationToken);
            var resolved = await smtpService.ResolveAsync(db, cancellationToken);

            var recentLogs = await db.EmailDeliveryLogs
                .AsNoTracking()
                .OrderByDescending(item => item.CreatedAtUtc)
                .ThenByDescending(item => item.Id)
                .Take(30)
                .Select(item => new
                {
                    id = item.Id,
                    createdAtUtc = item.CreatedAtUtc,
                    category = item.Category,
                    recipientMasked = item.RecipientMasked,
                    status = item.Status,
                    durationMs = item.DurationMs,
                    errorCode = item.ErrorCode
                })
                .ToListAsync(cancellationToken);

            return Results.Ok(new
            {
                environmentName = hostEnvironment.EnvironmentName,
                allowPlaintextDevSmtp = smtpService.AllowPlaintextDevSmtp,
                effectiveSource = resolved.Source,
                effectivelyEnabled = resolved.Enabled,
                configuration = row is null
                    ? new
                    {
                        enabled = resolved.Enabled,
                        smtpHost = resolved.SmtpHost,
                        smtpPort = resolved.SmtpPort,
                        securityMode = resolved.SecurityMode,
                        userName = resolved.UserName ?? string.Empty,
                        hasSavedPassword = !string.IsNullOrEmpty(resolved.Password),
                        fromAddress = resolved.FromAddress,
                        fromDisplayName = resolved.FromDisplayName,
                        timeoutSeconds = resolved.TimeoutSeconds,
                        updatedAtUtc = (DateTimeOffset?)null,
                        rowVersion = (string?)null
                    }
                    : new
                    {
                        enabled = row.Enabled,
                        smtpHost = row.SmtpHost,
                        smtpPort = row.SmtpPort,
                        securityMode = row.SecurityMode,
                        userName = row.UserName ?? string.Empty,
                        hasSavedPassword = !string.IsNullOrWhiteSpace(row.ProtectedPassword),
                        fromAddress = row.FromAddress,
                        fromDisplayName = row.FromDisplayName,
                        timeoutSeconds = row.TimeoutSeconds,
                        updatedAtUtc = (DateTimeOffset?)row.UpdatedAtUtc,
                        rowVersion = row.RowVersion.Length > 0 ? Convert.ToBase64String(row.RowVersion) : null
                    },
                deliveryLogs = recentLogs
            });
        });

        group.MapPut("/", async (
            UpdateVendorSmtpRequest request,
            HttpContext context,
            IAntiforgery antiforgery,
            VendorDbContext db,
            VendorSmtpManagementService smtpService,
            Microsoft.Extensions.Options.IOptions<VendorEmailOptions> fallbackOptions,
            IVendorAuditWriter auditWriter,
            TimeProvider timeProvider,
            CancellationToken cancellationToken) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            if (!await antiforgery.IsRequestValidAsync(context))
            {
                return Results.BadRequest(new { error = "invalid_antiforgery_token" });
            }

            if (!Guid.TryParse(context.User.FindFirstValue(ClaimTypes.NameIdentifier), out var actorId))
            {
                return Results.Unauthorized();
            }

            var host = request.SmtpHost?.Trim() ?? string.Empty;
            var securityMode = request.SecurityMode?.Trim() ?? "StartTls";
            var fromAddress = request.FromAddress?.Trim() ?? string.Empty;
            var fromDisplayName = string.IsNullOrWhiteSpace(request.FromDisplayName)
                ? "Faranou Vendor Control Plane"
                : request.FromDisplayName.Trim();
            var userName = string.IsNullOrWhiteSpace(request.UserName) ? null : request.UserName.Trim();

            if (!AllowedSecurityModes.Contains(securityMode))
            {
                return Results.BadRequest(new { error = "invalid_security_mode" });
            }

            if (!smtpService.AllowPlaintextDevSmtp &&
                string.Equals(securityMode, "NoneDevOnly", StringComparison.Ordinal))
            {
                return Results.BadRequest(new { error = "plaintext_smtp_forbidden_in_production" });
            }

            if (request.Enabled &&
                (string.IsNullOrWhiteSpace(host) ||
                 host.Length > 255 ||
                 request.SmtpPort is < 1 or > 65535 ||
                 string.IsNullOrWhiteSpace(fromAddress)))
            {
                return Results.BadRequest(new { error = "invalid_smtp_settings" });
            }

            if (ContainsHeaderBreak(host) ||
                ContainsHeaderBreak(fromAddress) ||
                ContainsHeaderBreak(fromDisplayName) ||
                ContainsHeaderBreak(userName))
            {
                return Results.BadRequest(new { error = "invalid_header_characters" });
            }

            if (!string.IsNullOrWhiteSpace(fromAddress) && !MailAddress.TryCreate(fromAddress, out _))
            {
                return Results.BadRequest(new { error = "invalid_from_address" });
            }

            var timeoutSeconds = Math.Clamp(request.TimeoutSeconds, 3, 30);
            var now = timeProvider.GetUtcNow();
            var correlationId = Activity.Current?.TraceId.ToString() ?? context.TraceIdentifier;

            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
            var existing = await db.SmtpConfigurations
                .SingleOrDefaultAsync(
                    item => item.ConfigKey == VendorSmtpManagementService.PrimaryConfigKey,
                    cancellationToken);

            var isFirstRow = existing is null;
            if (existing is null)
            {
                existing = new VendorSmtpConfiguration
                {
                    Id = Guid.NewGuid(),
                    ConfigKey = VendorSmtpManagementService.PrimaryConfigKey
                };
                db.SmtpConfigurations.Add(existing);
            }
            else
            {
                // A null/blank version authorises creation only. When another operator created the
                // primary row after this form was loaded, silently overwriting their settings is not
                // acceptable: the client must reload and resubmit with the current version.
                if (string.IsNullOrWhiteSpace(request.RowVersion))
                {
                    await transaction.RollbackAsync(CancellationToken.None);
                    return Results.Conflict(new { error = "concurrency_conflict" });
                }

                byte[] expectedRowVersion;
                try
                {
                    expectedRowVersion = Convert.FromBase64String(request.RowVersion.Trim());
                }
                catch (FormatException)
                {
                    await transaction.RollbackAsync(CancellationToken.None);
                    return Results.BadRequest(new { error = "invalid_row_version" });
                }

                if (!existing.RowVersion.AsSpan().SequenceEqual(expectedRowVersion))
                {
                    await transaction.RollbackAsync(CancellationToken.None);
                    return Results.Conflict(new { error = "concurrency_conflict" });
                }
            }

            existing.Enabled = request.Enabled;
            existing.SmtpHost = host;
            existing.SmtpPort = Math.Clamp(request.SmtpPort, 1, 65535);
            existing.SecurityMode = securityMode;
            existing.UserName = userName;
            existing.FromAddress = fromAddress;
            existing.FromDisplayName = fromDisplayName.Length > 120 ? fromDisplayName[..120] : fromDisplayName;
            existing.TimeoutSeconds = timeoutSeconds;
            existing.UpdatedAtUtc = now;
            existing.UpdatedByUserId = actorId;

            if (request.ClearPassword)
            {
                existing.ProtectedPassword = null;
            }
            else if (!string.IsNullOrEmpty(request.NewPassword))
            {
                if (request.NewPassword.Length > 512)
                {
                    await transaction.RollbackAsync(CancellationToken.None);
                    return Results.BadRequest(new { error = "password_too_long" });
                }

                existing.ProtectedPassword = smtpService.ProtectPassword(request.NewPassword);
            }
            else if (isFirstRow &&
                     !string.IsNullOrEmpty(fallbackOptions.Value.Password) &&
                     IsSameFallbackAccount(host, userName, fallbackOptions.Value))
            {
                // Preserve an already-configured fallback password when migrating to DB-backed settings
                // without requiring the operator to re-enter it. This is only allowed for the exact
                // same relay and account: carrying a credential to a different host would disclose it.
                existing.ProtectedPassword = smtpService.ProtectPassword(fallbackOptions.Value.Password);
            }

            await auditWriter.AppendAsync(new VendorAuditWriteRequest(
                actorId,
                "vendor.smtp.config.updated",
                nameof(VendorSmtpConfiguration),
                existing.Id.ToString("D"),
                correlationId), cancellationToken);

            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);

            return Results.Ok(new
            {
                saved = true,
                hasSavedPassword = !string.IsNullOrWhiteSpace(existing.ProtectedPassword),
                updatedAtUtc = existing.UpdatedAtUtc,
                rowVersion = Convert.ToBase64String(existing.RowVersion)
            });
        }).RequireRateLimiting("vendor-auth");

        group.MapPost("/test-connection", async (
            HttpContext context,
            IAntiforgery antiforgery,
            VendorDbContext db,
            VendorSmtpManagementService smtpService,
            IVendorAuditWriter auditWriter,
            CancellationToken cancellationToken) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            if (!await antiforgery.IsRequestValidAsync(context))
            {
                return Results.BadRequest(new { error = "invalid_antiforgery_token" });
            }

            if (!Guid.TryParse(context.User.FindFirstValue(ClaimTypes.NameIdentifier), out var actorId))
            {
                return Results.Unauthorized();
            }

            var correlationId = Activity.Current?.TraceId.ToString() ?? context.TraceIdentifier;
            var outcome = await smtpService.TestConnectionAsync(db, actorId, correlationId, cancellationToken);
            await auditWriter.AppendAsync(new VendorAuditWriteRequest(
                actorId,
                "vendor.smtp.connection.tested",
                nameof(VendorSmtpConfiguration),
                VendorSmtpManagementService.PrimaryConfigKey,
                correlationId), cancellationToken);

            return Results.Ok(new
            {
                succeeded = outcome.Succeeded,
                durationMs = outcome.DurationMs,
                errorCode = outcome.ErrorCode
            });
        }).RequireRateLimiting("vendor-auth");

        group.MapPost("/send-test", async (
            SendTestEmailRequest request,
            HttpContext context,
            IAntiforgery antiforgery,
            VendorDbContext db,
            VendorSmtpManagementService smtpService,
            IVendorAuditWriter auditWriter,
            TimeProvider timeProvider,
            CancellationToken cancellationToken) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            if (!await antiforgery.IsRequestValidAsync(context))
            {
                return Results.BadRequest(new { error = "invalid_antiforgery_token" });
            }

            if (!Guid.TryParse(context.User.FindFirstValue(ClaimTypes.NameIdentifier), out var actorId))
            {
                return Results.Unauthorized();
            }

            var recipient = request.RecipientEmail?.Trim() ?? string.Empty;
            if (string.IsNullOrWhiteSpace(recipient) ||
                recipient.Length > 256 ||
                ContainsHeaderBreak(recipient) ||
                !MailAddress.TryCreate(recipient, out _))
            {
                return Results.BadRequest(new { error = "invalid_recipient_email" });
            }

            var correlationId = Activity.Current?.TraceId.ToString() ?? context.TraceIdentifier;
            var now = timeProvider.GetUtcNow();
            var body = $"این پیام آزمایشی در تاریخ {now:O} (UTC) از پنل مرکزی فرانو برای بررسی صحت تحویل ایمیل و رمزنگاری تنظیمات SMTP ارسال شد. هیچ داده محرمانه‌ای در این پیام وجود ندارد.";

            var outcome = await smtpService.DeliverMessageAsync(
                db,
                "test_email",
                recipient,
                "آزمایش تحویل ایمیل — پنل مرکزی فرانو",
                body,
                actorId,
                correlationId,
                cancellationToken);

            await auditWriter.AppendAsync(new VendorAuditWriteRequest(
                actorId,
                "vendor.smtp.test-email.sent",
                nameof(VendorSmtpConfiguration),
                VendorSmtpManagementService.PrimaryConfigKey,
                correlationId), cancellationToken);

            return Results.Ok(new
            {
                succeeded = outcome.Succeeded,
                durationMs = outcome.DurationMs,
                errorCode = outcome.ErrorCode
            });
        }).RequireRateLimiting("vendor-auth");

        return endpoints;
    }

    private static bool ContainsHeaderBreak(string? value) =>
        value is not null &&
        (value.Contains('\r', StringComparison.Ordinal) || value.Contains('\n', StringComparison.Ordinal));

    /// <summary>
    /// True only when the submitted relay and account are the same SMTP identity as the
    /// deployment-level fallback, so its stored password may be reused for the first database row.
    /// </summary>
    internal static bool IsSameFallbackAccount(string host, string? userName, VendorEmailOptions fallback) =>
        string.Equals(host?.Trim(), fallback.SmtpHost?.Trim(), StringComparison.OrdinalIgnoreCase) &&
        string.Equals(userName?.Trim(), fallback.UserName?.Trim(), StringComparison.Ordinal);

    public sealed record UpdateVendorSmtpRequest(
        bool Enabled,
        string SmtpHost,
        int SmtpPort,
        string SecurityMode,
        string? UserName,
        string? NewPassword,
        bool ClearPassword,
        string FromAddress,
        string? FromDisplayName,
        int TimeoutSeconds,
        string? RowVersion);

    public sealed record SendTestEmailRequest(string RecipientEmail);
}
