using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MiftahBiz.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class VehicleTemplateFields : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "DataJson",
                table: "ImportRows",
                type: "text",
                nullable: false,
                defaultValue: "");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "DataJson",
                table: "ImportRows");
        }
    }
}
