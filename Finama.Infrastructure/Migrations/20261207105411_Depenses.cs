using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Finama.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class Depenses : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "Depenses",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Numero = table.Column<string>(type: "nvarchar(30)", maxLength: 30, nullable: false),
                    Objet = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    Categorie = table.Column<string>(type: "nvarchar(60)", maxLength: 60, nullable: true),
                    Beneficiaire = table.Column<string>(type: "nvarchar(150)", maxLength: 150, nullable: true),
                    Description = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: true),
                    MontantEstime = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    MontantAutorise = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: true),
                    MontantPaye = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    DateBesoin = table.Column<DateTime>(type: "datetime2", nullable: true),
                    Statut = table.Column<int>(type: "int", nullable: false),
                    DemandeurId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    DemandeurNom = table.Column<string>(type: "nvarchar(150)", maxLength: 150, nullable: false),
                    DateDemande = table.Column<DateTime>(type: "datetime2", nullable: false),
                    DecideurId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    DecideurNom = table.Column<string>(type: "nvarchar(150)", maxLength: 150, nullable: true),
                    DateDecision = table.Column<DateTime>(type: "datetime2", nullable: true),
                    CommentaireDecision = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "datetime2", nullable: true),
                    IsDeleted = table.Column<bool>(type: "bit", nullable: false),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Depenses", x => x.Id);
                    table.ForeignKey(
                        name: "FK_Depenses_Tenants_TenantId",
                        column: x => x.TenantId,
                        principalTable: "Tenants",
                        principalColumn: "Id");
                });

            migrationBuilder.CreateTable(
                name: "EvenementsDepense",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    DepenseId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Date = table.Column<DateTime>(type: "datetime2", nullable: false),
                    Action = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    Par = table.Column<string>(type: "nvarchar(150)", maxLength: 150, nullable: false),
                    Commentaire = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "datetime2", nullable: true),
                    IsDeleted = table.Column<bool>(type: "bit", nullable: false),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EvenementsDepense", x => x.Id);
                    table.ForeignKey(
                        name: "FK_EvenementsDepense_Depenses_DepenseId",
                        column: x => x.DepenseId,
                        principalTable: "Depenses",
                        principalColumn: "Id");
                    table.ForeignKey(
                        name: "FK_EvenementsDepense_Tenants_TenantId",
                        column: x => x.TenantId,
                        principalTable: "Tenants",
                        principalColumn: "Id");
                });

            migrationBuilder.CreateTable(
                name: "PaiementsDepense",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    DepenseId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    DatePaiement = table.Column<DateTime>(type: "datetime2", nullable: false),
                    Montant = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    Mode = table.Column<int>(type: "int", nullable: false),
                    Reference = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true),
                    Note = table.Column<string>(type: "nvarchar(300)", maxLength: 300, nullable: true),
                    SaisiParId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    SaisiParNom = table.Column<string>(type: "nvarchar(150)", maxLength: 150, nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "datetime2", nullable: true),
                    IsDeleted = table.Column<bool>(type: "bit", nullable: false),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PaiementsDepense", x => x.Id);
                    table.ForeignKey(
                        name: "FK_PaiementsDepense_Depenses_DepenseId",
                        column: x => x.DepenseId,
                        principalTable: "Depenses",
                        principalColumn: "Id");
                    table.ForeignKey(
                        name: "FK_PaiementsDepense_Tenants_TenantId",
                        column: x => x.TenantId,
                        principalTable: "Tenants",
                        principalColumn: "Id");
                });

            migrationBuilder.CreateTable(
                name: "PiecesDepense",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    DepenseId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Type = table.Column<int>(type: "int", nullable: false),
                    NomFichier = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    TypeMime = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    Taille = table.Column<int>(type: "int", nullable: false),
                    Contenu = table.Column<byte[]>(type: "varbinary(max)", nullable: false),
                    AjouteParNom = table.Column<string>(type: "nvarchar(150)", maxLength: 150, nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "datetime2", nullable: true),
                    IsDeleted = table.Column<bool>(type: "bit", nullable: false),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PiecesDepense", x => x.Id);
                    table.ForeignKey(
                        name: "FK_PiecesDepense_Depenses_DepenseId",
                        column: x => x.DepenseId,
                        principalTable: "Depenses",
                        principalColumn: "Id");
                    table.ForeignKey(
                        name: "FK_PiecesDepense_Tenants_TenantId",
                        column: x => x.TenantId,
                        principalTable: "Tenants",
                        principalColumn: "Id");
                });

            migrationBuilder.UpdateData(
                table: "Devises",
                keyColumn: "Id",
                keyValue: new Guid("11111111-1111-1111-1111-111111111111"),
                column: "CreatedAt",
                value: new DateTime(2026, 12, 7, 10, 54, 8, 769, DateTimeKind.Utc).AddTicks(776));

            migrationBuilder.UpdateData(
                table: "Devises",
                keyColumn: "Id",
                keyValue: new Guid("22222222-2222-2222-2222-222222222222"),
                column: "CreatedAt",
                value: new DateTime(2026, 12, 7, 10, 54, 8, 795, DateTimeKind.Utc).AddTicks(7842));

            migrationBuilder.UpdateData(
                table: "Devises",
                keyColumn: "Id",
                keyValue: new Guid("33333333-3333-3333-3333-333333333333"),
                column: "CreatedAt",
                value: new DateTime(2026, 12, 7, 10, 54, 8, 795, DateTimeKind.Utc).AddTicks(8017));

            migrationBuilder.UpdateData(
                table: "Devises",
                keyColumn: "Id",
                keyValue: new Guid("44444444-4444-4444-4444-444444444444"),
                column: "CreatedAt",
                value: new DateTime(2026, 12, 7, 10, 54, 8, 795, DateTimeKind.Utc).AddTicks(8045));

            migrationBuilder.UpdateData(
                table: "Devises",
                keyColumn: "Id",
                keyValue: new Guid("55555555-5555-5555-5555-555555555555"),
                column: "CreatedAt",
                value: new DateTime(2026, 12, 7, 10, 54, 8, 795, DateTimeKind.Utc).AddTicks(8054));

            migrationBuilder.CreateIndex(
                name: "IX_Depenses_TenantId_Numero",
                table: "Depenses",
                columns: new[] { "TenantId", "Numero" },
                unique: true,
                filter: "[TenantId] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_Depenses_TenantId_Statut_DateDemande",
                table: "Depenses",
                columns: new[] { "TenantId", "Statut", "DateDemande" });

            migrationBuilder.CreateIndex(
                name: "IX_EvenementsDepense_DepenseId",
                table: "EvenementsDepense",
                column: "DepenseId");

            migrationBuilder.CreateIndex(
                name: "IX_EvenementsDepense_TenantId",
                table: "EvenementsDepense",
                column: "TenantId");

            migrationBuilder.CreateIndex(
                name: "IX_PaiementsDepense_DepenseId",
                table: "PaiementsDepense",
                column: "DepenseId");

            migrationBuilder.CreateIndex(
                name: "IX_PaiementsDepense_TenantId",
                table: "PaiementsDepense",
                column: "TenantId");

            migrationBuilder.CreateIndex(
                name: "IX_PiecesDepense_DepenseId",
                table: "PiecesDepense",
                column: "DepenseId");

            migrationBuilder.CreateIndex(
                name: "IX_PiecesDepense_TenantId",
                table: "PiecesDepense",
                column: "TenantId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "EvenementsDepense");

            migrationBuilder.DropTable(
                name: "PaiementsDepense");

            migrationBuilder.DropTable(
                name: "PiecesDepense");

            migrationBuilder.DropTable(
                name: "Depenses");

            migrationBuilder.UpdateData(
                table: "Devises",
                keyColumn: "Id",
                keyValue: new Guid("11111111-1111-1111-1111-111111111111"),
                column: "CreatedAt",
                value: new DateTime(2026, 12, 4, 19, 4, 19, 368, DateTimeKind.Utc).AddTicks(3337));

            migrationBuilder.UpdateData(
                table: "Devises",
                keyColumn: "Id",
                keyValue: new Guid("22222222-2222-2222-2222-222222222222"),
                column: "CreatedAt",
                value: new DateTime(2026, 12, 4, 19, 4, 19, 393, DateTimeKind.Utc).AddTicks(8030));

            migrationBuilder.UpdateData(
                table: "Devises",
                keyColumn: "Id",
                keyValue: new Guid("33333333-3333-3333-3333-333333333333"),
                column: "CreatedAt",
                value: new DateTime(2026, 12, 4, 19, 4, 19, 393, DateTimeKind.Utc).AddTicks(8172));

            migrationBuilder.UpdateData(
                table: "Devises",
                keyColumn: "Id",
                keyValue: new Guid("44444444-4444-4444-4444-444444444444"),
                column: "CreatedAt",
                value: new DateTime(2026, 12, 4, 19, 4, 19, 393, DateTimeKind.Utc).AddTicks(8188));

            migrationBuilder.UpdateData(
                table: "Devises",
                keyColumn: "Id",
                keyValue: new Guid("55555555-5555-5555-5555-555555555555"),
                column: "CreatedAt",
                value: new DateTime(2026, 12, 4, 19, 4, 19, 393, DateTimeKind.Utc).AddTicks(8199));
        }
    }
}
