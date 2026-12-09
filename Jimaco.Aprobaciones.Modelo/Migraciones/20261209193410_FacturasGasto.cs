using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Jimaco.Aprobaciones.Modelo.Migraciones
{
    /// <inheritdoc />
    public partial class FacturasGasto : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "EsGasto",
                table: "CreacionesFacturaCompra",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateTable(
                name: "ProductosGastoWorldOffice",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    IdInventario = table.Column<int>(type: "int", nullable: false),
                    Codigo = table.Column<string>(type: "nvarchar(30)", maxLength: 30, nullable: false),
                    Descripcion = table.Column<string>(type: "nvarchar(300)", maxLength: 300, nullable: false),
                    Unidad = table.Column<string>(type: "nvarchar(30)", maxLength: 30, nullable: true),
                    CuentasJson = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    FechaSincronizacion = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ProductosGastoWorldOffice", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "TercerosProveedorWorldOffice",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    IdTercero = table.Column<int>(type: "int", nullable: false),
                    Nit = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    Nombre = table.Column<string>(type: "nvarchar(300)", maxLength: 300, nullable: false),
                    IdPropiedadRetencion = table.Column<int>(type: "int", nullable: true),
                    AplicaReteIca = table.Column<bool>(type: "bit", nullable: false),
                    TarifaIca = table.Column<decimal>(type: "decimal(9,6)", nullable: false),
                    Plazo = table.Column<int>(type: "int", nullable: false),
                    IdDireccion = table.Column<int>(type: "int", nullable: true),
                    ProductosRecientes = table.Column<string>(type: "nvarchar(300)", maxLength: 300, nullable: true),
                    FechaSincronizacion = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TercerosProveedorWorldOffice", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ProductosGastoWorldOffice_Codigo",
                table: "ProductosGastoWorldOffice",
                column: "Codigo");

            migrationBuilder.CreateIndex(
                name: "IX_ProductosGastoWorldOffice_IdInventario",
                table: "ProductosGastoWorldOffice",
                column: "IdInventario",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_TercerosProveedorWorldOffice_IdTercero",
                table: "TercerosProveedorWorldOffice",
                column: "IdTercero",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_TercerosProveedorWorldOffice_Nit",
                table: "TercerosProveedorWorldOffice",
                column: "Nit");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ProductosGastoWorldOffice");

            migrationBuilder.DropTable(
                name: "TercerosProveedorWorldOffice");

            migrationBuilder.DropColumn(
                name: "EsGasto",
                table: "CreacionesFacturaCompra");
        }
    }
}
