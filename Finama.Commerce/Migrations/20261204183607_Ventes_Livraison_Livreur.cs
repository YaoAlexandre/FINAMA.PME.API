using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Finama.Commerce.Migrations
{
    /// <inheritdoc />
    public partial class Ventes_Livraison_Livreur : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<decimal>(
                name: "FraisLivraison",
                table: "Ventes",
                type: "decimal(18,2)",
                precision: 18,
                scale: 2,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<string>(
                name: "LieuLivraison",
                table: "Ventes",
                type: "nvarchar(150)",
                maxLength: 150,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "LivreurId",
                table: "Ventes",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_Ventes_TenantId_LivreurId_DateVente",
                table: "Ventes",
                columns: new[] { "TenantId", "LivreurId", "DateVente" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Ventes_TenantId_LivreurId_DateVente",
                table: "Ventes");

            migrationBuilder.DropColumn(
                name: "FraisLivraison",
                table: "Ventes");

            migrationBuilder.DropColumn(
                name: "LieuLivraison",
                table: "Ventes");

            migrationBuilder.DropColumn(
                name: "LivreurId",
                table: "Ventes");
        }
    }
}
