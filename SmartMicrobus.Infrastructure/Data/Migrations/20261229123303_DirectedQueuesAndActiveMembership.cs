using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SmartMicrobus.Infrastructure.Data.Migrations
{
    /// <inheritdoc />
    public partial class DirectedQueuesAndActiveMembership : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Refuse ambiguous input before changing order or adding filtered unique indexes.
            migrationBuilder.Sql("""
                IF EXISTS (SELECT 1 FROM dbo.Routes WHERE FromStationId = ToStationId)
                    THROW 51100, 'Resolve routes with identical endpoints before migrating.', 1;
                IF EXISTS (SELECT 1 FROM dbo.Queues q JOIN dbo.Routes r ON r.Id = q.RouteId
                           WHERE q.StationId <> r.FromStationId)
                    THROW 51101, 'Resolve non-origin queues before migrating.', 1;
                IF EXISTS (SELECT 1 FROM dbo.QueueItems
                           WHERE Status NOT IN (1,2,3,4)
                              OR (Status IN (1,2) AND (LeftAt IS NOT NULL OR Position <= 0))
                              OR (Status IN (3,4) AND LeftAt IS NULL))
                    THROW 51102, 'Resolve inconsistent queue membership before migrating.', 1;
                IF EXISTS (SELECT 1 FROM dbo.QueueItems WHERE Status IN (1,2) AND LeftAt IS NULL
                           GROUP BY DriverId HAVING COUNT(*) > 1)
                    THROW 51103, 'Resolve duplicate active drivers before migrating.', 1;
                IF EXISTS (SELECT 1 FROM dbo.QueueItems WHERE Status IN (1,2) AND LeftAt IS NULL
                           GROUP BY MicrobusId HAVING COUNT(*) > 1)
                    THROW 51104, 'Resolve duplicate active vehicles before migrating.', 1;
                IF EXISTS (SELECT 1 FROM dbo.QueueItems WHERE Status IN (1,2) AND LeftAt IS NULL
                           GROUP BY QueueId, Position HAVING COUNT(*) > 1)
                    THROW 51105, 'Resolve tied queue positions before migrating.', 1;
                """);

            migrationBuilder.DropIndex(
                name: "IX_QueueItems_DriverId",
                table: "QueueItems");

            migrationBuilder.DropIndex(
                name: "IX_QueueItems_MicrobusId",
                table: "QueueItems");

            migrationBuilder.DropIndex(
                name: "IX_QueueItems_QueueId",
                table: "QueueItems");

            migrationBuilder.AddColumn<long>(
                name: "NextSequence",
                table: "Queues",
                type: "bigint",
                nullable: false,
                defaultValue: 1L);

            migrationBuilder.AlterColumn<long>(
                name: "Position",
                table: "QueueItems",
                type: "bigint",
                nullable: false,
                oldClrType: typeof(int),
                oldType: "int");

            migrationBuilder.Sql("""
                INSERT dbo.Queues (Id, StationId, RouteId, NextSequence)
                SELECT NEWID(), r.FromStationId, r.Id, 1
                FROM dbo.Routes r
                WHERE NOT EXISTS (SELECT 1 FROM dbo.Queues q
                                  WHERE q.RouteId = r.Id AND q.StationId = r.FromStationId);

                UPDATE q SET NextSequence = COALESCE(a.LastSequence, 0) + 1
                FROM dbo.Queues q
                LEFT JOIN (SELECT QueueId, MAX(Position) AS LastSequence
                           FROM dbo.QueueItems WHERE Status IN (1,2) AND LeftAt IS NULL
                           GROUP BY QueueId) a ON a.QueueId = q.Id;
                """);

            migrationBuilder.CreateIndex(
                name: "IX_QueueItems_Active_DriverId",
                table: "QueueItems",
                column: "DriverId",
                unique: true,
                filter: "[LeftAt] IS NULL AND [Status] IN (1, 2)");

            migrationBuilder.CreateIndex(
                name: "IX_QueueItems_Active_MicrobusId",
                table: "QueueItems",
                column: "MicrobusId",
                unique: true,
                filter: "[LeftAt] IS NULL AND [Status] IN (1, 2)");

            migrationBuilder.CreateIndex(
                name: "IX_QueueItems_Active_QueueId_Position",
                table: "QueueItems",
                columns: new[] { "QueueId", "Position" },
                unique: true,
                filter: "[LeftAt] IS NULL AND [Status] IN (1, 2)");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_QueueItems_Active_DriverId",
                table: "QueueItems");

            migrationBuilder.DropIndex(
                name: "IX_QueueItems_Active_MicrobusId",
                table: "QueueItems");

            migrationBuilder.DropIndex(
                name: "IX_QueueItems_Active_QueueId_Position",
                table: "QueueItems");

            migrationBuilder.DropColumn(
                name: "NextSequence",
                table: "Queues");

            migrationBuilder.AlterColumn<int>(
                name: "Position",
                table: "QueueItems",
                type: "int",
                nullable: false,
                oldClrType: typeof(long),
                oldType: "bigint");

            migrationBuilder.CreateIndex(
                name: "IX_QueueItems_DriverId",
                table: "QueueItems",
                column: "DriverId");

            migrationBuilder.CreateIndex(
                name: "IX_QueueItems_MicrobusId",
                table: "QueueItems",
                column: "MicrobusId");

            migrationBuilder.CreateIndex(
                name: "IX_QueueItems_QueueId",
                table: "QueueItems",
                column: "QueueId");
        }
    }
}
