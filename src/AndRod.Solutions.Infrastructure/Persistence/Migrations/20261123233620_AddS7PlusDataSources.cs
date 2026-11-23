using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AndRod.Solutions.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddS7PlusDataSources : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "Host",
                table: "DataSourceConfiguration",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<TimeSpan>(
                name: "MaxPollInterval",
                table: "DataSourceConfiguration",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<TimeSpan>(
                name: "PollInterval",
                table: "DataSourceConfiguration",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "SecurityMode",
                table: "DataSourceConfiguration",
                type: "TEXT",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "Host",
                table: "DataSourceConfiguration");

            migrationBuilder.DropColumn(
                name: "MaxPollInterval",
                table: "DataSourceConfiguration");

            migrationBuilder.DropColumn(
                name: "PollInterval",
                table: "DataSourceConfiguration");

            migrationBuilder.DropColumn(
                name: "SecurityMode",
                table: "DataSourceConfiguration");
        }
    }
}
