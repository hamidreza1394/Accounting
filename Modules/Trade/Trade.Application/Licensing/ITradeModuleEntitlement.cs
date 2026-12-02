namespace Faranou.Modules.Trade.Application.Licensing;

/// <summary>
/// Host-provided commercial entitlement port, separate from user authorization.
/// The adapter must evaluate TradeModuleIdentity.ModuleCode; callers cannot select another module.
/// </summary>
public interface ITradeModuleEntitlement
{
    Task<bool> IsEnabledForCompanyAsync(
        Guid tenantId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Evaluates whether Trade is enabled for <paramref name="tenantId"/> (Company identifier per D-059/D-060)
    /// while carrying the caller's explicit write intent so expired/restricted licenses reject mutations
    /// regardless of HTTP verb.
    /// </summary>
    Task<bool> IsEnabledForCompanyAsync(
        Guid tenantId,
        bool isWriteIntent,
        CancellationToken cancellationToken = default) =>
        IsEnabledForCompanyAsync(tenantId, cancellationToken);
}
