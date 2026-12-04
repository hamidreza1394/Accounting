using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Data.Migrations
{
    /// <summary>
    /// Seeds the business profile permissions (S3-1) into the shared company-role catalog.
    /// No roles are granted permissions by this migration; the insert is a no-op when the code
    /// already exists, so existing rows (for example renamed by an administrator) are never touched.
    /// </summary>
    public partial class SeedTradeBusinessProfilePermissions : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("IF NOT EXISTS (SELECT 1 FROM [PermissionDefinitions] WHERE [Code] = 'trade.form.business-profile.view') INSERT INTO [PermissionDefinitions] ([Id], [Code], [Name], [Description], [Ordering], [InsertDateTime]) VALUES ('f47a2026-1031-4d00-8000-000000000047', 'trade.form.business-profile.view', N'مشاهده پروفایل فعالیت بازرگانی', N'اجازه مشاهده پروفایل فعالیت بازرگانی و تاریخچهٔ نسخه‌های آن در ماژول بازرگانی خارجی.', 20046, SYSDATETIME());");
            migrationBuilder.Sql("IF NOT EXISTS (SELECT 1 FROM [PermissionDefinitions] WHERE [Code] = 'trade.form.business-profile.create') INSERT INTO [PermissionDefinitions] ([Id], [Code], [Name], [Description], [Ordering], [InsertDateTime]) VALUES ('f47a2026-1031-4d00-8000-000000000048', 'trade.form.business-profile.create', N'انتشار نسخهٔ پروفایل فعالیت بازرگانی', N'اجازه انتشار نسخهٔ جدید پروفایل فعالیت بازرگانی در ماژول بازرگانی خارجی؛ نسخهٔ منتشرشده تغییرناپذیر است.', 20047, SYSDATETIME());");
        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DELETE FROM [PermissionDefinitions] WHERE (([Id] = 'f47a2026-1031-4d00-8000-000000000047' AND [Code] = 'trade.form.business-profile.view') OR ([Id] = 'f47a2026-1031-4d00-8000-000000000048' AND [Code] = 'trade.form.business-profile.create')) AND NOT EXISTS (SELECT 1 FROM [CompanyRolePermissions] WHERE [CompanyRolePermissions].[PermissionId] = [PermissionDefinitions].[Id]);");
        }
    }
}
