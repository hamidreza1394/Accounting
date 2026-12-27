using System.Text.Json;
using Domain;
using Infrastructure.Access;
using Microsoft.EntityFrameworkCore;

namespace Server.Api.Inventory;

/// <summary>
/// Shared print layouts of the inventory forms (D-175). Company and tenant come only from the server-verified work
/// context; reading takes the view permission of the form and saving takes its edit permission.
/// </summary>
public static class PrintTemplateEndpoints
{
	public const int MaxTemplateBytes = 2 * 1024 * 1024;

	private const string SavedEventType = "InventoryPrintTemplatesSaved";

	public static RouteGroupBuilder MapInventoryPrintTemplateEndpoints(this RouteGroupBuilder api)
	{
		Map("storage-centers", StorageCenterEndpoints.ViewPermission, StorageCenterEndpoints.EditPermission);
		Map("warehouses", StorageCenterEndpoints.WarehouseViewPermission, StorageCenterEndpoints.WarehouseEditPermission);
		Map("units", StorageCenterEndpoints.UnitViewPermission, StorageCenterEndpoints.UnitEditPermission);
		return api;

		void Map(string kind, string viewPermission, string editPermission)
		{
			var route = $"/inventory/{kind}/print-templates";
			api.MapGet(route, (HttpContext context, Data.DatabaseContext database, CancellationToken cancellationToken) =>
					GetAsync(kind, context, database, cancellationToken))
				.RequireCompanyModule(CompanyModuleSubsystems.Inventory, viewPermission, CompanyModuleAccessIntent.Read)
				.RequireRateLimiting(Infrastructure.Security.RateLimitingPolicies.ApiPolicy);
			api.MapPut(route, (HttpContext context, Data.DatabaseContext database, TimeProvider timeProvider, CancellationToken cancellationToken) =>
					SaveAsync(kind, context, database, timeProvider, cancellationToken))
				.WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(MaxTemplateBytes))
				.RequireCompanyModule(CompanyModuleSubsystems.Inventory, editPermission, CompanyModuleAccessIntent.Write)
				.RequireRateLimiting(Infrastructure.Security.RateLimitingPolicies.ApiSensitivePolicy);
		}
	}

	private static async Task<IResult> GetAsync(string kind, HttpContext httpContext, Data.DatabaseContext database, CancellationToken cancellationToken)
	{
		var scope = CompanyModuleEndpointFilter.GetVerifiedContext(httpContext);
		if (scope.TenantId is not { } tenantId)
		{
			return ContextRequired();
		}

		var saved = await database.InventoryPrintTemplates.AsNoTracking()
			.SingleOrDefaultAsync(x => x.CompanyId == scope.CompanyId && x.TenantId == tenantId && x.Kind == kind, cancellationToken);
		return Results.Ok(new PrintTemplatesResponse(
			saved is null ? null : JsonSerializer.Deserialize<JsonElement>(saved.Content),
			saved is null ? null : Convert.ToBase64String(saved.RowVersion)));
	}

	private static async Task<IResult> SaveAsync(
		string kind, HttpContext httpContext, Data.DatabaseContext database, TimeProvider timeProvider, CancellationToken cancellationToken)
	{
		var scope = CompanyModuleEndpointFilter.GetVerifiedContext(httpContext);
		if (scope.TenantId is not { } tenantId)
		{
			return ContextRequired();
		}

		var (request, bodyError) = await InventoryJsonBody.ReadAsync<SavePrintTemplatesRequest>(httpContext, MaxTemplateBytes);
		if (request is null)
		{
			return bodyError!;
		}

		if (!PrintTemplateRules.IsValid(request.Content))
		{
			return TypedResults.Problem(title: "قالب چاپ ارسالی معتبر نیست.", detail: "inventory_print_template_invalid",
				statusCode: StatusCodes.Status400BadRequest);
		}

		var saved = await database.InventoryPrintTemplates
			.SingleOrDefaultAsync(x => x.CompanyId == scope.CompanyId && x.TenantId == tenantId && x.Kind == kind, cancellationToken);
		var now = timeProvider.GetUtcNow().UtcDateTime;
		if (saved is null)
		{
			if (request.RowVersion is not null)
			{
				return Changed();
			}

			saved = new InventoryPrintTemplate { TenantId = tenantId, CompanyId = scope.CompanyId, Kind = kind };
			database.InventoryPrintTemplates.Add(saved);
		}
		else
		{
			// Without the version that was read, a save would overwrite another user's layouts.
			var version = new byte[8];
			if (request.RowVersion is null || !Convert.TryFromBase64String(request.RowVersion, version, out var length))
			{
				return Changed();
			}

			database.Entry(saved).Property(x => x.RowVersion).OriginalValue = version[..length];
		}

		saved.Content = request.Content.GetRawText();
		saved.UpdatedAtUtc = now;
		saved.UpdatedByUserId = scope.UserId;
		database.SecurityAuditEvents.Add(new SecurityAuditEvent
		{
			UserId = scope.UserId,
			TenantId = tenantId,
			CompanyId = scope.CompanyId,
			EventType = SavedEventType,
			EntityType = nameof(InventoryPrintTemplate),
			EntityId = saved.Id.ToString(),
			OccurredAtUtc = now,
			CorrelationId = System.Diagnostics.Activity.Current?.Id,
			IpAddress = httpContext.Connection.RemoteIpAddress?.ToString(),
			DetailsJson = JsonSerializer.Serialize(new { Kind = kind }),
		});

		try
		{
			await database.SaveChangesAsync(cancellationToken);
		}
		catch (DbUpdateException)
		{
			// A stale version, or two first saves of the same form at once (unique index).
			return Changed();
		}

		return Results.Ok(new PrintTemplatesResponse(request.Content, Convert.ToBase64String(saved.RowVersion)));
	}

	private static IResult ContextRequired() => TypedResults.Problem(
		title: "ابتدا شرکت فعال را انتخاب کنید.", detail: "inventory_context_required", statusCode: StatusCodes.Status409Conflict);

	private static IResult Changed() => TypedResults.Problem(
		title: "کاربر دیگری قالب‌های چاپ را تغییر داده است؛ صفحه را تازه کنید.", detail: "inventory_print_template_changed",
		statusCode: StatusCodes.Status409Conflict);
}

public sealed record SavePrintTemplatesRequest(JsonElement Content, string? RowVersion);

public sealed record PrintTemplatesResponse(JsonElement? Content, string? RowVersion);
