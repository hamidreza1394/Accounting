using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace Faranou.Modules.Trade.Infrastructure.Persistence;

/// <summary>
/// Trade counterpart of the Core <c>DateTimeConventions</c>: SQL Server datetime2 has no offset or
/// DateTimeKind metadata, so UTC-suffixed DateTime properties are marked as UTC on materialization.
/// Every Trade audit timestamp is UTC by contract (domain <c>RequireUtc</c>); no legacy local-time
/// column exists in this context.
/// </summary>
internal static class TradeDateTimeConventions
{
    /// <summary>Preserves the stored instant while marking UTC-suffixed DateTime values as UTC.</summary>
    internal sealed class UtcDateTimeConverter : ValueConverter<DateTime, DateTime>
    {
        public UtcDateTimeConverter() : base(
            current => DateTime.SpecifyKind(current, DateTimeKind.Utc),
            current => DateTime.SpecifyKind(current, DateTimeKind.Utc))
        {
        }
    }

    /// <summary>Nullable counterpart of <see cref="UtcDateTimeConverter" />.</summary>
    internal sealed class NullableUtcDateTimeConverter : ValueConverter<DateTime?, DateTime?>
    {
        public NullableUtcDateTimeConverter() : base(
            current => current == null ? null : DateTime.SpecifyKind(current.Value, DateTimeKind.Utc),
            current => current == null ? null : DateTime.SpecifyKind(current.Value, DateTimeKind.Utc))
        {
        }
    }
}
