using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Finama.Commerce.Migrations
{
    /// <inheritdoc />
    public partial class Transferts_Structures : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "TransfertsStructures",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Numero = table.Column<string>(type: "nvarchar(30)", maxLength: 30, nullable: false),
                    SourceTenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    SourceNom = table.Column<string>(type: "nvarchar(150)", maxLength: 150, nullable: false),
                    CibleTenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CibleNom = table.Column<string>(type: "nvarchar(150)", maxLength: 150, nullable: false),
                    MagasinSourceId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    MagasinSourceNom = table.Column<string>(type: "nvarchar(150)", maxLength: 150, nullable: false),
                    MagasinCibleId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    MagasinCibleNom = table.Column<string>(type: "nvarchar(150)", maxLength: 150, nullable: true),
                    Statut = table.Column<int>(type: "int", nullable: false),
                    Note = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    DateEnvoi = table.Column<DateTime>(type: "datetime2", nullable: false),
                    EnvoyeParId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    EnvoyeParNom = table.Column<string>(type: "nvarchar(150)", maxLength: 150, nullable: false),
                    DateReception = table.Column<DateTime>(type: "datetime2", nullable: true),
                    RecuParId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    RecuParNom = table.Column<string>(type: "nvarchar(150)", maxLength: 150, nullable: true),
                    DateAnnulation = table.Column<DateTime>(type: "datetime2", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TransfertsStructures", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "TransfertsStructuresLignes",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    TransfertId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ProduitSourceId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Libelle = table.Column<string>(type: "nvarchar(250)", maxLength: 250, nullable: false),
                    Reference = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    CodeBarres = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true),
                    Quantite = table.Column<decimal>(type: "decimal(18,3)", precision: 18, scale: 3, nullable: false),
                    CoutUnitaire = table.Column<decimal>(type: "decimal(18,4)", precision: 18, scale: 4, nullable: false),
                    LotSourceId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    NumeroLot = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true),
                    DatePeremption = table.Column<DateOnly>(type: "date", nullable: true),
                    ProduitCibleId = table.Column<Guid>(type: "uniqueidentifier", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TransfertsStructuresLignes", x => x.Id);
                    table.ForeignKey(
                        name: "FK_TransfertsStructuresLignes_TransfertsStructures_TransfertId",
                        column: x => x.TransfertId,
                        principalTable: "TransfertsStructures",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_TransfertsStructures_CibleTenantId",
                table: "TransfertsStructures",
                column: "CibleTenantId");

            migrationBuilder.CreateIndex(
                name: "IX_TransfertsStructures_SourceTenantId",
                table: "TransfertsStructures",
                column: "SourceTenantId");

            migrationBuilder.CreateIndex(
                name: "IX_TransfertsStructuresLignes_TransfertId",
                table: "TransfertsStructuresLignes",
                column: "TransfertId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "TransfertsStructuresLignes");

            migrationBuilder.DropTable(
                name: "TransfertsStructures");
        }
    }
}
