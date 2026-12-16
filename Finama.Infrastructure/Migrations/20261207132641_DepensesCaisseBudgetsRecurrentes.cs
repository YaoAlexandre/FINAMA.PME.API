using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Finama.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class DepensesCaisseBudgetsRecurrentes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "CaisseLibelle",
                table: "PaiementsDepense",
                type: "nvarchar(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "EcritureReference",
                table: "PaiementsDepense",
                type: "nvarchar(30)",
                maxLength: 30,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "SessionCaisseId",
                table: "PaiementsDepense",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "RecurrenteId",
                table: "Depenses",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "CategoriesDepense",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Nom = table.Column<string>(type: "nvarchar(60)", maxLength: 60, nullable: false),
                    BudgetMensuel = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: true),
                    CompteCharge = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "datetime2", nullable: true),
                    IsDeleted = table.Column<bool>(type: "bit", nullable: false),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CategoriesDepense", x => x.Id);
                    table.ForeignKey(
                        name: "FK_CategoriesDepense_Tenants_TenantId",
                        column: x => x.TenantId,
                        principalTable: "Tenants",
                        principalColumn: "Id");
                });

            migrationBuilder.CreateTable(
                name: "DepensesRecurrentes",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Objet = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    Categorie = table.Column<string>(type: "nvarchar(60)", maxLength: 60, nullable: true),
                    Beneficiaire = table.Column<string>(type: "nvarchar(150)", maxLength: 150, nullable: true),
                    Description = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: true),
                    Montant = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    Frequence = table.Column<int>(type: "int", nullable: false),
                    Jour = table.Column<int>(type: "int", nullable: false),
                    ProchaineEcheance = table.Column<DateTime>(type: "datetime2", nullable: false),
                    JoursAvance = table.Column<int>(type: "int", nullable: false),
                    Active = table.Column<bool>(type: "bit", nullable: false),
                    DemandeurId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    DemandeurNom = table.Column<string>(type: "nvarchar(150)", maxLength: 150, nullable: false),
                    DerniereCreation = table.Column<DateTime>(type: "datetime2", nullable: true),
                    NbCreees = table.Column<int>(type: "int", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "datetime2", nullable: true),
                    IsDeleted = table.Column<bool>(type: "bit", nullable: false),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DepensesRecurrentes", x => x.Id);
                    table.ForeignKey(
                        name: "FK_DepensesRecurrentes_Tenants_TenantId",
                        column: x => x.TenantId,
                        principalTable: "Tenants",
                        principalColumn: "Id");
                });

            migrationBuilder.UpdateData(
                table: "Devises",
                keyColumn: "Id",
                keyValue: new Guid("11111111-1111-1111-1111-111111111111"),
                column: "CreatedAt",
                value: new DateTime(2026, 12, 7, 13, 26, 39, 784, DateTimeKind.Utc).AddTicks(5307));

            migrationBuilder.UpdateData(
                table: "Devises",
                keyColumn: "Id",
                keyValue: new Guid("22222222-2222-2222-2222-222222222222"),
                column: "CreatedAt",
                value: new DateTime(2026, 12, 7, 13, 26, 39, 812, DateTimeKind.Utc).AddTicks(7565));

            migrationBuilder.UpdateData(
                table: "Devises",
                keyColumn: "Id",
                keyValue: new Guid("33333333-3333-3333-3333-333333333333"),
                column: "CreatedAt",
                value: new DateTime(2026, 12, 7, 13, 26, 39, 812, DateTimeKind.Utc).AddTicks(7746));

            migrationBuilder.UpdateData(
                table: "Devises",
                keyColumn: "Id",
                keyValue: new Guid("44444444-4444-4444-4444-444444444444"),
                column: "CreatedAt",
                value: new DateTime(2026, 12, 7, 13, 26, 39, 812, DateTimeKind.Utc).AddTicks(7762));

            migrationBuilder.UpdateData(
                table: "Devises",
                keyColumn: "Id",
                keyValue: new Guid("55555555-5555-5555-5555-555555555555"),
                column: "CreatedAt",
                value: new DateTime(2026, 12, 7, 13, 26, 39, 812, DateTimeKind.Utc).AddTicks(7771));

            migrationBuilder.CreateIndex(
                name: "IX_Depenses_RecurrenteId",
                table: "Depenses",
                column: "RecurrenteId");

            migrationBuilder.CreateIndex(
                name: "IX_CategoriesDepense_TenantId_Nom",
                table: "CategoriesDepense",
                columns: new[] { "TenantId", "Nom" },
                unique: true,
                filter: "[TenantId] IS NOT NULL AND [IsDeleted] = 0");

            migrationBuilder.CreateIndex(
                name: "IX_DepensesRecurrentes_TenantId_Active_ProchaineEcheance",
                table: "DepensesRecurrentes",
                columns: new[] { "TenantId", "Active", "ProchaineEcheance" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "CategoriesDepense");

            migrationBuilder.DropTable(
                name: "DepensesRecurrentes");

            migrationBuilder.DropIndex(
                name: "IX_Depenses_RecurrenteId",
                table: "Depenses");

            migrationBuilder.DropColumn(
                name: "CaisseLibelle",
                table: "PaiementsDepense");

            migrationBuilder.DropColumn(
                name: "EcritureReference",
                table: "PaiementsDepense");

            migrationBuilder.DropColumn(
                name: "SessionCaisseId",
                table: "PaiementsDepense");

            migrationBuilder.DropColumn(
                name: "RecurrenteId",
                table: "Depenses");

            migrationBuilder.UpdateData(
                table: "Devises",
                keyColumn: "Id",
                keyValue: new Guid("11111111-1111-1111-1111-111111111111"),
                column: "CreatedAt",
                value: new DateTime(2026, 12, 7, 13, 2, 37, 217, DateTimeKind.Utc).AddTicks(7831));

            migrationBuilder.UpdateData(
                table: "Devises",
                keyColumn: "Id",
                keyValue: new Guid("22222222-2222-2222-2222-222222222222"),
                column: "CreatedAt",
                value: new DateTime(2026, 12, 7, 13, 2, 37, 239, DateTimeKind.Utc).AddTicks(6753));

            migrationBuilder.UpdateData(
                table: "Devises",
                keyColumn: "Id",
                keyValue: new Guid("33333333-3333-3333-3333-333333333333"),
                column: "CreatedAt",
                value: new DateTime(2026, 12, 7, 13, 2, 37, 239, DateTimeKind.Utc).AddTicks(6981));

            migrationBuilder.UpdateData(
                table: "Devises",
                keyColumn: "Id",
                keyValue: new Guid("44444444-4444-4444-4444-444444444444"),
                column: "CreatedAt",
                value: new DateTime(2026, 12, 7, 13, 2, 37, 239, DateTimeKind.Utc).AddTicks(6997));

            migrationBuilder.UpdateData(
                table: "Devises",
                keyColumn: "Id",
                keyValue: new Guid("55555555-5555-5555-5555-555555555555"),
                column: "CreatedAt",
                value: new DateTime(2026, 12, 7, 13, 2, 37, 239, DateTimeKind.Utc).AddTicks(7006));
        }
    }
}
