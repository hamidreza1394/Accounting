using System.Net;
using System.Net.Mail;
using System.Text;
using Microsoft.Extensions.Options;

namespace Faranou.Vendor.Host.Authentication;

public interface IVendorEmailSender
{
	bool IsConfigured { get; }

	Task SendUsernameReminderAsync(
		string recipientEmail,
		string userName,
		CancellationToken cancellationToken = default);

	Task SendPasswordResetLinkAsync(
		string recipientEmail,
		Uri resetUri,
		DateTimeOffset expiresAtUtc,
		CancellationToken cancellationToken = default);

	Task SendEmailOtpAsync(
		string recipientEmail,
		string otpCode,
		DateTimeOffset expiresAtUtc,
		CancellationToken cancellationToken = default) => Task.CompletedTask;

	Task SendSecurityAlertAsync(
		string recipientEmail,
		string subject,
		string plainTextBody,
		CancellationToken cancellationToken = default) => Task.CompletedTask;
}

public sealed class VendorEmailOptions
{
	public bool Enabled { get; set; }

	public string? SmtpHost { get; set; }

	public int SmtpPort { get; set; } = 587;

	public bool UseTls { get; set; } = true;

	public string? UserName { get; set; }

	public string? Password { get; set; }

	public string? FromAddress { get; set; }

	public string FromDisplayName { get; set; } = "Faranou Vendor Control Plane";

	public bool HasValidConfiguration() =>
		Enabled &&
		!string.IsNullOrWhiteSpace(SmtpHost) &&
		SmtpPort is >= 1 and <= 65535 &&
		!string.IsNullOrWhiteSpace(FromAddress) &&
		!ContainsHeaderBreak(FromAddress) &&
		!ContainsHeaderBreak(FromDisplayName);

	private static bool ContainsHeaderBreak(string? value) =>
		value is not null && (value.Contains('\r', StringComparison.Ordinal) || value.Contains('\n', StringComparison.Ordinal));
}

public sealed class UnconfiguredVendorEmailSender : IVendorEmailSender
{
	public bool IsConfigured => false;

	public Task SendUsernameReminderAsync(
		string recipientEmail,
		string userName,
		CancellationToken cancellationToken = default) =>
		throw new InvalidOperationException("Vendor email delivery is not configured in this environment.");

	public Task SendPasswordResetLinkAsync(
		string recipientEmail,
		Uri resetUri,
		DateTimeOffset expiresAtUtc,
		CancellationToken cancellationToken = default) =>
		throw new InvalidOperationException("Vendor email delivery is not configured in this environment.");

	public Task SendEmailOtpAsync(
		string recipientEmail,
		string otpCode,
		DateTimeOffset expiresAtUtc,
		CancellationToken cancellationToken = default) =>
		throw new InvalidOperationException("Vendor email delivery is not configured in this environment.");

	public Task SendSecurityAlertAsync(
		string recipientEmail,
		string subject,
		string plainTextBody,
		CancellationToken cancellationToken = default) =>
		throw new InvalidOperationException("Vendor email delivery is not configured in this environment.");
}

public sealed class SmtpVendorEmailSender(IOptions<VendorEmailOptions> options) : IVendorEmailSender
{
	private readonly VendorEmailOptions _options = options.Value;

	public bool IsConfigured => _options.HasValidConfiguration();

	public async Task SendUsernameReminderAsync(
		string recipientEmail,
		string userName,
		CancellationToken cancellationToken = default)
	{
		EnsureSafeRecipient(recipientEmail);
		var body = new StringBuilder()
			.AppendLine("درخواست یادآوری نام کاربری پنل مرکزی فرانو ثبت شد.")
			.AppendLine()
			.Append("نام کاربری فعال شما: ")
			.AppendLine(userName)
			.AppendLine()
			.AppendLine("اگر این درخواست از سوی شما نبوده است، هیچ تغییری در حساب شما ایجاد نشده و ورود همچنان نیازمند رمز عبور و عامل دوم (MFA) است.")
			.ToString();

		await SendAsync(
			recipientEmail,
			"یادآوری نام کاربری — پنل مرکزی فرانو",
			body,
			cancellationToken);
	}

	public async Task SendPasswordResetLinkAsync(
		string recipientEmail,
		Uri resetUri,
		DateTimeOffset expiresAtUtc,
		CancellationToken cancellationToken = default)
	{
		EnsureSafeRecipient(recipientEmail);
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

		await SendAsync(
			recipientEmail,
			"بازنشانی یک‌بارمصرف رمز عبور — پنل مرکزی فرانو",
			body,
			cancellationToken);
	}

	public async Task SendEmailOtpAsync(
		string recipientEmail,
		string otpCode,
		DateTimeOffset expiresAtUtc,
		CancellationToken cancellationToken = default)
	{
		EnsureSafeRecipient(recipientEmail);
		var body = new StringBuilder()
			.AppendLine("درخواست کد یک‌بارمصرف بازیابی حساب مدیر مرکزی فرانو ثبت شد.")
			.AppendLine()
			.Append("کد تأیید یک‌بارمصرف شما (معتبر به مدت ۱۰ دقیقه): ")
			.AppendLine(otpCode)
			.Append("زمان انقضا (UTC): ")
			.AppendLine(expiresAtUtc.ToString("O"))
			.AppendLine()
			.AppendLine("توجه امنیتی: این کد پس از اولین استفاده باطل می‌شود و هرگز احراز هویت دومرحله‌ای (MFA) حساب شما را غیرفعال نمی‌کند.")
			.AppendLine("اگر این درخواست از سوی شما نبوده است، این پیام را نادیده بگیرید و نشست‌های فعال خود را بررسی کنید.")
			.ToString();

		await SendAsync(
			recipientEmail,
			"کد یک‌بارمصرف بازیابی امنیتی — پنل مرکزی فرانو",
			body,
			cancellationToken);
	}

	public async Task SendSecurityAlertAsync(
		string recipientEmail,
		string subject,
		string plainTextBody,
		CancellationToken cancellationToken = default)
	{
		EnsureSafeRecipient(recipientEmail);
		if (string.IsNullOrWhiteSpace(subject) || subject.Contains('\r') || subject.Contains('\n'))
		{
			throw new ArgumentException("Invalid alert subject.", nameof(subject));
		}

		await SendAsync(recipientEmail, subject, plainTextBody, cancellationToken);
	}

	private async Task SendAsync(
		string recipientEmail,
		string subject,
		string plainTextBody,
		CancellationToken cancellationToken)
	{
		if (!IsConfigured)
		{
			throw new InvalidOperationException("Vendor email delivery is not configured.");
		}

		using var message = new MailMessage
		{
			From = new MailAddress(_options.FromAddress!, _options.FromDisplayName, Encoding.UTF8),
			Subject = subject,
			SubjectEncoding = Encoding.UTF8,
			Body = plainTextBody,
			BodyEncoding = Encoding.UTF8,
			IsBodyHtml = false
		};
		message.To.Add(new MailAddress(recipientEmail));

		using var client = new SmtpClient(_options.SmtpHost!, _options.SmtpPort)
		{
			EnableSsl = _options.UseTls,
			DeliveryMethod = SmtpDeliveryMethod.Network
		};

		if (!string.IsNullOrWhiteSpace(_options.UserName))
		{
			client.Credentials = new NetworkCredential(_options.UserName, _options.Password ?? string.Empty);
		}

		await client.SendMailAsync(message, cancellationToken);
	}

	private static void EnsureSafeRecipient(string recipientEmail)
	{
		if (string.IsNullOrWhiteSpace(recipientEmail) ||
			recipientEmail.Contains('\r', StringComparison.Ordinal) ||
			recipientEmail.Contains('\n', StringComparison.Ordinal))
		{
			throw new ArgumentException("Invalid recipient email format.", nameof(recipientEmail));
		}
	}
}
