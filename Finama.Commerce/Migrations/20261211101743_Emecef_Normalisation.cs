using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Finama.Commerce.Migrations
{
    /// <inheritdoc />
    public partial class Emecef_Normalisation : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "EmecefActif",
                table: "Parametres",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "EmecefIfu",
                table: "Parametres",
                type: "nvarchar(20)",
                maxLength: 20,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "EmecefJetonChiffre",
                table: "Parametres",
                type: "nvarchar(4000)",
                maxLength: 4000,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "EmecefModeTest",
                table: "Parametres",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "EmecefRegimeTps",
                table: "Parametres",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateTable(
                name: "NormalisationsEmecef",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    VenteId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    TypeFacture = table.Column<string>(type: "nvarchar(2)", maxLength: 2, nullable: false),
                    Statut = table.Column<int>(type: "int", nullable: false),
                    ModeTest = table.Column<bool>(type: "bit", nullable: false),
                    Uid = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true),
                    CodeMecef = table.Column<string>(type: "nvarchar(60)", maxLength: 60, nullable: true),
                    QrCode = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    Compteurs = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true),
                    Nim = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: true),
                    DateMecef = table.Column<string>(type: "nvarchar(40)", maxLength: 40, nullable: true),
                    TotalDgi = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: true),
                    MessageErreur = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    Tentatives = table.Column<int>(type: "int", nullable: false),
                    DateDerniereTentative = table.Column<DateTime>(type: "datetime2", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "datetime2", nullable: true),
                    IsDeleted = table.Column<bool>(type: "bit", nullable: false),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_NormalisationsEmecef", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_NormalisationsEmecef_TenantId_Statut",
                table: "NormalisationsEmecef",
                columns: new[] { "TenantId", "Statut" });

            migrationBuilder.CreateIndex(
                name: "IX_NormalisationsEmecef_VenteId_TypeFacture",
                table: "NormalisationsEmecef",
                columns: new[] { "VenteId", "TypeFacture" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "NormalisationsEmecef");

            migrationBuilder.DropColumn(
                name: "EmecefActif",
                table: "Parametres");

            migrationBuilder.DropColumn(
                name: "EmecefIfu",
                table: "Parametres");

            migrationBuilder.DropColumn(
                name: "EmecefJetonChiffre",
                table: "Parametres");

            migrationBuilder.DropColumn(
                name: "EmecefModeTest",
                table: "Parametres");

            migrationBuilder.DropColumn(
                name: "EmecefRegimeTps",
                table: "Parametres");
        }
    }
}
