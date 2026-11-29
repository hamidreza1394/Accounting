using Faranou.Modules.Trade.Application.Authorization;
using Faranou.Modules.Trade.Application.ReferenceData;

namespace Server.Api.Trade;

/// <summary>Read-only reference data for Trade forms; the code-embedded data stays the single source of truth.</summary>
internal static class TradeReferenceEndpoints
{
	// Ordinal order by ISO code: deterministic on every host (no ICU/Persian collation dependency).
	// Clients that need Persian alphabetical order sort by nameFa with their own locale.
	private static readonly CountryRef[] CountriesByCode = [.. TradeReferenceData.Countries.OrderBy(country => country.Code, StringComparer.Ordinal)];

	private static readonly UnitRef[] UnitsByCode = [.. TradeReferenceData.Units.OrderBy(unit => unit.Code, StringComparer.Ordinal)];

	private static readonly CurrencyRef[] CurrenciesByCode = [.. TradeReferenceData.Currencies.OrderBy(currency => currency.Code, StringComparer.Ordinal)];

	// Catalog order on purpose: the eleven ICC Incoterms 2020 rules keep the ICC grouping (any mode, then sea only) and
	// the five payment methods keep their business order. Both are code-embedded, so the order is deterministic.
	private static readonly IncotermRef[] IncotermsInCatalogOrder = [.. TradeReferenceData.Incoterms];

	private static readonly PaymentMethodRef[] PaymentMethodsInCatalogOrder = [.. TradeReferenceData.PaymentMethods];

	public static void MapTradeReferenceEndpoints(this RouteGroupBuilder trade)
	{
		trade.MapGet("/reference/countries", () => TypedResults.Ok(CountriesByCode))
			.RequireTradePermission(TradePermissionCodes.FormView("party"), TradeAccessIntent.Read);

		trade.MapGet("/reference/units", () => TypedResults.Ok(UnitsByCode))
			.RequireTradePermission(TradePermissionCodes.FormView("product"), TradeAccessIntent.Read);

		// Catalogs for the Proforma form (D-123 items 7, 8 and 9). Read-only and company-independent: the company's
		// narrower AllowedIncoterms list (CompanyIncotermPolicy) has no storage yet and is applied when the business
		// profile is persisted. No Proforma data is read or written here.
		var proformaView = TradePermissionCodes.FormView("proforma");

		trade.MapGet("/reference/currencies", () => TypedResults.Ok(CurrenciesByCode))
			.RequireTradePermission(proformaView, TradeAccessIntent.Read);

		trade.MapGet("/reference/incoterms", () => TypedResults.Ok(IncotermsInCatalogOrder))
			.RequireTradePermission(proformaView, TradeAccessIntent.Read);

		trade.MapGet("/reference/payment-methods", () => TypedResults.Ok(PaymentMethodsInCatalogOrder))
			.RequireTradePermission(proformaView, TradeAccessIntent.Read);
	}
}
