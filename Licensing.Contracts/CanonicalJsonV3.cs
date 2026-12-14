using System.Buffers;
using System.Text;
using System.Text.Json;

namespace Faranou.Licensing.Contracts;

/// <summary>
/// Serializer and strict parser of payload v3, separate from the v1/v2 DTO path so those bytes cannot change.
/// The parser is JsonElement based so "property absent" stays distinguishable from an explicit null.
/// Property order (canonical): formatVersion, licenseId, installationId, productCode, licenseKind,
/// deploymentModel, issuedAtUtc, notBeforeUtc, expiresAtUtc, supportUntilUtc, updatesUntilUtc, graceDays,
/// sequence, maxConcurrentSessions (optional, D-133 structure only), limits, subjects, companyEntitlements,
/// scopeEntitlements (optional; omitted when absent so existing v3 bytes do not change). Null members are omitted except explicit
/// <see cref="LicenseOptionalDate.Null"/> values of module terms. Unknown and duplicate members are rejected.
/// </summary>
internal static class CanonicalJsonV3
{
	private static readonly JsonWriterOptions WriterOptions = new()
	{
		Indented = false,
		Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
	};

	private const string JsonInvalid = "payload_json_invalid";

	public static string Serialize(LicensePayload payload)
	{
		var buffer = new ArrayBufferWriter<byte>();
		using (var w = new Utf8JsonWriter(buffer, WriterOptions))
		{
			w.WriteStartObject();
			w.WriteNumber("formatVersion", payload.FormatVersion);
			w.WriteString("licenseId", payload.LicenseId);
			w.WriteString("installationId", payload.InstallationId);
			w.WriteString("productCode", payload.ProductCode);
			w.WriteString("licenseKind", payload.LicenseKind);
			if (payload.DeploymentModel is not null)
			{
				w.WriteString("deploymentModel", payload.DeploymentModel);
			}

			w.WriteString("issuedAtUtc", Format(payload.IssuedAtUtc));
			WriteDate(w, "notBeforeUtc", payload.NotBeforeUtc);
			WriteDate(w, "expiresAtUtc", payload.ExpiresAtUtc);
			WriteDate(w, "supportUntilUtc", payload.SupportUntilUtc);
			WriteDate(w, "updatesUntilUtc", payload.UpdatesUntilUtc);
			w.WriteNumber("graceDays", payload.GraceDays);
			w.WriteNumber("sequence", payload.Sequence);
			if (payload.MaxConcurrentSessions is { } maxConcurrentSessions)
			{
				w.WriteNumber("maxConcurrentSessions", maxConcurrentSessions);
			}

			w.WriteStartObject("limits");
			if (payload.Limits.MaxCompanies is { } maxCompanies)
			{
				w.WriteNumber("maxCompanies", maxCompanies);
			}

			WriteSorted(w, "subsystems", payload.Limits.Subsystems ?? Array.Empty<string>());
			w.WriteEndObject();

			if (payload.Subjects is not null)
			{
				w.WriteStartArray("subjects");
				foreach (var subject in payload.Subjects.OrderBy(s => s?.SubjectReference, StringComparer.Ordinal))
				{
					WriteSubject(w, subject);
				}

				w.WriteEndArray();
			}

			if (payload.CompanyEntitlements is not null)
			{
				w.WriteStartArray("companyEntitlements");
				foreach (var company in payload.CompanyEntitlements.OrderBy(c => c?.CompanyReference, StringComparer.Ordinal))
				{
					WriteCompany(w, company);
				}

				w.WriteEndArray();
			}

			if (payload.ScopeEntitlements is not null)
			{
				w.WriteStartArray("scopeEntitlements");
				foreach (var scope in payload.ScopeEntitlements.OrderBy(s => s?.ScopeReference, StringComparer.Ordinal))
				{
					WriteScope(w, scope);
				}

				w.WriteEndArray();
			}

			w.WriteEndObject();
		}

		return Encoding.UTF8.GetString(buffer.WrittenSpan);
	}

	private static void WriteSubject(Utf8JsonWriter w, LicenseSubjectEntitlement? subject)
	{
		if (subject is null)
		{
			w.WriteNullValue();
			return;
		}

		w.WriteStartObject();
		WriteString(w, "subjectReference", subject.SubjectReference);
		WriteString(w, "subjectKind", subject.SubjectKind);
		if (subject.Modules is not null)
		{
			WriteSorted(w, "modules", subject.Modules);
		}

		if (subject.ModuleTerms is not null)
		{
			w.WriteStartArray("moduleTerms");
			foreach (var term in subject.ModuleTerms.OrderBy(t => t?.Code, StringComparer.Ordinal))
			{
				if (term is null)
				{
					w.WriteNullValue();
					continue;
				}

				w.WriteStartObject();
				WriteString(w, "code", term.Code);
				WriteOptionalDate(w, "accessUntilUtc", term.AccessUntil);
				WriteOptionalDate(w, "supportUntilUtc", term.SupportUntil);
				WriteOptionalDate(w, "updatesUntilUtc", term.UpdatesUntil);
				w.WriteEndObject();
			}
			w.WriteEndArray();
		}
		WriteFeatures(w, subject.Features);
		w.WriteEndObject();
	}

	private static void WriteCompany(Utf8JsonWriter w, CompanyLicenseEntitlement? company)
	{
		if (company is null)
		{
			w.WriteNullValue();
			return;
		}

		w.WriteStartObject();
		WriteString(w, "companyReference", company.CompanyReference);
		WriteString(w, "subjectReference", company.SubjectReference);
		if (company.Modules is not null)
		{
			WriteSorted(w, "modules", company.Modules);
		}

		w.WriteNumber("maxUsers", company.MaxUsers);
		WriteFeatures(w, company.Features);
		w.WriteEndObject();
	}

	private static void WriteScope(Utf8JsonWriter w, ScopeLicenseEntitlement? scope)
	{
		if (scope is null)
		{
			w.WriteNullValue();
			return;
		}

		w.WriteStartObject();
		WriteString(w, "scopeReference", scope.ScopeReference);
		WriteString(w, "subjectReference", scope.SubjectReference);
		WriteString(w, "scopeKind", scope.ScopeKind);
		if (scope.Modules is not null)
		{
			WriteSorted(w, "modules", scope.Modules);
		}

		w.WriteNumber("maxUsers", scope.MaxUsers);
		WriteFeatures(w, scope.Features);
		w.WriteEndObject();
	}

	private static void WriteFeatures(Utf8JsonWriter w, IReadOnlyList<LicenseFeatureEntitlement?>? features)
	{
		if (features is null)
		{
			return;
		}

		w.WriteStartArray("features");
		foreach (var feature in features.OrderBy(f => f?.Code, StringComparer.Ordinal))
		{
			if (feature is null)
			{
				w.WriteNullValue();
				continue;
			}

			w.WriteStartObject();
			WriteString(w, "code", feature.Code);
			WriteString(w, "type", feature.Type);
			if (feature.Enabled is { } enabled)
			{
				w.WriteBoolean("enabled", enabled);
			}

			if (feature.MaxCount is { } maxCount)
			{
				w.WriteNumber("maxCount", maxCount);
			}

			WriteString(w, "enumValue", feature.EnumValue);
			w.WriteEndObject();
		}
		w.WriteEndArray();
	}

	private static void WriteSorted(Utf8JsonWriter w, string name, IEnumerable<string> values)
	{
		w.WriteStartArray(name);
		foreach (var value in values.OrderBy(v => v, StringComparer.Ordinal))
		{
			if (value is null)
			{
				w.WriteNullValue();
			}
			else
			{
				w.WriteStringValue(value);
			}
		}
		w.WriteEndArray();
	}

	private static void WriteString(Utf8JsonWriter w, string name, string? value)
	{
		if (value is not null)
		{
			w.WriteString(name, value);
		}
	}

	private static void WriteDate(Utf8JsonWriter w, string name, DateTimeOffset? value)
	{
		if (value is { } v)
		{
			w.WriteString(name, Format(v));
		}
	}

	private static void WriteOptionalDate(Utf8JsonWriter w, string name, LicenseOptionalDate value)
	{
		if (!value.IsPresent)
		{
			return;
		}

		if (value.Value is { } v)
		{
			w.WriteString(name, Format(v));
		}
		else
		{
			w.WriteNull(name);
		}
	}

	private static string Format(DateTimeOffset value) => value.ToUniversalTime().ToString("O");

	public static bool TryParse(JsonElement root, out LicensePayload? payload, out string? errorCode)
	{
		payload = null;
		errorCode = null;
		try
		{
			payload = ParseRoot(root);
			return true;
		}
		catch (V3ParseException ex)
		{
			errorCode = ex.ErrorCode;
			return false;
		}
		catch (Exception ex) when (ex is InvalidOperationException or FormatException)
		{
			// Malformed content (e.g. a lone surrogate) must be a controlled rejection, never an exception from a Try method.
			errorCode = JsonInvalid;
			return false;
		}
	}

	private static LicensePayload ParseRoot(JsonElement root)
	{
		var m = Members(root,
			"formatVersion", "licenseId", "installationId", "productCode", "licenseKind", "deploymentModel",
			"issuedAtUtc", "notBeforeUtc", "expiresAtUtc", "supportUntilUtc", "updatesUntilUtc",
			"graceDays", "sequence", "maxConcurrentSessions", "limits", "subjects", "companyEntitlements", "scopeEntitlements");

		var issued = ReadDate(m, "issuedAtUtc", "issued_at_invalid");
		var limits = ReadLimits(m);

		return new LicensePayload(
			LicensePayload.SubjectEntitlementFormatVersion,
			ReadString(m, "licenseId") ?? "",
			ReadString(m, "installationId") ?? "",
			ReadString(m, "productCode") ?? "",
			ReadString(m, "licenseKind") ?? "",
			issued ?? throw new V3ParseException("issued_at_invalid"),
			ReadDate(m, "notBeforeUtc", "not_before_invalid"),
			ReadDate(m, "expiresAtUtc", "expires_at_invalid"),
			ReadInt(m, "graceDays"),
			ReadInt(m, "sequence"),
			limits)
		{
			DeploymentModel = ReadString(m, "deploymentModel"),
			MaxConcurrentSessions = ReadOptionalInt(m, "maxConcurrentSessions"),
			SupportUntilUtc = ReadDate(m, "supportUntilUtc", "support_until_invalid"),
			UpdatesUntilUtc = ReadDate(m, "updatesUntilUtc", "updates_until_invalid"),
			Subjects = ReadArray(m, "subjects", ReadSubject),
			CompanyEntitlements = ReadArray(m, "companyEntitlements", ReadCompany),
			ScopeEntitlements = ReadArray(m, "scopeEntitlements", ReadScope)
		};
	}

	private static LicenseLimits ReadLimits(Dictionary<string, JsonElement> root)
	{
		if (!root.TryGetValue("limits", out var element) || element.ValueKind == JsonValueKind.Null)
		{
			return new LicenseLimits(null, Array.Empty<string>());
		}

		var m = Members(element, "maxCompanies", "subsystems");
		int? maxCompanies = null;
		if (m.TryGetValue("maxCompanies", out var max) && max.ValueKind != JsonValueKind.Null)
		{
			if (max.ValueKind != JsonValueKind.Number || !max.TryGetInt32(out var value))
			{
				throw new V3ParseException(JsonInvalid);
			}

			maxCompanies = value;
		}

		return new LicenseLimits(maxCompanies, ReadStringArray(m, "subsystems") ?? Array.Empty<string>());
	}

	private static LicenseSubjectEntitlement ReadSubject(JsonElement element)
	{
		var m = Members(element, "subjectReference", "subjectKind", "modules", "moduleTerms", "features");
		return new LicenseSubjectEntitlement(
			ReadString(m, "subjectReference"),
			ReadString(m, "subjectKind"),
			ReadStringArray(m, "modules"),
			ReadArray(m, "moduleTerms", ReadModuleTerm),
			ReadArray(m, "features", ReadFeature));
	}

	private static LicenseModuleTerm ReadModuleTerm(JsonElement element)
	{
		var m = Members(element, "code", "accessUntilUtc", "supportUntilUtc", "updatesUntilUtc");
		return new LicenseModuleTerm(ReadString(m, "code"))
		{
			AccessUntil = ReadOptionalDate(m, "accessUntilUtc"),
			SupportUntil = ReadOptionalDate(m, "supportUntilUtc"),
			UpdatesUntil = ReadOptionalDate(m, "updatesUntilUtc")
		};
	}

	private static CompanyLicenseEntitlement ReadCompany(JsonElement element)
	{
		var m = Members(element, "companyReference", "subjectReference", "modules", "maxUsers", "features");
		return new CompanyLicenseEntitlement(
			ReadString(m, "companyReference"),
			ReadStringArray(m, "modules"),
			ReadInt(m, "maxUsers"),
			ReadArray(m, "features", ReadFeature))
		{
			SubjectReference = ReadString(m, "subjectReference")
		};
	}

	private static ScopeLicenseEntitlement ReadScope(JsonElement element)
	{
		var m = Members(element, "scopeReference", "subjectReference", "scopeKind", "modules", "maxUsers", "features");
		return new ScopeLicenseEntitlement(
			ReadString(m, "scopeReference"),
			ReadString(m, "subjectReference"),
			ReadString(m, "scopeKind"),
			ReadStringArray(m, "modules"),
			ReadInt(m, "maxUsers"),
			ReadArray(m, "features", ReadFeature));
	}

	private static LicenseFeatureEntitlement ReadFeature(JsonElement element)
	{
		var m = Members(element, "code", "type", "enabled", "maxCount", "enumValue");
		bool? enabled = null;
		if (m.TryGetValue("enabled", out var enabledElement) && enabledElement.ValueKind != JsonValueKind.Null)
		{
			if (enabledElement.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
			{
				throw new V3ParseException(JsonInvalid);
			}

			enabled = enabledElement.GetBoolean();
		}

		int? maxCount = null;
		if (m.TryGetValue("maxCount", out var countElement) && countElement.ValueKind != JsonValueKind.Null)
		{
			if (countElement.ValueKind != JsonValueKind.Number || !countElement.TryGetInt32(out var count))
			{
				throw new V3ParseException(JsonInvalid);
			}

			maxCount = count;
		}

		return new LicenseFeatureEntitlement(
			ReadString(m, "code"), ReadString(m, "type"), enabled, maxCount, ReadString(m, "enumValue"));
	}

	/// <summary>Reads an object whose members must be unique and within <paramref name="allowed"/>.</summary>
	private static Dictionary<string, JsonElement> Members(JsonElement element, params string[] allowed)
	{
		if (element.ValueKind != JsonValueKind.Object)
		{
			throw new V3ParseException(JsonInvalid);
		}

		var members = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
		foreach (var property in element.EnumerateObject())
		{
			if (Array.IndexOf(allowed, property.Name) < 0 || !members.TryAdd(property.Name, property.Value))
			{
				throw new V3ParseException(JsonInvalid);
			}
		}
		return members;
	}

	private static T?[]? ReadArray<T>(Dictionary<string, JsonElement> m, string name, Func<JsonElement, T> read)
		where T : class
	{
		if (!m.TryGetValue(name, out var element) || element.ValueKind == JsonValueKind.Null)
		{
			return null;
		}

		if (element.ValueKind != JsonValueKind.Array)
		{
			throw new V3ParseException(JsonInvalid);
		}

		var result = new List<T?>();
		foreach (var item in element.EnumerateArray())
		{
			result.Add(item.ValueKind == JsonValueKind.Null ? null : read(item));
		}

		return result.ToArray();
	}

	private static string[]? ReadStringArray(Dictionary<string, JsonElement> m, string name)
	{
		if (!m.TryGetValue(name, out var element) || element.ValueKind == JsonValueKind.Null)
		{
			return null;
		}

		if (element.ValueKind != JsonValueKind.Array)
		{
			throw new V3ParseException(JsonInvalid);
		}

		var result = new List<string>();
		foreach (var item in element.EnumerateArray())
		{
			if (item.ValueKind != JsonValueKind.String)
			{
				throw new V3ParseException(JsonInvalid);
			}

			result.Add(item.GetString()!);
		}
		return result.ToArray();
	}

	private static string? ReadString(Dictionary<string, JsonElement> m, string name)
	{
		if (!m.TryGetValue(name, out var element) || element.ValueKind == JsonValueKind.Null)
		{
			return null;
		}

		if (element.ValueKind != JsonValueKind.String)
		{
			throw new V3ParseException(JsonInvalid);
		}

		return element.GetString();
	}

	private static int ReadInt(Dictionary<string, JsonElement> m, string name)
	{
		if (!m.TryGetValue(name, out var element))
		{
			return 0;
		}

		if (element.ValueKind != JsonValueKind.Number || !element.TryGetInt32(out var value))
		{
			throw new V3ParseException(JsonInvalid);
		}

		return value;
	}

	/// <summary>Absent and explicit null both mean "not present"; the canonical-form check rejects an explicit null.</summary>
	private static int? ReadOptionalInt(Dictionary<string, JsonElement> m, string name)
	{
		if (!m.TryGetValue(name, out var element) || element.ValueKind == JsonValueKind.Null)
		{
			return null;
		}

		if (element.ValueKind != JsonValueKind.Number || !element.TryGetInt32(out var value))
		{
			throw new V3ParseException(JsonInvalid);
		}

		return value;
	}

	private static DateTimeOffset? ReadDate(Dictionary<string, JsonElement> m, string name, string errorCode)
	{
		if (!m.TryGetValue(name, out var element) || element.ValueKind == JsonValueKind.Null)
		{
			return null;
		}

		if (element.ValueKind != JsonValueKind.String || !CanonicalJson.TryParseO(element.GetString(), out var value))
		{
			throw new V3ParseException(errorCode);
		}

		return value;
	}

	private static LicenseOptionalDate ReadOptionalDate(Dictionary<string, JsonElement> m, string name)
	{
		if (!m.TryGetValue(name, out var element))
		{
			return LicenseOptionalDate.Absent;
		}

		if (element.ValueKind == JsonValueKind.Null)
		{
			return LicenseOptionalDate.Null;
		}

		return LicenseOptionalDate.At(ReadDate(m, name, "module_term_date_invalid")!.Value);
	}

	private sealed class V3ParseException(string errorCode) : Exception(errorCode)
	{
		public string ErrorCode { get; } = errorCode;
	}
}
