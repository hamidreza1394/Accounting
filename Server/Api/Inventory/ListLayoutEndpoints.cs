using System.Text.Json;
using Domain;
using Infrastructure.Access;
using Microsoft.EntityFrameworkCore;

namespace Server.Api.Inventory;

/// <summary>
/// Each user's own column order and hidden columns of the inventory lists. User, company and tenant come only from the
/// server-verified work context; a user never reads or writes another user's layout. Because it changes nothing but
/// the caller's own screen, saving takes the view permission of the list and is allowed in a closed fiscal period.
/// </summary>
public static class ListLayoutEndpoints
{
	public const int MaxColumns = 40;
	private const int MaxBodyBytes = 8 * 1024;
	private const int MaxColumnIdLength = 32;

	private static readonly JsonSerializerOptions ContentJson = new(JsonSerializerDefaults.Web);

	public static RouteGroupBuilder MapInventoryListLayoutEndpoints(this RouteGroupBuilder api)
	{
		Map("storage-centers", StorageCenterEndpoints.ViewPermission,
			[StorageCenterEndpoints.CreatePermission, StorageCenterEndpoints.EditPermission,
				StorageCenterEndpoints.DeactivatePermission, StorageCenterEndpoints.DeletePermission]);
		Map("warehouses", StorageCenterEndpoints.WarehouseViewPermission,
			[StorageCenterEndpoints.WarehouseCreatePermission, StorageCenterEndpoints.WarehouseEditPermission,
				StorageCenterEndpoints.WarehouseDeactivatePermission, StorageCenterEndpoints.WarehouseDeletePermission]);
		Map("units", StorageCenterEndpoints.UnitViewPermission,
			[StorageCenterEndpoints.UnitCreatePermission, StorageCenterEndpoints.UnitEditPermission,
				StorageCenterEndpoints.UnitDeactivatePermission, StorageCenterEndpoints.UnitDeletePermission]);
		Map("tax-ids", StorageCenterEndpoints.TaxIdViewPermission,
			[StorageCenterEndpoints.TaxIdCreatePermission, StorageCenterEndpoints.TaxIdEditPermission,
				StorageCenterEndpoints.TaxIdDeactivatePermission, StorageCenterEndpoints.TaxIdDeletePermission]);
		Map("goods", StorageCenterEndpoints.GoodsViewPermission,
			[StorageCenterEndpoints.GoodsCreatePermission, StorageCenterEndpoints.GoodsEditPermission,
				StorageCenterEndpoints.GoodsDeactivatePermission, StorageCenterEndpoints.GoodsDeletePermission]);
		Map("attributes", StorageCenterEndpoints.AttributeViewPermission,
			[StorageCenterEndpoints.AttributeCreatePermission, StorageCenterEndpoints.AttributeEditPermission,
				StorageCenterEndpoints.AttributeDeactivatePermission, StorageCenterEndpoints.AttributeDeletePermission]);
		return api;

		void Map(string formKey, string viewPermission, string[] alternatives)
		{
			var route = $"/inventory/{formKey}/list-layout";
			api.MapGet(route, (HttpContext context, Data.DatabaseContext database, CancellationToken cancellationToken) =>
					GetAsync(formKey, context, database, cancellationToken))
				.RequireCompanyModule(CompanyModuleSubsystems.Inventory, viewPermission, CompanyModuleAccessIntent.Read,
					alternativeReadPermissions: alternatives.Length == 0 ? null : alternatives)
				.RequireRateLimiting(Infrastructure.Security.RateLimitingPolicies.ApiPolicy);
			api.MapPut(route, (HttpContext context, Data.DatabaseContext database, TimeProvider timeProvider, CancellationToken cancellationToken) =>
					SaveAsync(formKey, context, database, timeProvider, cancellationToken))
				.WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(MaxBodyBytes))
				.RequireCompanyModule(CompanyModuleSubsystems.Inventory, viewPermission, CompanyModuleAccessIntent.Write, periodIndependent: true)
				.RequireRateLimiting(Infrastructure.Security.RateLimitingPolicies.ApiPolicy);
		}
	}

	private static async Task<IResult> GetAsync(string formKey, HttpContext httpContext, Data.DatabaseContext database, CancellationToken cancellationToken)
	{
		var scope = CompanyModuleEndpointFilter.GetVerifiedContext(httpContext);
		if (scope.TenantId is not { } tenantId)
		{
			return ContextRequired();
		}

		var saved = await database.InventoryListLayouts.AsNoTracking().SingleOrDefaultAsync(
			x => x.CompanyId == scope.CompanyId && x.TenantId == tenantId && x.UserId == scope.UserId && x.FormKey == formKey,
			cancellationToken);
		return Results.Ok(new ListLayoutResponse(scope.CompanyId, saved is null ? null : Read(saved.Content)));
	}

	private static async Task<IResult> SaveAsync(
		string formKey, HttpContext httpContext, Data.DatabaseContext database, TimeProvider timeProvider, CancellationToken cancellationToken)
	{
		var scope = CompanyModuleEndpointFilter.GetVerifiedContext(httpContext);
		if (scope.TenantId is not { } tenantId)
		{
			return ContextRequired();
		}

		var (request, bodyError) = await InventoryJsonBody.ReadAsync<SaveListLayoutRequest>(httpContext, MaxBodyBytes);
		if (request is null)
		{
			return bodyError!;
		}

		// The columns were arranged in one company; a context that moved since then must not receive them.
		if (request.CompanyId != scope.CompanyId)
		{
			return TypedResults.Problem(title: "شرکت فعال عوض شده است؛ چیدمان ذخیره نشد.",
				detail: "inventory_list_layout_other_company", statusCode: StatusCodes.Status409Conflict);
		}

		// A save queued before another user signed in on this browser must not reach that user's row.
		if (!string.IsNullOrEmpty(request.Account) &&
			!string.Equals(request.Account, httpContext.User.Identity?.Name, StringComparison.OrdinalIgnoreCase))
		{
			return TypedResults.Problem(title: "کاربر عوض شده است؛ چیدمان ذخیره نشد.",
				detail: "inventory_list_layout_other_user", statusCode: StatusCodes.Status409Conflict);
		}

		if (!IsColumnList(request.Order) || !IsColumnList(request.Hidden))
		{
			return TypedResults.Problem(title: "چیدمان ستون‌ها معتبر نیست.",
				detail: "inventory_list_layout_invalid", statusCode: StatusCodes.Status400BadRequest);
		}

		var saved = await database.InventoryListLayouts.SingleOrDefaultAsync(
			x => x.CompanyId == scope.CompanyId && x.TenantId == tenantId && x.UserId == scope.UserId && x.FormKey == formKey,
			cancellationToken);
		if (saved is null)
		{
			saved = new InventoryListLayout { TenantId = tenantId, CompanyId = scope.CompanyId, UserId = scope.UserId, FormKey = formKey };
			database.InventoryListLayouts.Add(saved);
		}

		var layout = new ListLayout(request.Order!, request.Hidden!);
		saved.Content = JsonSerializer.Serialize(layout, ContentJson);
		saved.UpdatedAtUtc = timeProvider.GetUtcNow().UtcDateTime;
		try
		{
			await database.SaveChangesAsync(cancellationToken);
		}
		catch (DbUpdateException exception) when (exception.InnerException is Microsoft.Data.SqlClient.SqlException { Number: 2601 or 2627 })
		{
			// Two first saves of the same user at once; the client sends its latest layout again.
			return TypedResults.Problem(title: "چیدمان هم‌زمان ذخیره شد؛ دوباره تلاش کنید.",
				detail: "inventory_list_layout_changed", statusCode: StatusCodes.Status409Conflict);
		}

		return Results.Ok(new ListLayoutResponse(scope.CompanyId, layout));
	}

	/// <summary>Column ids are short ASCII names; anything else is refused so no free text is stored.</summary>
	private static bool IsColumnList(IReadOnlyList<string>? ids) =>
		ids is not null &&
		ids.Count <= MaxColumns &&
		ids.All(id => id is { Length: > 0 and <= MaxColumnIdLength } && id.All(char.IsAsciiLetterOrDigit)) &&
		ids.Distinct(StringComparer.Ordinal).Count() == ids.Count;

	/// <summary>A stored value that cannot be read back counts as no layout; the next save replaces it.</summary>
	private static ListLayout? Read(string content)
	{
		try
		{
			var layout = JsonSerializer.Deserialize<ListLayout>(content, ContentJson);
			return layout is not null && IsColumnList(layout.Order) && IsColumnList(layout.Hidden) ? layout : null;
		}
		catch (JsonException)
		{
			return null;
		}
	}

	private static IResult ContextRequired() => TypedResults.Problem(
		title: "ابتدا شرکت فعال را انتخاب کنید.", detail: "inventory_context_required", statusCode: StatusCodes.Status409Conflict);
}

public sealed record ListLayout(IReadOnlyList<string> Order, IReadOnlyList<string> Hidden);

public sealed record SaveListLayoutRequest(IReadOnlyList<string>? Order, IReadOnlyList<string>? Hidden, Guid? CompanyId, string? Account = null);

public sealed record ListLayoutResponse(Guid CompanyId, ListLayout? Layout);
