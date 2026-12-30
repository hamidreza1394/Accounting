using System.Text.Json;
using Faranou.Modules.AI.Core.Abstractions;

namespace Faranou.Modules.AI.Core.Host;

/// <summary>
/// Server-owned form metadata and current values. The host resolves this object; a client or model
/// supplied form state is never an authority for authorization. JsonElement values must be cloned
/// by the host when they originate from a disposed JsonDocument.
/// </summary>
public sealed record AiFormContext(
	string FormId,
	string FormVersion,
	IReadOnlyList<AiFieldDefinition> Fields,
	IReadOnlyDictionary<string, JsonElement> CurrentValues,
	bool IsReadOnly);
