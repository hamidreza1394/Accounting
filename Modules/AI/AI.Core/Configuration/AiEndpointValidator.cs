using System.Net;
using System.Net.Sockets;

namespace Faranou.Modules.AI.Core.Configuration;

/// <summary>
/// URI policy shared by provider and external-API options. It performs no DNS or network I/O.
/// External connections additionally reject local/private literal destinations and require HTTPS.
/// A future HTTP adapter must repeat DNS and redirect checks immediately before every request.
/// </summary>
public static class AiEndpointValidator
{
	public static bool TryValidateProviderEndpoint(
		string? value,
		bool requireHttps,
		out string? error)
	{
		error = null;
		if (!TryCreateHttpUri(value, out var uri, out error))
		{
			return false;
		}

		if (requireHttps && !uri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) && !uri.IsLoopback)
		{
			error = "Remote provider endpoints must use HTTPS; loopback development endpoints are the only exception.";
			return false;
		}

		return true;
	}

	public static bool TryValidateExternalEndpoint(string? value, out string? error)
	{
		error = null;
		if (!TryCreateHttpUri(value, out var uri, out error))
		{
			return false;
		}

		if (!uri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
		{
			error = "External API endpoints must use HTTPS.";
			return false;
		}

		if (uri.IsLoopback || IsLocalHostName(uri.Host) || IsPrivateOrLocalAddress(uri.Host))
		{
			error = "External API endpoints must not target loopback, private or link-local networks.";
			return false;
		}

		return true;
	}

	private static bool TryCreateHttpUri(string? value, out Uri uri, out string? error)
	{
		uri = null!;
		error = null;
		if (string.IsNullOrWhiteSpace(value) ||
			!Uri.TryCreate(value, UriKind.Absolute, out uri) || uri is null)
		{
			error = "The endpoint must be an absolute HTTP or HTTPS URL.";
			return false;
		}

		if (!uri.Scheme.Equals(Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) &&
			!uri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
		{
			error = "The endpoint must use the HTTP or HTTPS scheme.";
			uri = null!;
			return false;
		}

		if (string.IsNullOrWhiteSpace(uri.Host) || !string.IsNullOrEmpty(uri.UserInfo) ||
			!string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.Fragment))
		{
			error = "The endpoint must not contain credentials, a query or a fragment.";
			uri = null!;
			return false;
		}

		return true;
	}

	private static bool IsLocalHostName(string host)
	{
		var normalized = host.TrimEnd('.').ToLowerInvariant();
		return normalized == "localhost" || normalized.EndsWith(".localhost", StringComparison.Ordinal) ||
			normalized == "metadata.google.internal" || normalized.EndsWith(".internal", StringComparison.Ordinal) ||
			normalized.EndsWith(".local", StringComparison.Ordinal) || normalized.EndsWith(".lan", StringComparison.Ordinal) ||
			normalized.EndsWith(".home.arpa", StringComparison.Ordinal) || normalized.EndsWith(".corp", StringComparison.Ordinal);
	}

	private static bool IsPrivateOrLocalAddress(string host)
	{
		var literal = host.Trim('[', ']');
		if (!IPAddress.TryParse(literal, out var address))
		{
			// DNS names are checked again by the future adapter after resolution and on every redirect.
			return false;
		}

		if (IPAddress.IsLoopback(address) || address.Equals(IPAddress.Any) || address.Equals(IPAddress.IPv6Any))
		{
			return true;
		}

		var bytes = address.GetAddressBytes();
		if (address.AddressFamily == AddressFamily.InterNetwork)
		{
			return IsPrivateIPv4(bytes, 0);
		}

		if (address.AddressFamily != AddressFamily.InterNetworkV6)
		{
			return true;
		}

		if (address.IsIPv6LinkLocal || address.IsIPv6SiteLocal || address.IsIPv6Multicast ||
			(bytes[0] & 0xfe) == 0xfc || (bytes[0] == 0xfe && (bytes[1] & 0xc0) == 0x80))
		{
			return true;
		}

		// IPv4-mapped and deprecated IPv4-compatible addresses must not bypass IPv4 checks.
		if (bytes.Take(10).All(b => b == 0) && bytes[10] == 0xff && bytes[11] == 0xff)
		{
			return IsPrivateIPv4(bytes, 12);
		}
		if (bytes.Take(12).All(b => b == 0))
		{
			return true;
		}

		return false;
	}

	private static bool IsPrivateIPv4(IReadOnlyList<byte> bytes, int offset)
	{
		var a = bytes[offset];
		var b = bytes[offset + 1];
		var c = bytes[offset + 2];
		return a == 0 || a == 10 || a == 127 || a >= 224 ||
			(a == 100 && b >= 64 && b <= 127) ||
			(a == 169 && b == 254) ||
			(a == 172 && b >= 16 && b <= 31) ||
			(a == 192 && b == 168) ||
			(a == 192 && b == 0 && c == 0) ||
			(a == 198 && (b == 18 || b == 19));
	}
}
