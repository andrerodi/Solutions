using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AndRod.Solutions.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddRouteSources : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "RouteSources",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    SourceId = table.Column<Guid>(type: "TEXT", nullable: false),
                    RouteId = table.Column<Guid>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RouteSources", x => x.Id);
                    table.ForeignKey(
                        name: "FK_RouteSources_DataSources_SourceId",
                        column: x => x.SourceId,
                        principalTable: "DataSources",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_RouteSources_Routes_RouteId",
                        column: x => x.RouteId,
                        principalTable: "Routes",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_RouteSources_RouteId_SourceId",
                table: "RouteSources",
                columns: new[] { "RouteId", "SourceId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_RouteSources_SourceId",
                table: "RouteSources",
                column: "SourceId");

            // Every route has exactly one source at this point, so the route id doubles as the row id.
            migrationBuilder.Sql("INSERT INTO RouteSources (Id, RouteId, SourceId) SELECT Id, Id, SourceId FROM Routes;");

            migrationBuilder.DropForeignKey(
                name: "FK_Routes_DataSources_SourceId",
                table: "Routes");

            migrationBuilder.DropIndex(
                name: "IX_Routes_SourceId",
                table: "Routes");

            migrationBuilder.DropColumn(
                name: "SourceId",
                table: "Routes");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "SourceId",
                table: "Routes",
                type: "TEXT",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"));

            // Routes with several sources keep only one of them.
            migrationBuilder.Sql(
                "UPDATE Routes SET SourceId = (SELECT SourceId FROM RouteSources WHERE RouteId = Routes.Id LIMIT 1);");

            migrationBuilder.CreateIndex(
                name: "IX_Routes_SourceId",
                table: "Routes",
                column: "SourceId");

            migrationBuilder.AddForeignKey(
                name: "FK_Routes_DataSources_SourceId",
                table: "Routes",
                column: "SourceId",
                principalTable: "DataSources",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.DropTable(
                name: "RouteSources");
        }
    }
}
