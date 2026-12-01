using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Jimaco.Aprobaciones.Modelo.Migraciones
{
    /// <inheritdoc />
    public partial class CajasGiroPorRol : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "RequiereGiroCajaAlAprobar",
                table: "PasosFlujo");

            migrationBuilder.AddColumn<DateTime>(
                name: "ExigirGiroDesde",
                table: "Cajas",
                type: "datetime2",
                nullable: true);

            migrationBuilder.UpdateData(
                table: "Cajas",
                keyColumn: "Id",
                keyValue: 1,
                column: "ExigirGiroDesde",
                value: null);

            migrationBuilder.UpdateData(
                table: "Cajas",
                keyColumn: "Id",
                keyValue: 2,
                column: "ExigirGiroDesde",
                value: null);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "ExigirGiroDesde",
                table: "Cajas");

            migrationBuilder.AddColumn<bool>(
                name: "RequiereGiroCajaAlAprobar",
                table: "PasosFlujo",
                type: "bit",
                nullable: false,
                defaultValue: false);
        }
    }
}
