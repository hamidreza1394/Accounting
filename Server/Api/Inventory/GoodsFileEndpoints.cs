using Domain;
using Infrastructure.Access;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Server.Api.Inventory;

/// <summary>Pictures and attachments of goods (D-187). The bytes are in the file store; only its record is in the database.</summary>
public static partial class StorageCenterEndpoints
{
	private const int MaxGoodsImages = 5;
	private const int GoodsThumbnailSide = 160;

	private static void MapGoodsFileEndpoints(RouteGroupBuilder goods)
	{
		Read(goods.MapGet("/{goodsId:guid}/files", GoodsFilesAsync));
		Read(goods.MapGet("/{goodsId:guid}/files/{fileId:guid}", DownloadGoodsFileAsync));
		Write(goods.MapPost("/{goodsId:guid}/files", UploadGoodsFileAsync)
			.WithMetadata(new RequestSizeLimitAttribute(MaxAttachmentRequestBytes)));
		Write(goods.MapPost("/{goodsId:guid}/files/{fileId:guid}/primary", SetPrimaryGoodsImageAsync));
		Write(goods.MapPost("/{goodsId:guid}/files/{fileId:guid}/delete", DeleteGoodsFileAsync));

		static void Read(RouteHandlerBuilder route) => route
			.RequireCompanyModule(CompanyModuleSubsystems.Inventory, GoodsViewPermission, CompanyModuleAccessIntent.Read)
			.RequireRateLimiting(Infrastructure.Security.RateLimitingPolicies.ApiPolicy);

		static void Write(RouteHandlerBuilder route) => route
			.RequireCompanyModule(CompanyModuleSubsystems.Inventory, GoodsEditPermission, CompanyModuleAccessIntent.Write)
			.RequireRateLimiting(Infrastructure.Security.RateLimitingPolicies.ApiPolicy);
	}

	/// <summary>The files of one item of this company that are still there.</summary>
	private static IQueryable<InventoryGoodsFile> GoodsFiles(Data.DatabaseContext database, Scope scope, Guid goodsId) =>
		database.InventoryGoodsFiles.Where(x => x.CompanyId == scope.CompanyId && x.TenantId == scope.TenantId
			&& x.GoodsKey == goodsId && x.StoredFileId != null);

	private static async Task<bool> GoodsExistsAsync(
		Data.DatabaseContext database, Scope scope, Guid goodsId, CancellationToken cancellationToken) =>
		await (await CurrentGoodsItemsAsync(database, scope, cancellationToken))
			.AnyAsync(x => x.StableKey == goodsId && !x.IsRemoved, cancellationToken);

	private static async Task<List<GoodsFileRow>> GoodsFileRowsAsync(
		Data.DatabaseContext database, Scope scope, Guid goodsId, CancellationToken cancellationToken) =>
		await GoodsFiles(database, scope, goodsId).AsNoTracking()
			.OrderByDescending(x => x.IsPrimary).ThenBy(x => x.CreatedAtUtc).ThenBy(x => x.Id)
			.Select(x => new GoodsFileRow(x.Id, x.FileName, x.Size, x.IsImage, x.IsPrimary, x.CombinationKey))
			.ToListAsync(cancellationToken);

	private static async Task<IResult> GoodsFilesAsync(
		Guid goodsId, HttpContext httpContext, [FromServices] Data.DatabaseContext database, CancellationToken cancellationToken)
	{
		if (Verified(httpContext) is not { } scope)
		{
			return ContextRequired();
		}

		return await GoodsExistsAsync(database, scope, goodsId, cancellationToken)
			? TypedResults.Ok(await GoodsFileRowsAsync(database, scope, goodsId, cancellationToken))
			: NotFound();
	}

	private static async Task<IResult> DownloadGoodsFileAsync(
		Guid goodsId, Guid fileId, HttpContext httpContext, [FromServices] Data.DatabaseContext database,
		[FromServices] Infrastructure.Files.FileService files, CancellationToken cancellationToken, bool thumb = false)
	{
		if (Verified(httpContext) is not { } scope)
		{
			return ContextRequired();
		}

		if (!await GoodsExistsAsync(database, scope, goodsId, cancellationToken))
		{
			return NotFound();
		}

		var file = await GoodsFiles(database, scope, goodsId).AsNoTracking()
			.SingleOrDefaultAsync(x => x.Id == fileId, cancellationToken);
		if (file is null)
		{
			return NotFound();
		}

		var content = await files.ReadAsync(database, scope.TenantId, scope.CompanyId, file.StoredFileId!.Value, cancellationToken);
		if (content is null)
		{
			return Problem(StatusCodes.Status503ServiceUnavailable, "file_unavailable", "فایل در دسترس نیست. به مدیر سیستم اطلاع دهید.");
		}

		httpContext.Response.Headers.XContentTypeOptions = "nosniff";
		// A small copy for the picture strip; a picture that cannot be read goes out as it is.
		if (thumb && file.IsImage && Infrastructure.Files.EmployeePhotoCompressor.Compress(content, GoodsThumbnailSide) is { } small)
		{
			return TypedResults.File(small.Content, small.ContentType);
		}

		// A picture is shown in the page, so it goes out as what its bytes are; anything else is only downloaded.
		return file.IsImage
			? TypedResults.File(content, Infrastructure.Files.FileContentRules.Detect(content))
			: TypedResults.File(content, "application/octet-stream", file.FileName);
	}

	private static async Task<IResult> UploadGoodsFileAsync(
		Guid goodsId, HttpContext httpContext, [FromServices] Data.DatabaseContext database,
		[FromServices] Infrastructure.Files.FileService files, [FromServices] TimeProvider timeProvider,
		CancellationToken cancellationToken)
	{
		if (Verified(httpContext) is not { } scope)
		{
			return ContextRequired();
		}

		var (request, bodyError) = await InventoryJsonBody.ReadAsync<UploadGoodsFileRequest>(httpContext, MaxAttachmentRequestBytes);
		if (request is null)
		{
			return httpContext.Request.ContentLength > MaxAttachmentRequestBytes ? AttachmentTooLarge() : bodyError!;
		}

		var fileName = StorageCenterRules.Clean(Path.GetFileName((request.Name ?? string.Empty).Replace('\\', '/')));
		if (fileName.Length is 0 or > 200 || fileName.Any(char.IsControl))
		{
			return GoodsInvalid("نام فایل معتبر نیست (حداکثر ۲۰۰ نویسه).");
		}

		var content = request.Content ?? [];
		if (content.Length == 0)
		{
			return GoodsInvalid("فایل خالی است.");
		}

		if (content.Length > MaxAttachmentBytes)
		{
			return AttachmentTooLarge();
		}

		var combination = CombinationKeyOf(request.Combination);
		if (combination is null)
		{
			return GoodsInvalid("ترکیب ویژگی معتبر نیست.");
		}

		var now = timeProvider.GetUtcNow().UtcDateTime;
		var uploadId = request.UploadId is { } given && given != Guid.Empty ? given : Guid.NewGuid();
		return await WriteGoodsAsync(database, scope, request.PeriodId, now, async _ =>
		{
			if (!await GoodsExistsAsync(database, scope, goodsId, cancellationToken))
			{
				return NotFound();
			}

			// A retry of an accepted upload changes nothing, even after that file was removed.
			if (await database.InventoryGoodsFiles.AnyAsync(x => x.Id == uploadId && x.CompanyId == scope.CompanyId
				&& x.TenantId == scope.TenantId && x.GoodsKey == goodsId, cancellationToken))
			{
				return null;
			}

			if (await database.InventoryGoodsFiles.AnyAsync(x => x.Id == uploadId, cancellationToken))
			{
				return UploadIdTaken();
			}

			if (Infrastructure.Files.FileContentRules.Reject(fileName, content) is { } refused)
			{
				return GoodsInvalid(refused);
			}

			var type = Infrastructure.Files.FileContentRules.Detect(content);
			if (request.IsImage && type is not ("image/png" or "image/jpeg" or "image/webp"))
			{
				return GoodsInvalid("تصویر کالا باید PNG، JPG یا WEBP باشد.");
			}

			// Replacing a file takes its place and its main mark in the same write, so nothing is lost when it fails.
			InventoryGoodsFile? replaced = null;
			if (request.Replaces is { } oldId)
			{
				replaced = await GoodsFiles(database, scope, goodsId).SingleOrDefaultAsync(
					x => x.Id == oldId && x.IsImage == request.IsImage && x.CombinationKey == combination, cancellationToken);
				if (replaced is null)
				{
					return GoodsRule("goods_file_gone", "فایلی که جایگزین می‌شود دیگر وجود ندارد.");
				}
			}

			var existing = await GoodsFiles(database, scope, goodsId)
				.Where(x => x.IsImage == request.IsImage && (!request.IsImage || x.CombinationKey == combination) && x.Id != request.Replaces)
				.CountAsync(cancellationToken);
			if (existing >= (request.IsImage ? MaxGoodsImages : MaxAttachments))
			{
				return GoodsRule("goods_file_limit", request.IsImage ? "حداکثر ۵ تصویر برای هر کالا یا ترکیب." : "حداکثر ۲۰ پیوست برای هر کالا.");
			}

			Infrastructure.Files.StagedFile staged;
			try
			{
				staged = await files.StageAsync(database, scope.TenantId, scope.CompanyId, scope.UserId, fileName,
					type, content, now, cancellationToken);
			}
			catch (Infrastructure.Files.FileStoreUnavailableException)
			{
				return Problem(StatusCodes.Status503ServiceUnavailable, "file_store_unavailable", "پوشهٔ فایل‌ها در دسترس نیست و چیزی ثبت نشد.");
			}

			// Unless the row is saved, leaving this block removes the written file again.
			using var stagedFile = staged;
			var primary = request.IsImage && (replaced?.IsPrimary ?? existing == 0);
			if (replaced is not null)
			{
				await Infrastructure.Files.FileService.ReleaseAsync(database, scope.TenantId, scope.CompanyId, replaced.StoredFileId,
					now, cancellationToken);
				replaced.StoredFileId = null;
				replaced.IsPrimary = false;
				AddHistory(database, httpContext, scope, GoodsItemEntity, goodsId, "GoodsFileRemoved", now,
					[new FieldChange(request.IsImage ? "تصویر" : "پیوست", replaced.FileName, string.Empty)]);
			}

			var file = new InventoryGoodsFile
			{
				TenantId = scope.TenantId,
				CompanyId = scope.CompanyId,
				GoodsKey = goodsId,
				CombinationKey = combination,
				IsImage = request.IsImage,
				IsPrimary = primary,
				FileName = fileName,
				Size = content.Length,
				StoredFileId = staged.File.Id,
				CreatedAtUtc = now,
				CreatedByUserId = scope.UserId,
			};
			file.SetId(uploadId);
			database.InventoryGoodsFiles.Add(file);
			AddHistory(database, httpContext, scope, GoodsItemEntity, goodsId, "GoodsFileAdded", now,
				[new FieldChange(request.IsImage ? "تصویر" : "پیوست", string.Empty, fileName)]);
			await database.SaveChangesAsync(cancellationToken);
			// From here only the commit is left; an unclear commit must never cost the file.
			staged.Keep();
			return null;
		}, cancellationToken);
	}

	private static async Task<IResult> SetPrimaryGoodsImageAsync(
		Guid goodsId, Guid fileId, HttpContext httpContext, [FromServices] Data.DatabaseContext database,
		[FromServices] TimeProvider timeProvider, CancellationToken cancellationToken)
	{
		if (Verified(httpContext) is not { } scope)
		{
			return ContextRequired();
		}

		var (request, bodyError) = await InventoryJsonBody.ReadAsync<PeriodRequest>(httpContext);
		if (request is null)
		{
			return bodyError!;
		}

		var now = timeProvider.GetUtcNow().UtcDateTime;
		return await WriteGoodsAsync(database, scope, request.PeriodId, now, async _ =>
		{
			if (!await GoodsExistsAsync(database, scope, goodsId, cancellationToken))
			{
				return NotFound();
			}

			var images = await GoodsFiles(database, scope, goodsId).Where(x => x.IsImage).ToListAsync(cancellationToken);
			var chosen = images.SingleOrDefault(x => x.Id == fileId);
			if (chosen is null)
			{
				return NotFound();
			}

			if (chosen.IsPrimary)
			{
				return null;
			}

			foreach (var image in images.Where(x => x.CombinationKey == chosen.CombinationKey))
			{
				image.IsPrimary = image.Id == fileId;
			}

			AddHistory(database, httpContext, scope, GoodsItemEntity, goodsId, "GoodsImageChosen", now,
				[new FieldChange("تصویر اصلی", string.Empty, chosen.FileName)]);
			return null;
		}, cancellationToken);
	}

	private static async Task<IResult> DeleteGoodsFileAsync(
		Guid goodsId, Guid fileId, HttpContext httpContext, [FromServices] Data.DatabaseContext database,
		[FromServices] TimeProvider timeProvider, CancellationToken cancellationToken)
	{
		if (Verified(httpContext) is not { } scope)
		{
			return ContextRequired();
		}

		var (request, bodyError) = await InventoryJsonBody.ReadAsync<PeriodRequest>(httpContext);
		if (request is null)
		{
			return bodyError!;
		}

		var now = timeProvider.GetUtcNow().UtcDateTime;
		return await WriteGoodsAsync(database, scope, request.PeriodId, now, async _ =>
		{
			if (!await GoodsExistsAsync(database, scope, goodsId, cancellationToken))
			{
				return NotFound();
			}

			var file = await database.InventoryGoodsFiles.SingleOrDefaultAsync(x => x.Id == fileId
				&& x.CompanyId == scope.CompanyId && x.TenantId == scope.TenantId && x.GoodsKey == goodsId, cancellationToken);
			if (file is null)
			{
				return NotFound();
			}

			// Sent again after its answer was lost: it was here and is gone, which is what was asked for.
			if (file.StoredFileId is null)
			{
				return null;
			}

			await Infrastructure.Files.FileService.ReleaseAsync(database, scope.TenantId, scope.CompanyId, file.StoredFileId,
				now, cancellationToken);
			var wasPrimary = file.IsPrimary;
			file.StoredFileId = null;
			file.IsPrimary = false;
			AddHistory(database, httpContext, scope, GoodsItemEntity, goodsId, "GoodsFileRemoved", now,
				[new FieldChange(file.IsImage ? "تصویر" : "پیوست", file.FileName, string.Empty)]);
			if (wasPrimary && await GoodsFiles(database, scope, goodsId)
				.Where(x => x.IsImage && x.CombinationKey == file.CombinationKey && x.Id != fileId)
				.OrderBy(x => x.CreatedAtUtc).FirstOrDefaultAsync(cancellationToken) is { } next)
			{
				next.IsPrimary = true;
			}

			return null;
		}, cancellationToken);
	}

	/// <summary>The stored form of a combination, or null when what was sent is not a short list of ids.</summary>
	private static string? CombinationKeyOf(List<Guid>? values) =>
		values is null or { Count: 0 } ? string.Empty
		: values.Count > 10 || values.Contains(Guid.Empty) || values.Distinct().Count() != values.Count ? null
		: string.Join(',', values.Select(x => x.ToString()).Order(StringComparer.Ordinal));
}

public sealed record UploadGoodsFileRequest(
	Guid PeriodId, string? Name, byte[]? Content, bool IsImage, List<Guid>? Combination = null, Guid? UploadId = null,
	Guid? Replaces = null);

public sealed record GoodsFileRow(Guid Id, string Name, int Size, bool IsImage, bool IsPrimary, string Combination);
