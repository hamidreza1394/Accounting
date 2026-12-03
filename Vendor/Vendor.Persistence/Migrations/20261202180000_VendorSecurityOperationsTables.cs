using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Faranou.Vendor.Persistence.Migrations
{
    /// <summary>
    /// Additive tables for Vendor security and operational capabilities:
    /// progressive account lockout history, server-side active sessions, salted one-time
    /// recovery challenges, Data-Protected SMTP settings, and secret-free email delivery logs.
    /// </summary>
    public partial class VendorSecurityOperationsTables : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "VendorAccountLockoutEvents",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    UserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    UserNameSnapshot = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: false),
                    ReasonCode = table.Column<string>(type: "varchar(64)", unicode: false, maxLength: 64, nullable: false),
                    AuthMethod = table.Column<string>(type: "varchar(32)", unicode: false, maxLength: 32, nullable: false),
                    FailedAttemptCount = table.Column<int>(type: "int", nullable: false),
                    ProgressiveLevel = table.Column<int>(type: "int", nullable: false),
                    StartedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    EndsAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    DurationSeconds = table.Column<int>(type: "int", nullable: false),
                    ClientIpMasked = table.Column<string>(type: "varchar(64)", unicode: false, maxLength: 64, nullable: true),
                    DeviceSummary = table.Column<string>(type: "nvarchar(160)", maxLength: 160, nullable: true),
                    UnlockedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    UnlockedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    UnlockMethod = table.Column<string>(type: "varchar(32)", unicode: false, maxLength: 32, nullable: true),
                    UnlockReason = table.Column<string>(type: "nvarchar(300)", maxLength: 300, nullable: true),
                    AuditEventId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_VendorAccountLockoutEvents", x => x.Id);
                    table.ForeignKey(
                        name: "FK_VendorAccountLockoutEvents_VendorAdminUsers_UserId",
                        column: x => x.UserId,
                        principalTable: "VendorAdminUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "VendorAdminSessions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    UserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    AuthMethod = table.Column<string>(type: "varchar(32)", unicode: false, maxLength: 32, nullable: false),
                    ClientIpMasked = table.Column<string>(type: "varchar(64)", unicode: false, maxLength: 64, nullable: true),
                    BrowserSummary = table.Column<string>(type: "nvarchar(160)", maxLength: 160, nullable: true),
                    CreatedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false, defaultValueSql: "CONVERT(datetimeoffset, SYSUTCDATETIME())"),
                    LastSeenAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    ExpiresAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    RevokedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    RevokedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    RevokeReason = table.Column<string>(type: "varchar(64)", unicode: false, maxLength: 64, nullable: true),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_VendorAdminSessions", x => x.Id);
                    table.ForeignKey(
                        name: "FK_VendorAdminSessions_VendorAdminUsers_UserId",
                        column: x => x.UserId,
                        principalTable: "VendorAdminUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "VendorEmailDeliveryLogs",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CreatedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false, defaultValueSql: "CONVERT(datetimeoffset, SYSUTCDATETIME())"),
                    Category = table.Column<string>(type: "varchar(40)", unicode: false, maxLength: 40, nullable: false),
                    RecipientMasked = table.Column<string>(type: "nvarchar(160)", maxLength: 160, nullable: false),
                    Status = table.Column<string>(type: "varchar(24)", unicode: false, maxLength: 24, nullable: false),
                    DurationMs = table.Column<int>(type: "int", nullable: false),
                    ErrorCode = table.Column<string>(type: "varchar(120)", unicode: false, maxLength: 120, nullable: true),
                    TriggeredByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    CorrelationId = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_VendorEmailDeliveryLogs", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "VendorRecoveryChallenges",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    UserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Channel = table.Column<string>(type: "varchar(32)", unicode: false, maxLength: 32, nullable: false),
                    CodeHashSha256 = table.Column<string>(type: "char(64)", unicode: false, fixedLength: true, maxLength: 64, nullable: false),
                    CodeSaltHex = table.Column<string>(type: "char(64)", unicode: false, fixedLength: true, maxLength: 64, nullable: false),
                    IssuedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false, defaultValueSql: "CONVERT(datetimeoffset, SYSUTCDATETIME())"),
                    ExpiresAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    AttemptCount = table.Column<int>(type: "int", nullable: false),
                    MaxAttempts = table.Column<int>(type: "int", nullable: false),
                    ConsumedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    RevokedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    ClientIpMasked = table.Column<string>(type: "varchar(64)", unicode: false, maxLength: 64, nullable: true),
                    AuditEventId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_VendorRecoveryChallenges", x => x.Id);
                    table.ForeignKey(
                        name: "FK_VendorRecoveryChallenges_VendorAdminUsers_UserId",
                        column: x => x.UserId,
                        principalTable: "VendorAdminUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "VendorSmtpConfigurations",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ConfigKey = table.Column<string>(type: "varchar(32)", unicode: false, maxLength: 32, nullable: false),
                    Enabled = table.Column<bool>(type: "bit", nullable: false),
                    SmtpHost = table.Column<string>(type: "nvarchar(255)", maxLength: 255, nullable: false),
                    SmtpPort = table.Column<int>(type: "int", nullable: false),
                    SecurityMode = table.Column<string>(type: "varchar(32)", unicode: false, maxLength: 32, nullable: false),
                    UserName = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: true),
                    ProtectedPassword = table.Column<string>(type: "nvarchar(1024)", maxLength: 1024, nullable: true),
                    FromAddress = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: false),
                    FromDisplayName = table.Column<string>(type: "nvarchar(120)", maxLength: 120, nullable: false),
                    TimeoutSeconds = table.Column<int>(type: "int", nullable: false),
                    UpdatedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    UpdatedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_VendorSmtpConfigurations", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_VendorAccountLockoutEvents_StartedAtUtc",
                table: "VendorAccountLockoutEvents",
                column: "StartedAtUtc");

            migrationBuilder.CreateIndex(
                name: "IX_VendorAccountLockoutEvents_UserId",
                table: "VendorAccountLockoutEvents",
                column: "UserId");

            migrationBuilder.CreateIndex(
                name: "IX_VendorAccountLockoutEvents_UserId_StartedAtUtc",
                table: "VendorAccountLockoutEvents",
                columns: new[] { "UserId", "StartedAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_VendorAdminSessions_UserId",
                table: "VendorAdminSessions",
                column: "UserId");

            migrationBuilder.CreateIndex(
                name: "IX_VendorAdminSessions_UserId_RevokedAtUtc_ExpiresAtUtc",
                table: "VendorAdminSessions",
                columns: new[] { "UserId", "RevokedAtUtc", "ExpiresAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_VendorEmailDeliveryLogs_Category",
                table: "VendorEmailDeliveryLogs",
                column: "Category");

            migrationBuilder.CreateIndex(
                name: "IX_VendorEmailDeliveryLogs_CreatedAtUtc",
                table: "VendorEmailDeliveryLogs",
                column: "CreatedAtUtc");

            migrationBuilder.CreateIndex(
                name: "IX_VendorRecoveryChallenges_UserId",
                table: "VendorRecoveryChallenges",
                column: "UserId");

            migrationBuilder.CreateIndex(
                name: "IX_VendorRecoveryChallenges_UserId_Channel_ConsumedAtUtc_RevokedAtUtc",
                table: "VendorRecoveryChallenges",
                columns: new[] { "UserId", "Channel", "ConsumedAtUtc", "RevokedAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_VendorSmtpConfigurations_ConfigKey",
                table: "VendorSmtpConfigurations",
                column: "ConfigKey",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "VendorAccountLockoutEvents");

            migrationBuilder.DropTable(
                name: "VendorAdminSessions");

            migrationBuilder.DropTable(
                name: "VendorEmailDeliveryLogs");

            migrationBuilder.DropTable(
                name: "VendorRecoveryChallenges");

            migrationBuilder.DropTable(
                name: "VendorSmtpConfigurations");
        }
    }
}
