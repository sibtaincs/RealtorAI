using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace RealEstateAI.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class PropertyMetadata : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "CompletionStatus",
                table: "Properties",
                type: "nvarchar(max)",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "FurnishingStatus",
                table: "Properties",
                type: "nvarchar(max)",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "HidePrice",
                table: "Properties",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<int>(
                name: "InstallmentsRemaining",
                table: "Properties",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "IsExactLocation",
                table: "Properties",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<decimal>(
                name: "MonthlyInstallment",
                table: "Properties",
                type: "decimal(18,2)",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "OccupancyStatus",
                table: "Properties",
                type: "nvarchar(max)",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "OwnershipStatus",
                table: "Properties",
                type: "nvarchar(max)",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ReferenceId",
                table: "Properties",
                type: "nvarchar(max)",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "RentFrequency",
                table: "Properties",
                type: "nvarchar(max)",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "CompletionStatus",
                table: "Properties");

            migrationBuilder.DropColumn(
                name: "FurnishingStatus",
                table: "Properties");

            migrationBuilder.DropColumn(
                name: "HidePrice",
                table: "Properties");

            migrationBuilder.DropColumn(
                name: "InstallmentsRemaining",
                table: "Properties");

            migrationBuilder.DropColumn(
                name: "IsExactLocation",
                table: "Properties");

            migrationBuilder.DropColumn(
                name: "MonthlyInstallment",
                table: "Properties");

            migrationBuilder.DropColumn(
                name: "OccupancyStatus",
                table: "Properties");

            migrationBuilder.DropColumn(
                name: "OwnershipStatus",
                table: "Properties");

            migrationBuilder.DropColumn(
                name: "ReferenceId",
                table: "Properties");

            migrationBuilder.DropColumn(
                name: "RentFrequency",
                table: "Properties");
        }
    }
}
