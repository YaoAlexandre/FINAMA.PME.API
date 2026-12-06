using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Finama.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class Comptabilite_Avancee : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_LignesEcriture_CompteId",
                table: "LignesEcriture");

            migrationBuilder.AddColumn<DateTime>(
                name: "DateLettrage",
                table: "LignesEcriture",
                type: "datetime2",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Lettrage",
                table: "LignesEcriture",
                type: "nvarchar(10)",
                maxLength: 10,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "RapprochementId",
                table: "LignesEcriture",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "IdentificationsEntreprise",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    FormeJuridique = table.Column<string>(type: "nvarchar(60)", maxLength: 60, nullable: true),
                    Rccm = table.Column<string>(type: "nvarchar(60)", maxLength: 60, nullable: true),
                    NumeroCnss = table.Column<string>(type: "nvarchar(60)", maxLength: 60, nullable: true),
                    ActivitePrincipale = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    CapitalSocial = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: true),
                    RegimeFiscal = table.Column<string>(type: "nvarchar(60)", maxLength: 60, nullable: true),
                    CentreImpots = table.Column<string>(type: "nvarchar(120)", maxLength: 120, nullable: true),
                    DateDebutActivite = table.Column<DateTime>(type: "datetime2", nullable: true),
                    Effectif = table.Column<int>(type: "int", nullable: true),
                    Dirigeants = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: true),
                    ExpertComptable = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    CommissaireAuxComptes = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    Systeme = table.Column<int>(type: "int", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "datetime2", nullable: true),
                    IsDeleted = table.Column<bool>(type: "bit", nullable: false),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_IdentificationsEntreprise", x => x.Id);
                    table.ForeignKey(
                        name: "FK_IdentificationsEntreprise_Tenants_TenantId",
                        column: x => x.TenantId,
                        principalTable: "Tenants",
                        principalColumn: "Id");
                });

            migrationBuilder.CreateTable(
                name: "Immobilisations",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Code = table.Column<string>(type: "nvarchar(30)", maxLength: 30, nullable: false),
                    Libelle = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    CompteImmobilisationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CompteAmortissementId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CompteDotationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    DateAcquisition = table.Column<DateTime>(type: "datetime2", nullable: false),
                    DateMiseEnService = table.Column<DateTime>(type: "datetime2", nullable: false),
                    ValeurAcquisition = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    DureeAnnees = table.Column<int>(type: "int", nullable: false),
                    Mode = table.Column<int>(type: "int", nullable: false),
                    DateCession = table.Column<DateTime>(type: "datetime2", nullable: true),
                    PrixCession = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: true),
                    Notes = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "datetime2", nullable: true),
                    IsDeleted = table.Column<bool>(type: "bit", nullable: false),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Immobilisations", x => x.Id);
                    table.ForeignKey(
                        name: "FK_Immobilisations_Tenants_TenantId",
                        column: x => x.TenantId,
                        principalTable: "Tenants",
                        principalColumn: "Id");
                });

            migrationBuilder.CreateTable(
                name: "RapprochementsBancaires",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CompteId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    DateReleve = table.Column<DateTime>(type: "datetime2", nullable: false),
                    SoldeReleve = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    SoldeComptable = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    EstValide = table.Column<bool>(type: "bit", nullable: false),
                    DateValidation = table.Column<DateTime>(type: "datetime2", nullable: true),
                    Commentaire = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "datetime2", nullable: true),
                    IsDeleted = table.Column<bool>(type: "bit", nullable: false),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RapprochementsBancaires", x => x.Id);
                    table.ForeignKey(
                        name: "FK_RapprochementsBancaires_Tenants_TenantId",
                        column: x => x.TenantId,
                        principalTable: "Tenants",
                        principalColumn: "Id");
                });

            migrationBuilder.CreateTable(
                name: "DotationsImmobilisation",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ImmobilisationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ExerciceId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Montant = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    EcritureId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "datetime2", nullable: true),
                    IsDeleted = table.Column<bool>(type: "bit", nullable: false),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DotationsImmobilisation", x => x.Id);
                    table.ForeignKey(
                        name: "FK_DotationsImmobilisation_Immobilisations_ImmobilisationId",
                        column: x => x.ImmobilisationId,
                        principalTable: "Immobilisations",
                        principalColumn: "Id");
                    table.ForeignKey(
                        name: "FK_DotationsImmobilisation_Tenants_TenantId",
                        column: x => x.TenantId,
                        principalTable: "Tenants",
                        principalColumn: "Id");
                });

            migrationBuilder.UpdateData(
                table: "Devises",
                keyColumn: "Id",
                keyValue: new Guid("11111111-1111-1111-1111-111111111111"),
                column: "CreatedAt",
                value: new DateTime(2026, 11, 23, 18, 56, 34, 755, DateTimeKind.Utc).AddTicks(643));

            migrationBuilder.UpdateData(
                table: "Devises",
                keyColumn: "Id",
                keyValue: new Guid("22222222-2222-2222-2222-222222222222"),
                column: "CreatedAt",
                value: new DateTime(2026, 11, 23, 18, 56, 34, 779, DateTimeKind.Utc).AddTicks(3075));

            migrationBuilder.UpdateData(
                table: "Devises",
                keyColumn: "Id",
                keyValue: new Guid("33333333-3333-3333-3333-333333333333"),
                column: "CreatedAt",
                value: new DateTime(2026, 11, 23, 18, 56, 34, 779, DateTimeKind.Utc).AddTicks(3222));

            migrationBuilder.UpdateData(
                table: "Devises",
                keyColumn: "Id",
                keyValue: new Guid("44444444-4444-4444-4444-444444444444"),
                column: "CreatedAt",
                value: new DateTime(2026, 11, 23, 18, 56, 34, 779, DateTimeKind.Utc).AddTicks(3237));

            migrationBuilder.UpdateData(
                table: "Devises",
                keyColumn: "Id",
                keyValue: new Guid("55555555-5555-5555-5555-555555555555"),
                column: "CreatedAt",
                value: new DateTime(2026, 11, 23, 18, 56, 34, 779, DateTimeKind.Utc).AddTicks(3245));

            migrationBuilder.CreateIndex(
                name: "IX_LignesEcriture_CompteId_Lettrage",
                table: "LignesEcriture",
                columns: new[] { "CompteId", "Lettrage" });

            migrationBuilder.CreateIndex(
                name: "IX_LignesEcriture_RapprochementId",
                table: "LignesEcriture",
                column: "RapprochementId");

            migrationBuilder.CreateIndex(
                name: "IX_DotationsImmobilisation_ImmobilisationId_ExerciceId",
                table: "DotationsImmobilisation",
                columns: new[] { "ImmobilisationId", "ExerciceId" });

            migrationBuilder.CreateIndex(
                name: "IX_DotationsImmobilisation_TenantId",
                table: "DotationsImmobilisation",
                column: "TenantId");

            migrationBuilder.CreateIndex(
                name: "IX_IdentificationsEntreprise_TenantId",
                table: "IdentificationsEntreprise",
                column: "TenantId",
                unique: true,
                filter: "[TenantId] IS NOT NULL AND [IsDeleted] = 0");

            migrationBuilder.CreateIndex(
                name: "IX_Immobilisations_TenantId_Code",
                table: "Immobilisations",
                columns: new[] { "TenantId", "Code" });

            migrationBuilder.CreateIndex(
                name: "IX_RapprochementsBancaires_TenantId_CompteId_DateReleve",
                table: "RapprochementsBancaires",
                columns: new[] { "TenantId", "CompteId", "DateReleve" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "DotationsImmobilisation");

            migrationBuilder.DropTable(
                name: "IdentificationsEntreprise");

            migrationBuilder.DropTable(
                name: "RapprochementsBancaires");

            migrationBuilder.DropTable(
                name: "Immobilisations");

            migrationBuilder.DropIndex(
                name: "IX_LignesEcriture_CompteId_Lettrage",
                table: "LignesEcriture");

            migrationBuilder.DropIndex(
                name: "IX_LignesEcriture_RapprochementId",
                table: "LignesEcriture");

            migrationBuilder.DropColumn(
                name: "DateLettrage",
                table: "LignesEcriture");

            migrationBuilder.DropColumn(
                name: "Lettrage",
                table: "LignesEcriture");

            migrationBuilder.DropColumn(
                name: "RapprochementId",
                table: "LignesEcriture");

            migrationBuilder.UpdateData(
                table: "Devises",
                keyColumn: "Id",
                keyValue: new Guid("11111111-1111-1111-1111-111111111111"),
                column: "CreatedAt",
                value: new DateTime(2026, 11, 23, 16, 41, 6, 512, DateTimeKind.Utc).AddTicks(6043));

            migrationBuilder.UpdateData(
                table: "Devises",
                keyColumn: "Id",
                keyValue: new Guid("22222222-2222-2222-2222-222222222222"),
                column: "CreatedAt",
                value: new DateTime(2026, 11, 23, 16, 41, 6, 536, DateTimeKind.Utc).AddTicks(3948));

            migrationBuilder.UpdateData(
                table: "Devises",
                keyColumn: "Id",
                keyValue: new Guid("33333333-3333-3333-3333-333333333333"),
                column: "CreatedAt",
                value: new DateTime(2026, 11, 23, 16, 41, 6, 536, DateTimeKind.Utc).AddTicks(4190));

            migrationBuilder.UpdateData(
                table: "Devises",
                keyColumn: "Id",
                keyValue: new Guid("44444444-4444-4444-4444-444444444444"),
                column: "CreatedAt",
                value: new DateTime(2026, 11, 23, 16, 41, 6, 536, DateTimeKind.Utc).AddTicks(4211));

            migrationBuilder.UpdateData(
                table: "Devises",
                keyColumn: "Id",
                keyValue: new Guid("55555555-5555-5555-5555-555555555555"),
                column: "CreatedAt",
                value: new DateTime(2026, 11, 23, 16, 41, 6, 536, DateTimeKind.Utc).AddTicks(4220));

            migrationBuilder.CreateIndex(
                name: "IX_LignesEcriture_CompteId",
                table: "LignesEcriture",
                column: "CompteId");
        }
    }
}
