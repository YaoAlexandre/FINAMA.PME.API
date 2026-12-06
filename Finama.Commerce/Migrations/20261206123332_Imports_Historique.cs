using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Finama.Commerce.Migrations
{
    /// <inheritdoc />
    public partial class Imports_Historique : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "ImportsHistorique",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    DateImport = table.Column<DateTime>(type: "datetime2", nullable: false),
                    Type = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    UtilisateurId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    UtilisateurNom = table.Column<string>(type: "nvarchar(150)", maxLength: 150, nullable: true),
                    NomFichier = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    NbLignes = table.Column<int>(type: "int", nullable: false),
                    NbEnregistrees = table.Column<int>(type: "int", nullable: false),
                    NbIgnorees = table.Column<int>(type: "int", nullable: false),
                    NbErreurs = table.Column<int>(type: "int", nullable: false),
                    Details = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "datetime2", nullable: true),
                    IsDeleted = table.Column<bool>(type: "bit", nullable: false),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ImportsHistorique", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ImportsHistorique_TenantId_Type_DateImport",
                table: "ImportsHistorique",
                columns: new[] { "TenantId", "Type", "DateImport" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ImportsHistorique");
        }
    }
}
