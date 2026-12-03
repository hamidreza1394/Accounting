namespace Faranou.Licensing.Contracts;

/// <summary>
/// Independent lifecycle states of one Vendor↔Customer message. Issuing or downloading a file is
/// never equivalent to delivery, import, apply, or acknowledgement.
/// </summary>
public enum VendorMessageDeliveryState
{
	Created = 0,
	Issued = 1,
	Delivered = 2,
	Imported = 3,
	Validated = 4,
	Applied = 5,
	Acknowledged = 6,
	Rejected = 7,
	Expired = 8,
	Superseded = 9
}

/// <summary>Allowed transitions of <see cref="VendorMessageDeliveryState"/> (fail-closed).</summary>
public static class VendorMessageDeliveryStates
{
	public static bool IsTerminal(VendorMessageDeliveryState state) =>
		state is VendorMessageDeliveryState.Acknowledged
			or VendorMessageDeliveryState.Rejected
			or VendorMessageDeliveryState.Expired
			or VendorMessageDeliveryState.Superseded;

	public static bool CanTransition(VendorMessageDeliveryState from, VendorMessageDeliveryState to)
	{
		// Fail closed on undefined values: a corrupted, cast or future state never transitions.
		if (!Enum.IsDefined(from) || !Enum.IsDefined(to) || IsTerminal(from))
			return false;

		return to switch
		{
			VendorMessageDeliveryState.Issued => from is VendorMessageDeliveryState.Created,
			VendorMessageDeliveryState.Delivered => from is VendorMessageDeliveryState.Issued,
			VendorMessageDeliveryState.Imported => from is VendorMessageDeliveryState.Issued
				or VendorMessageDeliveryState.Delivered,
			VendorMessageDeliveryState.Validated => from is VendorMessageDeliveryState.Imported,
			VendorMessageDeliveryState.Applied => from is VendorMessageDeliveryState.Validated,
			VendorMessageDeliveryState.Acknowledged => from is VendorMessageDeliveryState.Applied,
			VendorMessageDeliveryState.Rejected => from is not VendorMessageDeliveryState.Applied,
			VendorMessageDeliveryState.Expired => from is not VendorMessageDeliveryState.Applied,
			VendorMessageDeliveryState.Superseded => from is not VendorMessageDeliveryState.Applied,
			_ => false
		};
	}
}

/// <summary>
/// Stable installation control states shared by Vendor and Customer. They describe the real
/// control state of an installation, not the mere existence of a file.
/// </summary>
public static class CustomerInstallationStates
{
	public const string Active = "active";
	public const string Inactive = "inactive";
	public const string Locked = "locked";
	public const string PendingActivation = "pendingActivation";
	public const string PendingCommand = "pendingCommand";
	public const string CommandIssued = "commandIssued";
	public const string AwaitingAcknowledgement = "awaitingAcknowledgement";
	public const string ApplyFailed = "applyFailed";
	public const string Expired = "expired";
	public const string Invalid = "invalid";

	public static bool IsKnown(string? state) =>
		state is Active or Inactive or Locked or PendingActivation or PendingCommand
			or CommandIssued or AwaitingAcknowledgement or ApplyFailed or Expired or Invalid;
}
