using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AndRod.Solutions.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class InitialCreate : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "DataSources",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    Name = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    SourceType = table.Column<string>(type: "TEXT", maxLength: 13, nullable: false),
                    Version = table.Column<long>(type: "INTEGER", nullable: false),
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DataSources", x => x.Id);
                }
            );

            migrationBuilder.CreateTable(
                name: "DataTargets",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    Name = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    TargetType = table.Column<string>(type: "TEXT", maxLength: 13, nullable: false),
                    Version = table.Column<long>(type: "INTEGER", nullable: false),
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DataTargets", x => x.Id);
                }
            );

            migrationBuilder.CreateTable(
                name: "DataSourceConfiguration",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    ConfigurationType = table.Column<string>(type: "TEXT", maxLength: 34, nullable: false),
                    DataSourceId = table.Column<Guid>(type: "TEXT", nullable: false),
                    EndpointUrl = table.Column<string>(type: "TEXT", nullable: true),
                    SecurityPolicy = table.Column<string>(type: "TEXT", nullable: true),
                    UserName = table.Column<string>(type: "TEXT", nullable: true),
                    Password = table.Column<string>(type: "TEXT", nullable: true),
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DataSourceConfiguration", x => x.Id);
                    table.ForeignKey(
                        name: "FK_DataSourceConfiguration_DataSources_DataSourceId",
                        column: x => x.DataSourceId,
                        principalTable: "DataSources",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade
                    );
                }
            );

            migrationBuilder.CreateTable(
                name: "DataSourceVariable",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    Path = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    Name = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    DataSourceId = table.Column<Guid>(type: "TEXT", nullable: false),
                    EndpointType = table.Column<string>(type: "TEXT", maxLength: 21, nullable: false),
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DataSourceVariable", x => x.Id);
                    table.ForeignKey(
                        name: "FK_DataSourceVariable_DataSources_DataSourceId",
                        column: x => x.DataSourceId,
                        principalTable: "DataSources",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade
                    );
                }
            );

            migrationBuilder.CreateTable(
                name: "Routes",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    Name = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    SourceId = table.Column<Guid>(type: "TEXT", nullable: false),
                    Version = table.Column<long>(type: "INTEGER", nullable: false),
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Routes", x => x.Id);
                    table.ForeignKey(
                        name: "FK_Routes_DataSources_SourceId",
                        column: x => x.SourceId,
                        principalTable: "DataSources",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict
                    );
                }
            );

            migrationBuilder.CreateTable(
                name: "DataTargetConfiguration",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    MinimumQuality = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false),
                    ConfigurationType = table.Column<string>(type: "TEXT", maxLength: 34, nullable: false),
                    DataTargetId = table.Column<Guid>(type: "TEXT", nullable: false),
                    BrokerUrl = table.Column<string>(type: "TEXT", nullable: true),
                    Exchange = table.Column<string>(type: "TEXT", maxLength: 255, nullable: true),
                    RoutingKey = table.Column<string>(type: "TEXT", maxLength: 255, nullable: true),
                    RejectedTopicLevels = table.Column<string>(type: "TEXT", nullable: true),
                    TopicLevels = table.Column<string>(type: "TEXT", nullable: true),
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DataTargetConfiguration", x => x.Id);
                    table.ForeignKey(
                        name: "FK_DataTargetConfiguration_DataTargets_DataTargetId",
                        column: x => x.DataTargetId,
                        principalTable: "DataTargets",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade
                    );
                }
            );

            migrationBuilder.CreateTable(
                name: "RouteTarget",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    TargetId = table.Column<Guid>(type: "TEXT", nullable: false),
                    RouteId = table.Column<Guid>(type: "TEXT", nullable: false),
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RouteTarget", x => x.Id);
                    table.ForeignKey(
                        name: "FK_RouteTarget_DataTargets_TargetId",
                        column: x => x.TargetId,
                        principalTable: "DataTargets",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict
                    );
                    table.ForeignKey(
                        name: "FK_RouteTarget_Routes_RouteId",
                        column: x => x.RouteId,
                        principalTable: "Routes",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade
                    );
                }
            );

            migrationBuilder.CreateIndex(
                name: "IX_DataSourceConfiguration_DataSourceId",
                table: "DataSourceConfiguration",
                column: "DataSourceId",
                unique: true
            );

            migrationBuilder.CreateIndex(
                name: "IX_DataSources_Name",
                table: "DataSources",
                column: "Name",
                unique: true
            );

            migrationBuilder.CreateIndex(
                name: "IX_DataSourceVariable_DataSourceId_Path",
                table: "DataSourceVariable",
                columns: new[] { "DataSourceId", "Path" },
                unique: true
            );

            migrationBuilder.CreateIndex(
                name: "IX_DataTargetConfiguration_DataTargetId",
                table: "DataTargetConfiguration",
                column: "DataTargetId",
                unique: true
            );

            migrationBuilder.CreateIndex(
                name: "IX_DataTargets_Name",
                table: "DataTargets",
                column: "Name",
                unique: true
            );

            migrationBuilder.CreateIndex(name: "IX_Routes_Name", table: "Routes", column: "Name", unique: true);

            migrationBuilder.CreateIndex(name: "IX_Routes_SourceId", table: "Routes", column: "SourceId");

            migrationBuilder.CreateIndex(
                name: "IX_RouteTarget_RouteId_TargetId",
                table: "RouteTarget",
                columns: new[] { "RouteId", "TargetId" },
                unique: true
            );

            migrationBuilder.CreateIndex(name: "IX_RouteTarget_TargetId", table: "RouteTarget", column: "TargetId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(name: "DataSourceConfiguration");

            migrationBuilder.DropTable(name: "DataSourceVariable");

            migrationBuilder.DropTable(name: "DataTargetConfiguration");

            migrationBuilder.DropTable(name: "RouteTarget");

            migrationBuilder.DropTable(name: "DataTargets");

            migrationBuilder.DropTable(name: "Routes");

            migrationBuilder.DropTable(name: "DataSources");
        }
    }
}