using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Finama.Commerce.Migrations
{
    /// <inheritdoc />
    public partial class Recu_Personnalisable_Note_Vente : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "Note",
                table: "Ventes",
                type: "nvarchar(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "RecuAfficherQr",
                table: "Parametres",
                type: "bit",
                nullable: false,
                defaultValue: true);

            migrationBuilder.AddColumn<string>(
                name: "RecuEntete",
                table: "Parametres",
                type: "nvarchar(300)",
                maxLength: 300,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "RecuInfosClient",
                table: "Parametres",
                type: "bit",
                nullable: false,
                defaultValue: true);

            migrationBuilder.AddColumn<int>(
                name: "RecuLargeurMm",
                table: "Parametres",
                type: "int",
                nullable: false,
                defaultValue: 80);

            migrationBuilder.AddColumn<bool>(
                name: "RecuMentionFacture",
                table: "Parametres",
                type: "bit",
                nullable: false,
                defaultValue: true);

            migrationBuilder.AddColumn<string>(
                name: "RecuPied",
                table: "Parametres",
                type: "nvarchar(300)",
                maxLength: 300,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "RecuTailleTexte",
                table: "Parametres",
                type: "int",
                nullable: false,
                defaultValue: 0);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "Note",
                table: "Ventes");

            migrationBuilder.DropColumn(
                name: "RecuAfficherQr",
                table: "Parametres");

            migrationBuilder.DropColumn(
                name: "RecuEntete",
                table: "Parametres");

            migrationBuilder.DropColumn(
                name: "RecuInfosClient",
                table: "Parametres");

            migrationBuilder.DropColumn(
                name: "RecuLargeurMm",
                table: "Parametres");

            migrationBuilder.DropColumn(
                name: "RecuMentionFacture",
                table: "Parametres");

            migrationBuilder.DropColumn(
                name: "RecuPied",
                table: "Parametres");

            migrationBuilder.DropColumn(
                name: "RecuTailleTexte",
                table: "Parametres");
        }
    }
}
