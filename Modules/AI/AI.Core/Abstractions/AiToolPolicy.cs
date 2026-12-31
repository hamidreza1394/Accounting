namespace Faranou.Modules.AI.Core.Abstractions;

/// <summary>Server-declared data scope required by a tool.</summary>
[Flags]
public enum AiToolScope
{
	None = 0,
	Tenant = 1,
	Company = 2,
	FiscalPeriod = 4,
	Record = 8,
	All = Tenant | Company | FiscalPeriod | Record,
}

/// <summary>Effect class of a tool. Phase 1 executes only Read tools.</summary>
public enum AiToolSideEffect
{
	Read = 0,
	Draft = 1,
	Write = 2,
	External = 3,
}

/// <summary>Risk classes from the approved AI architecture. R4 is never executable through AI.</summary>
public enum AiToolRiskClass
{
	R0 = 0,
	R1 = 1,
	R2 = 2,
	R3 = 3,
	R4 = 4,
}

/// <summary>Confirmation policy declared by the host; registration does not grant permission.</summary>
public enum AiToolConfirmationPolicy
{
	None = 0,
	ExplicitConfirmation = 1,
	ExistingApprovalFlow = 2,
}
