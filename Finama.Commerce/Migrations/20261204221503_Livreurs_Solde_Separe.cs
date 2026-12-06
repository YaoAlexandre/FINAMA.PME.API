using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Finama.Commerce.Migrations
{
    /// <inheritdoc />
    public partial class Livreurs_Solde_Separe : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "Livraison",
                table: "ReglementsCredit",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<decimal>(
                name: "PlafondLivreur",
                table: "Clients",
                type: "decimal(18,2)",
                precision: 18,
                scale: 2,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<decimal>(
                name: "SoldeLivreur",
                table: "Clients",
                type: "decimal(18,2)",
                precision: 18,
                scale: 2,
                nullable: false,
                defaultValue: 0m);

            // Jusqu'ici, le solde et le plafond d'un livreur servaient aux livraisons : on les déplace
            // vers les nouvelles colonnes ; son crédit client personnel repart de zéro.
            migrationBuilder.Sql(@"
UPDATE Clients SET SoldeLivreur = SoldeCredit, PlafondLivreur = PlafondCredit, SoldeCredit = 0, PlafondCredit = 0
WHERE EstLivreur = 1;
UPDATE r SET r.Livraison = 1 FROM ReglementsCredit r INNER JOIN Clients c ON c.Id = r.ClientId WHERE c.EstLivreur = 1;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"
UPDATE Clients SET SoldeCredit = SoldeCredit + SoldeLivreur, PlafondCredit = CASE WHEN PlafondLivreur > PlafondCredit THEN PlafondLivreur ELSE PlafondCredit END
WHERE EstLivreur = 1;");

            migrationBuilder.DropColumn(
                name: "Livraison",
                table: "ReglementsCredit");

            migrationBuilder.DropColumn(
                name: "PlafondLivreur",
                table: "Clients");

            migrationBuilder.DropColumn(
                name: "SoldeLivreur",
                table: "Clients");
        }
    }
}
