using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SmartMicrobus.Infrastructure.Data.Migrations
{
    /// <inheritdoc />
    public partial class StationOwnership : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // No historical source identifies the owning station. Existing rows require a verified mapping.
            migrationBuilder.AddColumn<Guid>(
                name: "StationId",
                table: "Microbuses",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "StationId",
                table: "Drivers",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "StationId",
                table: "DriverReports",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_Microbuses_StationId",
                table: "Microbuses",
                column: "StationId");

            migrationBuilder.CreateIndex(
                name: "IX_Drivers_StationId",
                table: "Drivers",
                column: "StationId");

            migrationBuilder.CreateIndex(
                name: "IX_DriverReports_StationId",
                table: "DriverReports",
                column: "StationId");

            migrationBuilder.AddForeignKey(
                name: "FK_DriverReports_Stations_StationId",
                table: "DriverReports",
                column: "StationId",
                principalTable: "Stations",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_Drivers_Stations_StationId",
                table: "Drivers",
                column: "StationId",
                principalTable: "Stations",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_Microbuses_Stations_StationId",
                table: "Microbuses",
                column: "StationId",
                principalTable: "Stations",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                IF EXISTS (SELECT 1 FROM dbo.DriverReports WHERE StationId IS NOT NULL)
                    OR EXISTS (SELECT 1 FROM dbo.Drivers WHERE StationId IS NOT NULL)
                    OR EXISTS (SELECT 1 FROM dbo.Microbuses WHERE StationId IS NOT NULL)
                    THROW 51011, 'Rollback would discard station ownership. Restore a verified backup instead.', 1;
                """);

            migrationBuilder.DropForeignKey(
                name: "FK_DriverReports_Stations_StationId",
                table: "DriverReports");

            migrationBuilder.DropForeignKey(
                name: "FK_Drivers_Stations_StationId",
                table: "Drivers");

            migrationBuilder.DropForeignKey(
                name: "FK_Microbuses_Stations_StationId",
                table: "Microbuses");

            migrationBuilder.DropIndex(
                name: "IX_Microbuses_StationId",
                table: "Microbuses");

            migrationBuilder.DropIndex(
                name: "IX_Drivers_StationId",
                table: "Drivers");

            migrationBuilder.DropIndex(
                name: "IX_DriverReports_StationId",
                table: "DriverReports");

            migrationBuilder.DropColumn(
                name: "StationId",
                table: "Microbuses");

            migrationBuilder.DropColumn(
                name: "StationId",
                table: "Drivers");

            migrationBuilder.DropColumn(
                name: "StationId",
                table: "DriverReports");
        }
    }
}
