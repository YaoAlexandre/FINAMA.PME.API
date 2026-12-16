using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Finama.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class Abonnement_EssaiPro_Grace : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "EssaiProJusquau",
                table: "Tenants",
                type: "datetime2",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "JoursGrace",
                table: "Tenants",
                type: "int",
                nullable: false,
                defaultValue: 7);   // délai de grâce par défaut (AbonnementConstants.JoursGraceDefaut)

            migrationBuilder.UpdateData(
                table: "Devises",
                keyColumn: "Id",
                keyValue: new Guid("11111111-1111-1111-1111-111111111111"),
                column: "CreatedAt",
                value: new DateTime(2026, 12, 14, 22, 9, 9, 511, DateTimeKind.Utc).AddTicks(2835));

            migrationBuilder.UpdateData(
                table: "Devises",
                keyColumn: "Id",
                keyValue: new Guid("22222222-2222-2222-2222-222222222222"),
                column: "CreatedAt",
                value: new DateTime(2026, 12, 14, 22, 9, 9, 539, DateTimeKind.Utc).AddTicks(3202));

            migrationBuilder.UpdateData(
                table: "Devises",
                keyColumn: "Id",
                keyValue: new Guid("33333333-3333-3333-3333-333333333333"),
                column: "CreatedAt",
                value: new DateTime(2026, 12, 14, 22, 9, 9, 539, DateTimeKind.Utc).AddTicks(3436));

            migrationBuilder.UpdateData(
                table: "Devises",
                keyColumn: "Id",
                keyValue: new Guid("44444444-4444-4444-4444-444444444444"),
                column: "CreatedAt",
                value: new DateTime(2026, 12, 14, 22, 9, 9, 539, DateTimeKind.Utc).AddTicks(3455));

            migrationBuilder.UpdateData(
                table: "Devises",
                keyColumn: "Id",
                keyValue: new Guid("55555555-5555-5555-5555-555555555555"),
                column: "CreatedAt",
                value: new DateTime(2026, 12, 14, 22, 9, 9, 539, DateTimeKind.Utc).AddTicks(3464));
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "EssaiProJusquau",
                table: "Tenants");

            migrationBuilder.DropColumn(
                name: "JoursGrace",
                table: "Tenants");

            migrationBuilder.UpdateData(
                table: "Devises",
                keyColumn: "Id",
                keyValue: new Guid("11111111-1111-1111-1111-111111111111"),
                column: "CreatedAt",
                value: new DateTime(2026, 12, 11, 10, 17, 27, 61, DateTimeKind.Utc).AddTicks(1753));

            migrationBuilder.UpdateData(
                table: "Devises",
                keyColumn: "Id",
                keyValue: new Guid("22222222-2222-2222-2222-222222222222"),
                column: "CreatedAt",
                value: new DateTime(2026, 12, 11, 10, 17, 27, 84, DateTimeKind.Utc).AddTicks(3982));

            migrationBuilder.UpdateData(
                table: "Devises",
                keyColumn: "Id",
                keyValue: new Guid("33333333-3333-3333-3333-333333333333"),
                column: "CreatedAt",
                value: new DateTime(2026, 12, 11, 10, 17, 27, 84, DateTimeKind.Utc).AddTicks(4141));

            migrationBuilder.UpdateData(
                table: "Devises",
                keyColumn: "Id",
                keyValue: new Guid("44444444-4444-4444-4444-444444444444"),
                column: "CreatedAt",
                value: new DateTime(2026, 12, 11, 10, 17, 27, 84, DateTimeKind.Utc).AddTicks(4166));

            migrationBuilder.UpdateData(
                table: "Devises",
                keyColumn: "Id",
                keyValue: new Guid("55555555-5555-5555-5555-555555555555"),
                column: "CreatedAt",
                value: new DateTime(2026, 12, 11, 10, 17, 27, 84, DateTimeKind.Utc).AddTicks(4175));
        }
    }
}
