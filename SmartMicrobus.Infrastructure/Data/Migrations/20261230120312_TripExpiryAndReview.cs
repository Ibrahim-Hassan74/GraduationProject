using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SmartMicrobus.Infrastructure.Data.Migrations
{
    /// <inheritdoc />
    public partial class TripExpiryAndReview : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "ExpiresAt",
                table: "Trips",
                type: "datetimeoffset",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "ExtendedAt",
                table: "Trips",
                type: "datetimeoffset",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "ExtendedBy",
                table: "Trips",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "ExtensionMinutes",
                table: "Trips",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ExtensionReason",
                table: "Trips",
                type: "nvarchar(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "ReminderSentAt",
                table: "Trips",
                type: "datetimeoffset",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ReviewReason",
                table: "Trips",
                type: "nvarchar(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "ReviewedAt",
                table: "Trips",
                type: "datetimeoffset",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "ReviewedBy",
                table: "Trips",
                type: "uniqueidentifier",
                nullable: true);

            // Keep legacy ETAs unknown. Give those operators a review window from cutover.
            // For T6 trips use the original timestamps, independent of later route changes.
            migrationBuilder.Sql("""
                UPDATE dbo.Trips
                SET ExpiresAt = CASE
                    WHEN ExpectedEndAt IS NULL THEN DATEADD(hour, 2, SYSUTCDATETIME())
                    WHEN ExpectedEndAt <= DATEADD(hour, 2, StartedAt) THEN DATEADD(hour, 2, ExpectedEndAt)
                    ELSE DATEADD(nanosecond, DATEPART(nanosecond, ExpectedEndAt) - DATEPART(nanosecond, StartedAt),
                        DATEADD(second, DATEDIFF(second, StartedAt, ExpectedEndAt), ExpectedEndAt))
                    END
                WHERE Status = 1;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                IF EXISTS (SELECT 1 FROM dbo.Trips WHERE Status = 4 OR ReviewedAt IS NOT NULL OR ExtendedAt IS NOT NULL)
                    THROW 51010, 'Restore the verified backup to preserve trip expiry and manager audit records.', 1;
                """);

            migrationBuilder.DropColumn(
                name: "ExpiresAt",
                table: "Trips");

            migrationBuilder.DropColumn(
                name: "ExtendedAt",
                table: "Trips");

            migrationBuilder.DropColumn(
                name: "ExtendedBy",
                table: "Trips");

            migrationBuilder.DropColumn(
                name: "ExtensionMinutes",
                table: "Trips");

            migrationBuilder.DropColumn(
                name: "ExtensionReason",
                table: "Trips");

            migrationBuilder.DropColumn(
                name: "ReminderSentAt",
                table: "Trips");

            migrationBuilder.DropColumn(
                name: "ReviewReason",
                table: "Trips");

            migrationBuilder.DropColumn(
                name: "ReviewedAt",
                table: "Trips");

            migrationBuilder.DropColumn(
                name: "ReviewedBy",
                table: "Trips");
        }
    }
}
