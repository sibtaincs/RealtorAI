using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace RealEstateAI.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddStructuredAmenities : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "IsBbq",
                table: "Properties",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "IsElevator",
                table: "Properties",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "IsGym",
                table: "Properties",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "IsIntercom",
                table: "Properties",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "IsJacuzzi",
                table: "Properties",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "IsKidsPlayArea",
                table: "Properties",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "IsPetsAllowed",
                table: "Properties",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "IsPowerBackup",
                table: "Properties",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "IsPrayerRoom",
                table: "Properties",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "IsSauna",
                table: "Properties",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "IsServantQuarters",
                table: "Properties",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "IsSwimmingPool",
                table: "Properties",
                type: "bit",
                nullable: false,
                defaultValue: false);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "IsBbq",
                table: "Properties");

            migrationBuilder.DropColumn(
                name: "IsElevator",
                table: "Properties");

            migrationBuilder.DropColumn(
                name: "IsGym",
                table: "Properties");

            migrationBuilder.DropColumn(
                name: "IsIntercom",
                table: "Properties");

            migrationBuilder.DropColumn(
                name: "IsJacuzzi",
                table: "Properties");

            migrationBuilder.DropColumn(
                name: "IsKidsPlayArea",
                table: "Properties");

            migrationBuilder.DropColumn(
                name: "IsPetsAllowed",
                table: "Properties");

            migrationBuilder.DropColumn(
                name: "IsPowerBackup",
                table: "Properties");

            migrationBuilder.DropColumn(
                name: "IsPrayerRoom",
                table: "Properties");

            migrationBuilder.DropColumn(
                name: "IsSauna",
                table: "Properties");

            migrationBuilder.DropColumn(
                name: "IsServantQuarters",
                table: "Properties");

            migrationBuilder.DropColumn(
                name: "IsSwimmingPool",
                table: "Properties");
        }
    }
}
