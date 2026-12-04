using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MiftahBiz.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class VehicleReportSchedules : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "VehiclePlate",
                table: "Schedules",
                type: "text",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "VehiclePlate",
                table: "Schedules");
        }
    }
}
