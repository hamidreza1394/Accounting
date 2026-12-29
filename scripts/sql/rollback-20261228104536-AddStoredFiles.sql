-- Reverses migration 20261228104536_AddStoredFiles so that the previous version can start again (D-177).
-- Run only after: a backup of the database and the files folder, a stopped service, and
-- `dotnet Server.dll --files restore-content --confirm-backup` with no failed or skipped item.
-- It drops StoredFiles and the StoredFileId columns. It refuses when a file exists only on disk.
SET XACT_ABORT ON;
IF EXISTS (SELECT 1 FROM [StorageCenterAttachments] WHERE [StoredFileId] IS NOT NULL AND DATALENGTH([Content]) = 0)
    OR EXISTS (SELECT 1 FROM [WarehouseAttachments] WHERE [StoredFileId] IS NOT NULL AND DATALENGTH([Content]) = 0)
    OR EXISTS (SELECT 1 FROM [UnitOfMeasureAttachments] WHERE [StoredFileId] IS NOT NULL AND DATALENGTH([Content]) = 0)
    OR EXISTS (SELECT 1 FROM [CompanyEmployeePhotos] WHERE [StoredFileId] IS NOT NULL AND DATALENGTH([Content]) = 0)
    THROW 51300, N'Some files exist only on disk. Run restore-content first.', 1;

BEGIN TRANSACTION;
ALTER TABLE [CompanyEmployeePhotos] DROP CONSTRAINT [FK_CompanyEmployeePhotos_StoredFiles_TenantId_CompanyId_StoredFileId];

ALTER TABLE [StorageCenterAttachments] DROP CONSTRAINT [FK_StorageCenterAttachments_StoredFiles_TenantId_CompanyId_StoredFileId];

ALTER TABLE [UnitOfMeasureAttachments] DROP CONSTRAINT [FK_UnitOfMeasureAttachments_StoredFiles_TenantId_CompanyId_StoredFileId];

ALTER TABLE [WarehouseAttachments] DROP CONSTRAINT [FK_WarehouseAttachments_StoredFiles_TenantId_CompanyId_StoredFileId];

DROP TABLE [StoredFiles];

DROP INDEX [IX_WarehouseAttachments_TenantId_CompanyId_StoredFileId] ON [WarehouseAttachments];

DROP INDEX [IX_UnitOfMeasureAttachments_TenantId_CompanyId_StoredFileId] ON [UnitOfMeasureAttachments];

DROP INDEX [IX_StorageCenterAttachments_TenantId_CompanyId_StoredFileId] ON [StorageCenterAttachments];

DROP INDEX [IX_CompanyEmployeePhotos_TenantId_CompanyId_StoredFileId] ON [CompanyEmployeePhotos];

DECLARE @var nvarchar(max);
SELECT @var = QUOTENAME([d].[name])
FROM [sys].[default_constraints] [d]
INNER JOIN [sys].[columns] [c] ON [d].[parent_column_id] = [c].[column_id] AND [d].[parent_object_id] = [c].[object_id]
WHERE ([d].[parent_object_id] = OBJECT_ID(N'[WarehouseAttachments]') AND [c].[name] = N'StoredFileId');
IF @var IS NOT NULL EXEC(N'ALTER TABLE [WarehouseAttachments] DROP CONSTRAINT ' + @var + ';');
ALTER TABLE [WarehouseAttachments] DROP COLUMN [StoredFileId];

DECLARE @var1 nvarchar(max);
SELECT @var1 = QUOTENAME([d].[name])
FROM [sys].[default_constraints] [d]
INNER JOIN [sys].[columns] [c] ON [d].[parent_column_id] = [c].[column_id] AND [d].[parent_object_id] = [c].[object_id]
WHERE ([d].[parent_object_id] = OBJECT_ID(N'[UnitOfMeasureAttachments]') AND [c].[name] = N'StoredFileId');
IF @var1 IS NOT NULL EXEC(N'ALTER TABLE [UnitOfMeasureAttachments] DROP CONSTRAINT ' + @var1 + ';');
ALTER TABLE [UnitOfMeasureAttachments] DROP COLUMN [StoredFileId];

DECLARE @var2 nvarchar(max);
SELECT @var2 = QUOTENAME([d].[name])
FROM [sys].[default_constraints] [d]
INNER JOIN [sys].[columns] [c] ON [d].[parent_column_id] = [c].[column_id] AND [d].[parent_object_id] = [c].[object_id]
WHERE ([d].[parent_object_id] = OBJECT_ID(N'[StorageCenterAttachments]') AND [c].[name] = N'StoredFileId');
IF @var2 IS NOT NULL EXEC(N'ALTER TABLE [StorageCenterAttachments] DROP CONSTRAINT ' + @var2 + ';');
ALTER TABLE [StorageCenterAttachments] DROP COLUMN [StoredFileId];

DECLARE @var3 nvarchar(max);
SELECT @var3 = QUOTENAME([d].[name])
FROM [sys].[default_constraints] [d]
INNER JOIN [sys].[columns] [c] ON [d].[parent_column_id] = [c].[column_id] AND [d].[parent_object_id] = [c].[object_id]
WHERE ([d].[parent_object_id] = OBJECT_ID(N'[CompanyEmployeePhotos]') AND [c].[name] = N'StoredFileId');
IF @var3 IS NOT NULL EXEC(N'ALTER TABLE [CompanyEmployeePhotos] DROP CONSTRAINT ' + @var3 + ';');
ALTER TABLE [CompanyEmployeePhotos] DROP COLUMN [StoredFileId];

DELETE FROM [__EFMigrationsHistory]
WHERE [MigrationId] = N'20261228104536_AddStoredFiles';

COMMIT;
