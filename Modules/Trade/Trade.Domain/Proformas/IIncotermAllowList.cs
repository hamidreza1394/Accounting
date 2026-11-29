namespace Faranou.Modules.Trade.Domain.Proformas;

/// <summary>
/// The Incoterm rules a company allows (D-123 item 8), as the Proforma aggregate needs them. The only implementation is
/// <c>CompanyIncotermPolicy</c> in Trade.Application, which always stays a subset of the ICC Incoterms 2020 catalog; the
/// interface only keeps the domain layer free of the application-layer reference data.
/// </summary>
public interface IIncotermAllowList
{
    bool IsAllowed(string? code);
}
