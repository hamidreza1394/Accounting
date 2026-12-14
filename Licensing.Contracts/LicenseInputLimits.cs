namespace Faranou.Licensing.Contracts;

/// <summary>Hard limits for untrusted license inputs (DoS and parse-cost control).</summary>
public static class LicenseInputLimits
{
	public const int MaxPayloadJsonChars = 32_768;
	public const int MaxSignatureBase64Chars = 512;
	public const int MaxKidChars = 64;
	public const int MaxAlgorithmChars = 64;
	public const int MaxPublicKeyBytes = 256;
	public const int MaxSubsystemCount = 64;
	public const int MaxSubsystemCodeChars = 64;
	public const int MaxIdChars = 128;
	public const int MaxCodeChars = 64;
	public const int MaxCompanyEntitlementCount = 128;
	public const int MaxFeaturesPerCompany = 64;
	public const int MaxSubjectCount = 128;
	public const int MaxScopeEntitlementCount = 128;
	public const int MaxModuleTermsPerSubject = MaxSubsystemCount;
	public const int MaxFeaturesPerSubject = MaxFeaturesPerCompany;
	public const int MaxUsersPerCompany = 1_000_000;
	public const int MaxConcurrentSessions = 1_000_000;
	public const int MaxFeatureCount = 1_000_000;
	public const int MaxFeatureEnumValueChars = 64;
}
