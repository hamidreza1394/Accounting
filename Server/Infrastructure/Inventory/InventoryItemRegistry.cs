using Microsoft.EntityFrameworkCore;

namespace Infrastructure.Inventory;

/// <summary>
/// The items that lock the coding structure. A period without items of its own shows those of an earlier period, so
/// they count for it too. It reads through the caller's context, inside the transaction of the settings save.
/// </summary>
public sealed class InventoryItemRegistry(Data.DatabaseContext database) : IInventoryItemRegistry
{
	public async Task<bool> HasItemsAsync(Guid tenantId, Guid companyId, Guid fiscalPeriodId, CancellationToken cancellationToken)
	{
		var items = database.InventoryGoodsItems.Where(x => x.CompanyId == companyId && x.TenantId == tenantId);
		if (await items.AnyAsync(x => x.FiscalPeriodId == fiscalPeriodId, cancellationToken))
		{
			return await items.AnyAsync(x => x.FiscalPeriodId == fiscalPeriodId && !x.IsRemoved, cancellationToken);
		}

		var start = await database.FiscalPeriods.Where(x => x.Id == fiscalPeriodId && x.CompanyId == companyId)
			.Select(x => x.StartDate).SingleAsync(cancellationToken);
		var source = await database.FiscalPeriods
			.Where(x => x.CompanyId == companyId && x.StartDate < start
				&& items.Any(g => g.FiscalPeriodId == x.Id))
			.OrderByDescending(x => x.StartDate).Select(x => (Guid?)x.Id).FirstOrDefaultAsync(cancellationToken);
		return source is { } earlier
			&& await items.AnyAsync(x => x.FiscalPeriodId == earlier && !x.IsRemoved, cancellationToken);
	}

	public async Task<IReadOnlySet<Guid>> GetUsedAttributeKeysAsync(Guid tenantId, Guid companyId, Guid fiscalPeriodId, CancellationToken cancellationToken) =>
		(await VariantsAsync(tenantId, companyId, fiscalPeriodId, cancellationToken))
			.SelectMany(x => x.Attributes).Select(x => x.AttributeId).ToHashSet();

	public async Task<IReadOnlySet<Guid>> GetUsedAttributeValueKeysAsync(Guid tenantId, Guid companyId, Guid fiscalPeriodId, CancellationToken cancellationToken) =>
		(await VariantsAsync(tenantId, companyId, fiscalPeriodId, cancellationToken))
			.SelectMany(x => x.Attributes).SelectMany(x => x.Values).ToHashSet();

	/// <summary>What the items of the period, its own or the inherited ones, say about attributes.</summary>
	private async Task<List<Domain.InventoryGoodsVariants>> VariantsAsync(
		Guid tenantId, Guid companyId, Guid fiscalPeriodId, CancellationToken cancellationToken)
	{
		var items = database.InventoryGoodsItems.Where(x => x.CompanyId == companyId && x.TenantId == tenantId);
		var source = fiscalPeriodId;
		if (!await items.AnyAsync(x => x.FiscalPeriodId == fiscalPeriodId, cancellationToken))
		{
			var start = await database.FiscalPeriods.Where(x => x.Id == fiscalPeriodId && x.CompanyId == companyId)
				.Select(x => x.StartDate).SingleAsync(cancellationToken);
			source = await database.FiscalPeriods
				.Where(x => x.CompanyId == companyId && x.StartDate < start && items.Any(g => g.FiscalPeriodId == x.Id))
				.OrderByDescending(x => x.StartDate).Select(x => x.Id).FirstOrDefaultAsync(cancellationToken);
		}

		return (await items.Where(x => x.FiscalPeriodId == source && !x.IsRemoved && x.Variants != "")
			.Select(x => x.Variants).ToListAsync(cancellationToken))
			.Select(Domain.InventoryGoodsVariants.Parse).ToList();
	}
}
