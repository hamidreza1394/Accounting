using System.Text.Json;
using Domain;
using Infrastructure.Access;
using Microsoft.EntityFrameworkCore;

namespace Server.Api.Inventory;

/// <summary>
/// Shared print layouts of the inventory forms (D-175). Company and tenant come only from the server-verified work
/// context; reading takes the view permission of the form and saving takes its edit permission.
/// </summary>
/// <remarks>
/// A save names the company whose layouts were read. A work context that another browser tab changed between the
/// read and the write answers with <c>inventory_print_template_other_company</c> instead of storing one company's
/// layouts under another, and only a real version clash or a duplicate first save is reported as
/// <c>inventory_print_template_changed</c>; every other database failure keeps the shared error handling and logging.
/// </remarks>
public static class PrintTemplateEndpoints
{
	public const int MaxTemplateBytes = 2 * 1024 * 1024;

	private const string SavedEventType = "InventoryPrintTemplatesSaved";

	public static RouteGroupBuilder MapInventoryPrintTemplateEndpoints(this RouteGroupBuilder api)
	{
		Map("storage-centers", StorageCenterEndpoints.ViewPermission, StorageCenterEndpoints.EditPermission);
		Map("warehouses", StorageCenterEndpoints.WarehouseViewPermission, StorageCenterEndpoints.WarehouseEditPermission);
		Map("units", StorageCenterEndpoints.UnitViewPermission, StorageCenterEndpoints.UnitEditPermission);
		Map("tax-ids", StorageCenterEndpoints.TaxIdViewPermission, StorageCenterEndpoints.TaxIdEditPermission);
		Map("goods", StorageCenterEndpoints.GoodsViewPermission, StorageCenterEndpoints.GoodsEditPermission);
		Map("goods-relations", StorageCenterEndpoints.GoodsViewPermission, StorageCenterEndpoints.GoodsEditPermission);
		Map("goods-currencies", StorageCenterEndpoints.GoodsViewPermission, StorageCenterEndpoints.GoodsEditPermission);
		Map("attributes", StorageCenterEndpoints.AttributeViewPermission, StorageCenterEndpoints.AttributeEditPermission);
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
			scope.CompanyId,
			saved is null ? null : ReadContent(saved.Content, kind, scope.CompanyId, httpContext),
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

		// The layouts were read in one company; a context that moved since then must not receive them.
		if (request.CompanyId is not { } companyId || companyId != scope.CompanyId)
		{
			return OtherCompany();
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
		catch (DbUpdateConcurrencyException)
		{
			// The version that was read is no longer the stored one: somebody saved in between.
			return Changed();
		}
		catch (DbUpdateException exception) when (IsDuplicateKey(exception))
		{
			// Two first saves of the same form at once: the unique index lets only one of them in.
			return Changed();
		}

		return Results.Ok(new PrintTemplatesResponse(scope.CompanyId, request.Content, Convert.ToBase64String(saved.RowVersion)));
	}

	/// <summary>Only a duplicate key is a clash to report; a timeout or a broken write keeps the shared handler.</summary>
	private static bool IsDuplicateKey(DbUpdateException exception) =>
		exception.InnerException is Microsoft.Data.SqlClient.SqlException { Number: 2601 or 2627 };

	/// <summary>
	/// Stored content that cannot be read back is not handed to the browser as a broken layout: it is logged and
	/// reported as an empty set, so the form stays usable and the next save replaces it with valid content.
	/// </summary>
	private static JsonElement? ReadContent(string content, string kind, Guid companyId, HttpContext httpContext)
	{
		try
		{
			using var document = JsonDocument.Parse(content);
			var root = document.RootElement;
			return PrintTemplateRules.IsValid(root) ? root.Clone() : Unreadable(content, kind, companyId, httpContext);
		}
		catch (JsonException)
		{
			return Unreadable(content, kind, companyId, httpContext);
		}
	}

	private static JsonElement? Unreadable(string content, string kind, Guid companyId, HttpContext httpContext)
	{
		var factory = httpContext.RequestServices.GetService<Microsoft.Extensions.Logging.ILoggerFactory>();
		factory?.CreateLogger(typeof(PrintTemplateEndpoints).FullName!).LogWarning(
			"The stored print templates of kind {Kind} in company {CompanyId} are not readable ({Length} characters); " +
			"the standard layouts are offered instead.",
			kind, companyId, content.Length);
		return null;
	}

	private static IResult ContextRequired() => TypedResults.Problem(
		title: "ابتدا شرکت فعال را انتخاب کنید.", detail: "inventory_context_required", statusCode: StatusCodes.Status409Conflict);

	private static IResult Changed() => TypedResults.Problem(
		title: "کاربر دیگری قالب‌های چاپ را تغییر داده است؛ صفحه را تازه کنید.", detail: "inventory_print_template_changed",
		statusCode: StatusCodes.Status409Conflict);

	private static IResult OtherCompany() => TypedResults.Problem(
		title: "شرکت فعال عوض شده است؛ قالب‌های چاپ این شرکت برای شرکت دیگری ذخیره نمی‌شوند.",
		detail: "inventory_print_template_other_company", statusCode: StatusCodes.Status409Conflict);
}

/// <summary>
/// The layouts to store, the version they were read at, and the company they were read in. The company is required:
/// a request that cannot say which company it read the layouts of is refused rather than guessed.
/// </summary>
public sealed record SavePrintTemplatesRequest(JsonElement Content, string? RowVersion, Guid? CompanyId);

public sealed record PrintTemplatesResponse(Guid CompanyId, JsonElement? Content, string? RowVersion);
