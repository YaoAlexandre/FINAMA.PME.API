using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Finama.Commerce.Migrations
{
    /// <inheritdoc />
    public partial class Recu_TailleLogo : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "RecuTailleLogoMm",
                table: "Parametres",
                type: "int",
                nullable: false,
                defaultValue: 30);   // entreprises existantes : taille moyenne
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "RecuTailleLogoMm",
                table: "Parametres");
        }
    }
}
