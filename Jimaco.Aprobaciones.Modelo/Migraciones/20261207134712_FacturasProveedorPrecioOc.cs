using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Jimaco.Aprobaciones.Modelo.Migraciones
{
    /// <inheritdoc />
    public partial class FacturasProveedorPrecioOc : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<decimal>(
                name: "CantidadOrdenCompra",
                table: "RemisionProveedorWorldOfficeRenglones",
                type: "decimal(18,4)",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "ValorUnitarioOrdenCompra",
                table: "RemisionProveedorWorldOfficeRenglones",
                type: "decimal(18,4)",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "CantidadOrdenCompra",
                table: "RemisionProveedorWorldOfficeRenglones");

            migrationBuilder.DropColumn(
                name: "ValorUnitarioOrdenCompra",
                table: "RemisionProveedorWorldOfficeRenglones");
        }
    }
}
