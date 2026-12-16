using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Finama.Commerce.Migrations
{
    /// <inheritdoc />
    public partial class Retours_Vente : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "RetoursVente",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    VenteId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Numero = table.Column<string>(type: "nvarchar(30)", maxLength: 30, nullable: false),
                    DateRetour = table.Column<DateTime>(type: "datetime2", nullable: false),
                    MagasinId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ClientId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    Motif = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    Mode = table.Column<int>(type: "int", nullable: false),
                    TotalHT = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    TotalTVA = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    TotalTTC = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    SessionCaisseId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    SaisiParId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    SaisiParNom = table.Column<string>(type: "nvarchar(150)", maxLength: 150, nullable: false),
                    AutoriseParId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "datetime2", nullable: true),
                    IsDeleted = table.Column<bool>(type: "bit", nullable: false),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RetoursVente", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "RetoursVenteLignes",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    RetourVenteId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    VenteLigneId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ProduitId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Libelle = table.Column<string>(type: "nvarchar(250)", maxLength: 250, nullable: false),
                    Quantite = table.Column<decimal>(type: "decimal(18,3)", precision: 18, scale: 3, nullable: false),
                    PrixUnitaireTTC = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    MontantHT = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    MontantTVA = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    MontantTTC = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "datetime2", nullable: true),
                    IsDeleted = table.Column<bool>(type: "bit", nullable: false),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RetoursVenteLignes", x => x.Id);
                    table.ForeignKey(
                        name: "FK_RetoursVenteLignes_RetoursVente_RetourVenteId",
                        column: x => x.RetourVenteId,
                        principalTable: "RetoursVente",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_RetoursVente_TenantId_DateRetour",
                table: "RetoursVente",
                columns: new[] { "TenantId", "DateRetour" });

            migrationBuilder.CreateIndex(
                name: "IX_RetoursVente_VenteId",
                table: "RetoursVente",
                column: "VenteId");

            migrationBuilder.CreateIndex(
                name: "IX_RetoursVenteLignes_RetourVenteId",
                table: "RetoursVenteLignes",
                column: "RetourVenteId");

            migrationBuilder.CreateIndex(
                name: "IX_RetoursVenteLignes_VenteLigneId",
                table: "RetoursVenteLignes",
                column: "VenteLigneId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "RetoursVenteLignes");

            migrationBuilder.DropTable(
                name: "RetoursVente");
        }
    }
}
