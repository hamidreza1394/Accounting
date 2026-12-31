using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Data.Migrations
{
    /// <inheritdoc />
    public partial class AddInventoryAttributeValueDetails : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "ExternalCode",
                table: "InventoryAttributeValues",
                type: "nvarchar(50)",
                maxLength: 50,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<bool>(
                name: "GroupByUser",
                table: "InventoryAttributeValues",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "IsGroup",
                table: "InventoryAttributeValues",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "LatinTitle",
                table: "InventoryAttributeValues",
                type: "nvarchar(100)",
                maxLength: 100,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "Note",
                table: "InventoryAttributeValues",
                type: "nvarchar(1000)",
                maxLength: 1000,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<Guid>(
                name: "ParentId",
                table: "InventoryAttributeValues",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "Status",
                table: "InventoryAttributeValues",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.Sql("IF NOT EXISTS (SELECT 1 FROM [PermissionDefinitions] WHERE [Code] = 'inventory.attributes.view') INSERT INTO [PermissionDefinitions] ([Id], [Code], [Name], [Description], [Ordering], [InsertDateTime]) VALUES ('f47a2026-1230-4d00-8000-000000000011', 'inventory.attributes.view', N'مشاهده ویژگی‌های کالا', N'اجازه مشاهده مقدارهای ویژگی و سوابق آن‌ها.', 30027, SYSDATETIME());");
            migrationBuilder.Sql("IF NOT EXISTS (SELECT 1 FROM [PermissionDefinitions] WHERE [Code] = 'inventory.attributes.create') INSERT INTO [PermissionDefinitions] ([Id], [Code], [Name], [Description], [Ordering], [InsertDateTime]) VALUES ('f47a2026-1230-4d00-8000-000000000012', 'inventory.attributes.create', N'تعریف ویژگی کالا', N'اجازه تعریف مقدار ویژگی.', 30028, SYSDATETIME());");
            migrationBuilder.Sql("IF NOT EXISTS (SELECT 1 FROM [PermissionDefinitions] WHERE [Code] = 'inventory.attributes.edit') INSERT INTO [PermissionDefinitions] ([Id], [Code], [Name], [Description], [Ordering], [InsertDateTime]) VALUES ('f47a2026-1230-4d00-8000-000000000013', 'inventory.attributes.edit', N'ویرایش ویژگی کالا', N'اجازه ویرایش مقدار ویژگی.', 30029, SYSDATETIME());");
            migrationBuilder.Sql("IF NOT EXISTS (SELECT 1 FROM [PermissionDefinitions] WHERE [Code] = 'inventory.attributes.deactivate') INSERT INTO [PermissionDefinitions] ([Id], [Code], [Name], [Description], [Ordering], [InsertDateTime]) VALUES ('f47a2026-1230-4d00-8000-000000000014', 'inventory.attributes.deactivate', N'تغییر وضعیت ویژگی کالا', N'اجازه فعال، معلق یا غیرفعال کردن مقدار ویژگی.', 30030, SYSDATETIME());");
            migrationBuilder.Sql("IF NOT EXISTS (SELECT 1 FROM [PermissionDefinitions] WHERE [Code] = 'inventory.attributes.delete') INSERT INTO [PermissionDefinitions] ([Id], [Code], [Name], [Description], [Ordering], [InsertDateTime]) VALUES ('f47a2026-1230-4d00-8000-000000000015', 'inventory.attributes.delete', N'حذف ویژگی کالا', N'اجازه حذف مقدار ویژگی استفاده‌نشده.', 30031, SYSDATETIME());");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DELETE FROM [PermissionDefinitions] WHERE [Id] IN ('f47a2026-1230-4d00-8000-000000000011', 'f47a2026-1230-4d00-8000-000000000012', 'f47a2026-1230-4d00-8000-000000000013', 'f47a2026-1230-4d00-8000-000000000014', 'f47a2026-1230-4d00-8000-000000000015') AND NOT EXISTS (SELECT 1 FROM [CompanyRolePermissions] WHERE [CompanyRolePermissions].[PermissionId] = [PermissionDefinitions].[Id]);");

            migrationBuilder.DropColumn(
                name: "Status",
                table: "InventoryAttributeValues");

            migrationBuilder.DropColumn(
                name: "ParentId",
                table: "InventoryAttributeValues");

            migrationBuilder.DropColumn(
                name: "Note",
                table: "InventoryAttributeValues");

            migrationBuilder.DropColumn(
                name: "LatinTitle",
                table: "InventoryAttributeValues");

            migrationBuilder.DropColumn(
                name: "IsGroup",
                table: "InventoryAttributeValues");

            migrationBuilder.DropColumn(
                name: "GroupByUser",
                table: "InventoryAttributeValues");

            migrationBuilder.DropColumn(
                name: "ExternalCode",
                table: "InventoryAttributeValues");
        }
    }
}
