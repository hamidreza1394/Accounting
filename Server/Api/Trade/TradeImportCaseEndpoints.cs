using Faranou.Modules.Trade.Application.Authorization;
using Faranou.Modules.Trade.Application.ImportCases;
using Microsoft.AspNetCore.Mvc;

namespace Server.Api.Trade;

/// <summary>
/// Import case endpoints (S3-2). A case belongs to no fiscal period (D-086 item 7), so every route here is
/// company-scoped: the gate resolves the server-validated tenant and company pair and nothing ownership-related
/// is read from the request. The list and the detail need only view; creating also needs view (its duplicate
/// 409 would otherwise let a user without view probe which case numbers exist); every goods change needs the
/// update code and view. There is deliberately no delete/close/cancel endpoint: the case status vocabulary and
/// the closing rules are open decisions (OD-001..OD-004) and stay with the product owner.
/// </summary>
internal static class TradeImportCaseEndpoints
{
        private const string DuplicateCaseNumberCode = "trade_import_case_number_duplicate";
        private const string ItemsLockedCode = "trade_items_locked";
        private const string ProfileUnavailableCode = "trade_profile_unavailable";
        private const string ConcurrencyConflictCode = "trade_concurrency_conflict";

        public static void MapTradeImportCaseEndpoints(this RouteGroupBuilder trade)
        {
                var cases = trade.MapGroup("/import-cases");

                cases.MapGet("/", ListAsync)
                        .RequireCompanyScopedTradePermission(TradePermissionCodes.FormView("import-case"), TradeAccessIntent.Read);
                cases.MapGet("/{id:guid}", GetAsync)
                        .RequireCompanyScopedTradePermission(TradePermissionCodes.FormView("import-case"), TradeAccessIntent.Read);

                // Creating answers with the case detail, and its duplicate-number 409 would let a user
                // without view probe which numbers exist; every goods change answers with the detail too.
                IReadOnlyList<string> alsoView = [TradePermissionCodes.FormView("import-case")];
                cases.MapPost("/", CreateAsync)
                        .RequireCompanyScopedTradePermission(TradePermissionCodes.FormCreate("import-case"), TradeAccessIntent.Write, alsoRequireRead: alsoView);
                cases.MapPost("/{id:guid}/items", AddItemAsync)
                        .RequireCompanyScopedTradePermission(TradePermissionCodes.FormUpdate("import-case"), TradeAccessIntent.Write, alsoRequireRead: alsoView);
                cases.MapPut("/{id:guid}/items/{lineNumber:int}", ReplaceItemAsync)
                        .RequireCompanyScopedTradePermission(TradePermissionCodes.FormUpdate("import-case"), TradeAccessIntent.Write, alsoRequireRead: alsoView);
                cases.MapDelete("/{id:guid}/items/{lineNumber:int}", RemoveItemAsync)
                        .RequireCompanyScopedTradePermission(TradePermissionCodes.FormUpdate("import-case"), TradeAccessIntent.Write, alsoRequireRead: alsoView);
        }

        private static TradeCompanyAccessContext CompanyContext(HttpContext httpContext) =>
                (TradeCompanyAccessContext)httpContext.Items[TradeAccessFilter.CompanyAccessContextItemKey]!;

        private static async Task<IResult> ListAsync(
                HttpContext httpContext,
                [FromServices] ImportCaseService service,
                string? search = null,
                int page = 1,
                int pageSize = ImportCaseService.DefaultPageSize) =>
                Map(await service.ListAsync(
                        CompanyContext(httpContext),
                        new ImportCaseListQuery(search, page, pageSize),
                        httpContext.RequestAborted));

        private static async Task<IResult> GetAsync(
                Guid id,
                HttpContext httpContext,
                [FromServices] ImportCaseService service) =>
                Map(await service.GetAsync(CompanyContext(httpContext), id, httpContext.RequestAborted));

        private static async Task<IResult> CreateAsync(
                HttpContext httpContext,
                [FromServices] ImportCaseService service)
        {
                var (request, error) = await TradeJsonBody.ReadAsync<CreateImportCaseRequest>(httpContext);
                if (error is not null)
                {
                        return error;
                }

                var result = await service.CreateAsync(CompanyContext(httpContext), request!, httpContext.RequestAborted);
                return result.Outcome == ImportCaseOutcome.Success
                        ? TypedResults.Created($"/api/v1/trade/import-cases/{result.Value!.Id}", result.Value)
                        : Map(result);
        }

        private static async Task<IResult> AddItemAsync(
                Guid id,
                HttpContext httpContext,
                [FromServices] ImportCaseService service)
        {
                var (request, error) = await TradeJsonBody.ReadAsync<AddImportCaseItemRequest>(httpContext);
                if (error is not null)
                {
                        return error;
                }

                return Map(await service.AddItemAsync(CompanyContext(httpContext), id, request!, httpContext.RequestAborted));
        }

        private static async Task<IResult> ReplaceItemAsync(
                Guid id,
                int lineNumber,
                HttpContext httpContext,
                [FromServices] ImportCaseService service)
        {
                var (request, error) = await TradeJsonBody.ReadAsync<ReplaceImportCaseItemRequest>(httpContext);
                if (error is not null)
                {
                        return error;
                }

                return Map(await service.ReplaceItemAsync(CompanyContext(httpContext), id, lineNumber, request!, httpContext.RequestAborted));
        }

        private static async Task<IResult> RemoveItemAsync(
                Guid id,
                int lineNumber,
                HttpContext httpContext,
                [FromServices] ImportCaseService service)
        {
                var (request, error) = await TradeJsonBody.ReadAsync<RemoveImportCaseItemRequest>(httpContext);
                if (error is not null)
                {
                        return error;
                }

                return Map(await service.RemoveItemAsync(CompanyContext(httpContext), id, lineNumber, request!, httpContext.RequestAborted));
        }

        private static IResult Map<T>(ImportCaseResult<T> result) => result.Outcome switch
        {
                ImportCaseOutcome.Success => TypedResults.Ok(result.Value),
                ImportCaseOutcome.ValidationFailed => TypedResults.ValidationProblem(result.Errors!),
                ImportCaseOutcome.NotFound => TypedResults.NotFound(),
                ImportCaseOutcome.DuplicateCaseNumber => TypedResults.Problem(
                        title: "این شمارهٔ پرونده پیش‌تر در همین شرکت ثبت شده است.",
                        detail: DuplicateCaseNumberCode,
                        statusCode: StatusCodes.Status409Conflict),
                ImportCaseOutcome.ItemsLocked => TypedResults.Problem(
                        title: "کالاهای این پرونده پس از ثبت‌سفارش قفل شده‌اند و قابل تغییر نیستند.",
                        detail: ItemsLockedCode,
                        statusCode: StatusCodes.Status409Conflict),
                ImportCaseOutcome.ProfileUnavailable => TypedResults.Problem(
                        title: "این شرکت هنوز نسخهٔ فعال پروفایل فعالیت بازرگانی ندارد؛ ابتدا تنظیمات بازرگانی را منتشر کنید.",
                        detail: ProfileUnavailableCode,
                        statusCode: StatusCodes.Status409Conflict),
                ImportCaseOutcome.ConcurrencyConflict => TypedResults.Problem(
                        title: "این پرونده در همین فاصله تغییر کرده است. صفحه را دوباره بارگذاری کنید.",
                        detail: ConcurrencyConflictCode,
                        statusCode: StatusCodes.Status409Conflict),
                ImportCaseOutcome.ModuleUnavailable => TypedResults.Problem(
                        title: "دسترسی به ماژول بازرگانی ممکن نیست.",
                        detail: "trade_module_unavailable",
                        statusCode: StatusCodes.Status403Forbidden),
                _ => throw new InvalidOperationException("Unknown import case outcome."),
        };
}
