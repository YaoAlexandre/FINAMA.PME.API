using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Finama.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class Entreprise_Couleur_Numerotation_Devis : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "DevisAvecAnnee",
                table: "Tenants",
                type: "bit",
                nullable: false,
                defaultValue: true);   // entreprises existantes : DEV-2026-0001 inchangé

            migrationBuilder.AddColumn<int>(
                name: "DevisChiffres",
                table: "Tenants",
                type: "int",
                nullable: false,
                defaultValue: 4);

            migrationBuilder.AddColumn<string>(
                name: "DevisPrefixe",
                table: "Tenants",
                type: "nvarchar(max)",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "DocumentCouleur",
                table: "Tenants",
                type: "nvarchar(max)",
                nullable: true);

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

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "DevisAvecAnnee",
                table: "Tenants");

            migrationBuilder.DropColumn(
                name: "DevisChiffres",
                table: "Tenants");

            migrationBuilder.DropColumn(
                name: "DevisPrefixe",
                table: "Tenants");

            migrationBuilder.DropColumn(
                name: "DocumentCouleur",
                table: "Tenants");

            migrationBuilder.UpdateData(
                table: "Devises",
                keyColumn: "Id",
                keyValue: new Guid("11111111-1111-1111-1111-111111111111"),
                column: "CreatedAt",
                value: new DateTime(2026, 12, 4, 18, 5, 4, 43, DateTimeKind.Utc).AddTicks(9558));

            migrationBuilder.UpdateData(
                table: "Devises",
                keyColumn: "Id",
                keyValue: new Guid("22222222-2222-2222-2222-222222222222"),
                column: "CreatedAt",
                value: new DateTime(2026, 12, 4, 18, 5, 4, 70, DateTimeKind.Utc).AddTicks(9046));

            migrationBuilder.UpdateData(
                table: "Devises",
                keyColumn: "Id",
                keyValue: new Guid("33333333-3333-3333-3333-333333333333"),
                column: "CreatedAt",
                value: new DateTime(2026, 12, 4, 18, 5, 4, 70, DateTimeKind.Utc).AddTicks(9208));

            migrationBuilder.UpdateData(
                table: "Devises",
                keyColumn: "Id",
                keyValue: new Guid("44444444-4444-4444-4444-444444444444"),
                column: "CreatedAt",
                value: new DateTime(2026, 12, 4, 18, 5, 4, 70, DateTimeKind.Utc).AddTicks(9223));

            migrationBuilder.UpdateData(
                table: "Devises",
                keyColumn: "Id",
                keyValue: new Guid("55555555-5555-5555-5555-555555555555"),
                column: "CreatedAt",
                value: new DateTime(2026, 12, 4, 18, 5, 4, 70, DateTimeKind.Utc).AddTicks(9231));
        }
    }
}
