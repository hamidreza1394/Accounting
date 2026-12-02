using Faranou.Vendor.Host.Authentication;

namespace Faranou.Vendor.Host.Authorization;

/// <summary>Raw (untrusted) customer profile input shared by create and update (D-127).</summary>
public sealed record VendorCustomerProfileInput(
    string? CustomerType,
    string? NationalId,
    string? RegistrationNumber,
    string? EconomicCode,
    string? NationalCode,
    string? ContactName,
    string? ContactTitle,
    string? Phone,
    string? Mobile,
    string? Email,
    string? FinanceEmail,
    string? SupportEmail,
    string? Country,
    string? Province,
    string? City,
    string? Address,
    string? PostalCode,
    string? SitePhone,
    string? Notes,
    string? ReferralSource);

/// <summary>Normalized profile: trimmed, ASCII digits for identifiers, empty values as NULL.</summary>
public sealed record VendorCustomerProfile(
    string? CustomerType,
    string? NationalId,
    string? RegistrationNumber,
    string? EconomicCode,
    string? NationalCode,
    string? ContactName,
    string? ContactTitle,
    string? Phone,
    string? Mobile,
    string? Email,
    string? FinanceEmail,
    string? SupportEmail,
    string? Country,
    string? Province,
    string? City,
    string? Address,
    string? PostalCode,
    string? SitePhone,
    string? Notes,
    string? ReferralSource);

/// <summary>
/// Validation error without the submitted value. Identifier values (national id/code) are personal
/// data and must never appear in errors, logs or audit metadata (D-127 privacy clause).
/// </summary>
public sealed record VendorProfileValidationError(string Field, string Reason);

/// <summary>Pure normalization/validation rules for the Vendor customer profile (D-127).</summary>
public static class VendorCustomerProfileRules
{
    public const string Individual = "Individual";
    public const string Legal = "Legal";

    public const string ReasonRequired = "required";
    public const string ReasonInvalid = "invalid";
    public const string ReasonTooLong = "too_long";
    public const string ReasonChecksum = "checksum";
    public const string ReasonTypeMismatch = "customer_type_mismatch";

    public const string CompletenessBasic = "Basic";
    public const string CompletenessIncomplete = "Incomplete";
    public const string CompletenessComplete = "Complete";

    public static bool IsSupportedCustomerType(string? value) => value is Individual or Legal;

    /// <summary>Maps Persian (U+06F0..U+06F9) and Arabic-Indic (U+0660..U+0669) digits to ASCII.</summary>
    public static string NormalizeDigits(string value)
    {
        Span<char> buffer = value.Length <= 256 ? stackalloc char[value.Length] : new char[value.Length];
        for (var index = 0; index < value.Length; index++)
        {
            var ch = value[index];
            buffer[index] = ch switch
            {
                >= '۰' and <= '۹' => (char)('0' + (ch - '۰')),
                >= '٠' and <= '٩' => (char)('0' + (ch - '٠')),
                _ => ch
            };
        }

        return new string(buffer);
    }

    /// <summary>Trim; whitespace-only and empty become NULL.</summary>
    public static string? Clean(string? value)
    {
        if (value is null) return null;
        var trimmed = value.Trim();
        return trimmed.Length == 0 ? null : trimmed;
    }

    /// <summary>Clean + digit normalization for numeric identifiers and phone numbers.</summary>
    public static string? CleanDigits(string? value)
    {
        var cleaned = Clean(value);
        return cleaned is null ? null : NormalizeDigits(cleaned);
    }

    /// <summary>Iranian 10-digit national code (کد ملی) with check digit; uniform digits are rejected.</summary>
    public static bool IsValidIranianNationalCode(string? value)
    {
        if (value is null || value.Length != 10 || !value.All(char.IsAsciiDigit)) return false;
        if (value.All(ch => ch == value[0])) return false;
        var sum = 0;
        for (var index = 0; index < 9; index++)
            sum += (value[index] - '0') * (10 - index);
        var remainder = sum % 11;
        var check = value[9] - '0';
        return remainder < 2 ? check == remainder : check == 11 - remainder;
    }

    private static bool IsDigits(string value, int minLength, int maxLength) =>
        value.Length >= minLength && value.Length <= maxLength && value.All(char.IsAsciiDigit);

    private static bool IsPhone(string value) =>
        value.Length <= 32 && value.Any(char.IsAsciiDigit) &&
        value.All(ch => char.IsAsciiDigit(ch) || ch is '+' or '-' or ' ' or '(' or ')');

    private static bool HasControlCharacters(string value, bool allowLineBreaks) =>
        value.Any(ch => char.IsControl(ch) && !(allowLineBreaks && ch is '\r' or '\n' or '\t'));

    /// <summary>
    /// Normalizes and validates a profile. <paramref name="effectiveCustomerType"/> is the type that will be
    /// stored (request value for create; request value or existing value for update). Type-conditional
    /// identifiers are rejected when they do not match the type; for a legacy row with unknown type
    /// (NULL) no type-specific identifier may be set until a type is chosen.
    /// </summary>
    public static bool TryNormalize(
        VendorCustomerProfileInput input,
        string? effectiveCustomerType,
        out VendorCustomerProfile? profile,
        out VendorProfileValidationError? error)
    {
        profile = null;
        error = null;

        if (effectiveCustomerType is not null && !IsSupportedCustomerType(effectiveCustomerType))
            return Fail("customerType", ReasonInvalid, out error);

        var nationalId = CleanDigits(input.NationalId);
        var registrationNumber = CleanDigits(input.RegistrationNumber);
        var economicCode = CleanDigits(input.EconomicCode);
        var nationalCode = CleanDigits(input.NationalCode);
        var phone = CleanDigits(input.Phone);
        var mobile = CleanDigits(input.Mobile);
        var sitePhone = CleanDigits(input.SitePhone);
        var postalCode = CleanDigits(input.PostalCode);
        var contactName = Clean(input.ContactName);
        var contactTitle = Clean(input.ContactTitle);
        var email = Clean(input.Email);
        var financeEmail = Clean(input.FinanceEmail);
        var supportEmail = Clean(input.SupportEmail);
        var country = Clean(input.Country);
        var province = Clean(input.Province);
        var city = Clean(input.City);
        var address = Clean(input.Address);
        var notes = Clean(input.Notes);
        var referralSource = Clean(input.ReferralSource);

        var isLegal = effectiveCustomerType == Legal;
        var isIndividual = effectiveCustomerType == Individual;

        if (nationalId is not null)
        {
            if (!isLegal) return Fail("nationalId", ReasonTypeMismatch, out error);
            if (!IsDigits(nationalId, 11, 11)) return Fail("nationalId", ReasonInvalid, out error);
        }
        if (registrationNumber is not null)
        {
            if (!isLegal) return Fail("registrationNumber", ReasonTypeMismatch, out error);
            if (registrationNumber.Length > 32) return Fail("registrationNumber", ReasonTooLong, out error);
            if (HasControlCharacters(registrationNumber, false)) return Fail("registrationNumber", ReasonInvalid, out error);
        }
        if (economicCode is not null)
        {
            if (!isLegal) return Fail("economicCode", ReasonTypeMismatch, out error);
            if (!IsDigits(economicCode, 1, 16)) return Fail("economicCode", ReasonInvalid, out error);
        }
        if (nationalCode is not null)
        {
            if (!isIndividual) return Fail("nationalCode", ReasonTypeMismatch, out error);
            if (!IsDigits(nationalCode, 10, 10)) return Fail("nationalCode", ReasonInvalid, out error);
            if (!IsValidIranianNationalCode(nationalCode)) return Fail("nationalCode", ReasonChecksum, out error);
        }
        if (postalCode is not null && !IsDigits(postalCode, 10, 10))
            return Fail("postalCode", ReasonInvalid, out error);

        foreach (var (field, value) in new[] { ("phone", phone), ("mobile", mobile), ("sitePhone", sitePhone) })
        {
            if (value is not null && !IsPhone(value)) return Fail(field, ReasonInvalid, out error);
        }

        foreach (var (field, value) in new[] { ("email", email), ("financeEmail", financeEmail), ("supportEmail", supportEmail) })
        {
            if (value is null) continue;
            if (value.Length > 254) return Fail(field, ReasonTooLong, out error);
            if (!VendorSecurityCredentialsPolicy.IsValidEmail(value)) return Fail(field, ReasonInvalid, out error);
        }

        foreach (var (field, value, max, multiline) in new[]
        {
            ("contactName", contactName, 200, false),
            ("contactTitle", contactTitle, 100, false),
            ("country", country, 64, false),
            ("province", province, 64, false),
            ("city", city, 64, false),
            ("address", address, 500, true),
            ("notes", notes, 2000, true),
            ("referralSource", referralSource, 100, false)
        })
        {
            if (value is null) continue;
            if (value.Length > max) return Fail(field, ReasonTooLong, out error);
            if (HasControlCharacters(value, multiline)) return Fail(field, ReasonInvalid, out error);
        }

        profile = new VendorCustomerProfile(effectiveCustomerType, nationalId, registrationNumber, economicCode,
            nationalCode, contactName, contactTitle, phone, mobile, email, financeEmail, supportEmail, country,
            province, city, address, postalCode, sitePhone, notes, referralSource);
        return true;
    }

    private static bool Fail(string field, string reason, out VendorProfileValidationError? error)
    {
        error = new VendorProfileValidationError(field, reason);
        return false;
    }

    /// <summary>Facts used for profile completeness; values themselves are not needed.</summary>
    public sealed record CompletenessFacts(
        string? CustomerType,
        bool HasNationalId,
        bool HasEconomicCode,
        bool HasNationalCode,
        bool HasContactName,
        bool HasPhoneOrMobile,
        bool HasEmail,
        bool HasProvince,
        bool HasCity,
        bool HasAddress,
        bool HasPostalCode);

    public sealed record CompletenessResult(string Completeness, IReadOnlyList<string> MissingFields);

    /// <summary>
    /// Type-based checklist (contract §3). Legal: nationalId, economicCode + contact/address fields.
    /// Individual: nationalCode + the same contact/address fields. Unknown (legacy NULL) type reports
    /// <c>customerType</c> as missing so the profile can never be Complete without a type.
    /// </summary>
    public static CompletenessResult EvaluateCompleteness(CompletenessFacts facts)
    {
        var checklist = new List<(string Field, bool Present)>();
        switch (facts.CustomerType)
        {
            case Legal:
                checklist.Add(("nationalId", facts.HasNationalId));
                checklist.Add(("economicCode", facts.HasEconomicCode));
                break;
            case Individual:
                checklist.Add(("nationalCode", facts.HasNationalCode));
                break;
            default:
                checklist.Add(("customerType", false));
                break;
        }

        checklist.Add(("contactName", facts.HasContactName));
        checklist.Add(("phoneOrMobile", facts.HasPhoneOrMobile));
        checklist.Add(("email", facts.HasEmail));
        checklist.Add(("province", facts.HasProvince));
        checklist.Add(("city", facts.HasCity));
        checklist.Add(("address", facts.HasAddress));
        checklist.Add(("postalCode", facts.HasPostalCode));

        var missing = checklist.Where(item => !item.Present).Select(item => item.Field).ToArray();
        var completeness = missing.Length == 0
            ? CompletenessComplete
            : missing.Length == checklist.Count ? CompletenessBasic : CompletenessIncomplete;
        return new CompletenessResult(completeness, missing);
    }
}
