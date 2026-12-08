using Faranou.Modules.Trade.Application.Authorization;
using Faranou.Modules.Trade.Application.Proformas;
using Microsoft.AspNetCore.Mvc;

namespace Server.Api.Trade;

/// <summary>
/// Proforma endpoints (S3-3; owner decisions A-1, A-2, A-3 and P-5). A Proforma belongs to no fiscal period
/// (D-086 item 7), so every route here is company-scoped: the gate resolves the server-validated tenant and
/// company pair and nothing ownership-related is read from the request. The list, the detail, the revisions and
/// the comparison need only view; every change needs view as well, because each answers with the Proforma detail
/// and the change itself is the document. Finalizing uses the approve code, while a Draft edit, a new Revision and
/// a validity change use the update code. There is deliberately no cancel/delete endpoint: the lifecycle vocabulary
/// is exactly Draft/Finalized (A-3) and a Proforma is never removed — every change is a new Revision with a reason.
/// </summary>
internal static class TradeProformaEndpoints
{
        private const string DuplicateNumberCode = "trade_proforma_number_duplicate";
        private const string ConcurrencyConflictCode = "trade_concurrency_conflict";
        private const string ProfileUnavailableCode = "trade_profile_unavailable";
        private const string CapReachedCode = "trade_proforma_cap_reached";
        private const string CapUnavailableCode = "trade_proforma_cap_unavailable";

        public static void MapTradeProformaEndpoints(this RouteGroupBuilder trade)
        {
                var proformas = trade.MapGroup("/proformas");
                var view = TradePermissionCodes.FormView("proforma");
                IReadOnlyList<string> alsoView = [view];

                proformas.MapGet("/", ListAsync)
                        .RequireCompanyScopedTradePermission(view, TradeAccessIntent.Read);
                proformas.MapGet("/{id:guid}", GetAsync)
                        .RequireCompanyScopedTradePermission(view, TradeAccessIntent.Read);
                proformas.MapGet("/{id:guid}/revisions", ListRevisionsAsync)
                        .RequireCompanyScopedTradePermission(view, TradeAccessIntent.Read);
                proformas.MapGet("/{id:guid}/revisions/{revisionNumber:int}", GetRevisionAsync)
                        .RequireCompanyScopedTradePermission(view, TradeAccessIntent.Read);
                proformas.MapGet("/{id:guid}/revisions/{fromRevisionNumber:int}/compare/{toRevisionNumber:int}", CompareRevisionsAsync)
                        .RequireCompanyScopedTradePermission(view, TradeAccessIntent.Read);

                proformas.MapPost("/", CreateAsync)
                        .RequireCompanyScopedTradePermission(TradePermissionCodes.FormCreate("proforma"), TradeAccessIntent.Write, alsoRequireRead: alsoView);
                proformas.MapPut("/{id:guid}", UpdateDraftAsync)
                        .RequireCompanyScopedTradePermission(TradePermissionCodes.FormUpdate("proforma"), TradeAccessIntent.Write, alsoRequireRead: alsoView);
                proformas.MapPost("/{id:guid}/finalize", FinalizeAsync)
                        .RequireCompanyScopedTradePermission(TradePermissionCodes.FormApprove("proforma"), TradeAccessIntent.Write, alsoRequireRead: alsoView);
                proformas.MapPost("/{id:guid}/revisions", CreateRevisionAsync)
                        .RequireCompanyScopedTradePermission(TradePermissionCodes.FormUpdate("proforma"), TradeAccessIntent.Write, alsoRequireRead: alsoView);
                proformas.MapPost("/{id:guid}/validity-changes", ChangeValidityAsync)
                        .RequireCompanyScopedTradePermission(TradePermissionCodes.FormUpdate("proforma"), TradeAccessIntent.Write, alsoRequireRead: alsoView);
        }

        private static TradeCompanyAccessContext CompanyContext(HttpContext httpContext) =>
                (TradeCompanyAccessContext)httpContext.Items[TradeAccessFilter.CompanyAccessContextItemKey]!;

        private static async Task<IResult> ListAsync(
                HttpContext httpContext,
                [FromServices] ProformaService service,
                Guid? importCaseId = null,
                string? search = null,
                string? validity = null,
                int page = 1,
                int pageSize = ProformaService.DefaultPageSize) =>
                Map(await service.ListAsync(
                        CompanyContext(httpContext),
                        new ProformaListQuery(importCaseId, search, validity, page, pageSize),
                        httpContext.RequestAborted));

        private static async Task<IResult> GetAsync(
                Guid id,
                HttpContext httpContext,
                [FromServices] ProformaService service) =>
                Map(await service.GetAsync(CompanyContext(httpContext), id, httpContext.RequestAborted));

        private static async Task<IResult> ListRevisionsAsync(
                Guid id,
                HttpContext httpContext,
                [FromServices] ProformaService service) =>
                Map(await service.ListRevisionsAsync(CompanyContext(httpContext), id, httpContext.RequestAborted));

        private static async Task<IResult> GetRevisionAsync(
                Guid id,
                int revisionNumber,
                HttpContext httpContext,
                [FromServices] ProformaService service) =>
                Map(await service.GetRevisionAsync(CompanyContext(httpContext), id, revisionNumber, httpContext.RequestAborted));

        private static async Task<IResult> CompareRevisionsAsync(
                Guid id,
                int fromRevisionNumber,
                int toRevisionNumber,
                HttpContext httpContext,
                [FromServices] ProformaService service) =>
                Map(await service.CompareRevisionsAsync(
                        CompanyContext(httpContext), id, fromRevisionNumber, toRevisionNumber, httpContext.RequestAborted));

        private static async Task<IResult> CreateAsync(
                HttpContext httpContext,
                [FromServices] ProformaService service)
        {
                var (request, error) = await TradeJsonBody.ReadAsync<CreateProformaRequest>(httpContext);
                if (error is not null)
                {
                        return error;
                }

                var result = await service.CreateAsync(CompanyContext(httpContext), request!, httpContext.RequestAborted);
                return result.Outcome == ProformaOutcome.Success
                        ? TypedResults.Created($"/api/v1/trade/proformas/{result.Value!.Id}", result.Value)
                        : Map(result);
        }

        private static async Task<IResult> UpdateDraftAsync(
                Guid id,
                HttpContext httpContext,
                [FromServices] ProformaService service)
        {
                var (request, error) = await TradeJsonBody.ReadAsync<UpdateProformaDraftRequest>(httpContext);
                if (error is not null)
                {
                        return error;
                }

                return Map(await service.UpdateDraftAsync(CompanyContext(httpContext), id, request!, httpContext.RequestAborted));
        }

        private static async Task<IResult> FinalizeAsync(
                Guid id,
                HttpContext httpContext,
                [FromServices] ProformaService service)
        {
                var (request, error) = await TradeJsonBody.ReadAsync<FinalizeProformaRequest>(httpContext);
                if (error is not null)
                {
                        return error;
                }

                return Map(await service.FinalizeAsync(CompanyContext(httpContext), id, request!, httpContext.RequestAborted));
        }

        private static async Task<IResult> CreateRevisionAsync(
                Guid id,
                HttpContext httpContext,
                [FromServices] ProformaService service)
        {
                var (request, error) = await TradeJsonBody.ReadAsync<CreateProformaRevisionRequest>(httpContext);
                if (error is not null)
                {
                        return error;
                }

                return Map(await service.CreateRevisionAsync(CompanyContext(httpContext), id, request!, httpContext.RequestAborted));
        }

        private static async Task<IResult> ChangeValidityAsync(
                Guid id,
                HttpContext httpContext,
                [FromServices] ProformaService service)
        {
                var (request, error) = await TradeJsonBody.ReadAsync<ChangeProformaValidityRequest>(httpContext);
                if (error is not null)
                {
                        return error;
                }

                return Map(await service.ChangeValidityAsync(CompanyContext(httpContext), id, request!, httpContext.RequestAborted));
        }

        private static IResult Map<T>(ProformaResult<T> result) => result.Outcome switch
        {
                ProformaOutcome.Success => TypedResults.Ok(result.Value),
                ProformaOutcome.ValidationFailed => TypedResults.ValidationProblem(result.Errors!),
                ProformaOutcome.NotFound => TypedResults.NotFound(),
                ProformaOutcome.DuplicateNumber => TypedResults.Problem(
                        title: "این شمارهٔ پیش‌فاکتور پیش‌تر در همین شرکت ثبت شده است.",
                        detail: DuplicateNumberCode,
                        statusCode: StatusCodes.Status409Conflict),
                ProformaOutcome.ConcurrencyConflict => TypedResults.Problem(
                        title: "این پیش‌فاکتور در همین فاصله تغییر کرده است. صفحه را دوباره بارگذاری کنید.",
                        detail: ConcurrencyConflictCode,
                        statusCode: StatusCodes.Status409Conflict),
                ProformaOutcome.ProfileUnavailable => TypedResults.Problem(
                        title: "نسخهٔ پروفایل این پرونده در دسترس نیست؛ تغییر ثبت نشد.",
                        detail: ProfileUnavailableCode,
                        statusCode: StatusCodes.Status409Conflict),
                ProformaOutcome.CapReached => TypedResults.Problem(
                        title: "تعداد پیش‌فاکتورهای جاری این پرونده به سقف مجاز رسیده است.",
                        detail: CapReachedCode,
                        statusCode: StatusCodes.Status409Conflict),
                ProformaOutcome.CapUnavailable => TypedResults.Problem(
                        title: "سقف پیش‌فاکتورهای این پرونده قابل بررسی نبود یا پرونده هم‌اکنون در حال تغییر است؛ تغییر ثبت نشد. دوباره تلاش کنید.",
                        detail: CapUnavailableCode,
                        statusCode: StatusCodes.Status409Conflict),
                ProformaOutcome.ModuleUnavailable => TypedResults.Problem(
                        title: "دسترسی به ماژول بازرگانی ممکن نیست.",
                        detail: "trade_module_unavailable",
                        statusCode: StatusCodes.Status403Forbidden),
                _ => throw new InvalidOperationException("Unknown proforma outcome."),
        };
}
