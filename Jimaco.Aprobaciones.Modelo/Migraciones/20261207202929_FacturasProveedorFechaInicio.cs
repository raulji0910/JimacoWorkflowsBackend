using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Jimaco.Aprobaciones.Modelo.Migraciones
{
    /// <inheritdoc />
    public partial class FacturasProveedorFechaInicio : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateOnly>(
                name: "FechaInicio",
                table: "ConfiguracionFacturasProveedor",
                type: "date",
                nullable: false,
                defaultValue: new DateOnly(2026, 11, 1));

            migrationBuilder.UpdateData(
                table: "ConfiguracionFacturasProveedor",
                keyColumn: "Id",
                keyValue: 1,
                column: "FechaInicio",
                value: new DateOnly(2026, 11, 1));
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "FechaInicio",
                table: "ConfiguracionFacturasProveedor");
        }
    }
}
