using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SmartMicrobus.Infrastructure.Data.Migrations
{
    /// <inheritdoc />
    public partial class TripSpecificDeadlines : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                IF EXISTS (SELECT DriverId FROM dbo.Trips WHERE Status = 1 GROUP BY DriverId HAVING COUNT(*) > 1)
                    THROW 51106, 'Resolve multiple started trips for the same driver before migrating.', 1;
                IF EXISTS (SELECT MicrobusId FROM dbo.Trips WHERE Status = 1 GROUP BY MicrobusId HAVING COUNT(*) > 1)
                    THROW 51107, 'Resolve multiple started trips for the same vehicle before migrating.', 1;
                """);

            migrationBuilder.AddColumn<string>(
                name: "CompletionReason",
                table: "Trips",
                type: "nvarchar(32)",
                maxLength: 32,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "ExpectedEndAt",
                table: "Trips",
                type: "datetimeoffset",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "OverdueAt",
                table: "Trips",
                type: "datetimeoffset",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ScheduledJobId",
                table: "Trips",
                type: "nvarchar(128)",
                maxLength: 128,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_Trips_Started_DriverId",
                table: "Trips",
                column: "DriverId",
                unique: true,
                filter: "[Status] = 1");

            migrationBuilder.CreateIndex(
                name: "IX_Trips_Started_MicrobusId",
                table: "Trips",
                column: "MicrobusId",
                unique: true,
                filter: "[Status] = 1");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Trips_Started_DriverId",
                table: "Trips");

            migrationBuilder.DropIndex(
                name: "IX_Trips_Started_MicrobusId",
                table: "Trips");

            migrationBuilder.DropColumn(
                name: "CompletionReason",
                table: "Trips");

            migrationBuilder.DropColumn(
                name: "ExpectedEndAt",
                table: "Trips");

            migrationBuilder.DropColumn(
                name: "OverdueAt",
                table: "Trips");

            migrationBuilder.DropColumn(
                name: "ScheduledJobId",
                table: "Trips");
        }
    }
}
