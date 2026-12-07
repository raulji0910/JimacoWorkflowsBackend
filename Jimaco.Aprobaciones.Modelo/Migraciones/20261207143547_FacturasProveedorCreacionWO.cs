using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Jimaco.Aprobaciones.Modelo.Migraciones
{
    /// <inheritdoc />
    public partial class FacturasProveedorCreacionWO : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "PuedeContabilizarFacturasProveedor",
                table: "Roles",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<int>(
                name: "IdDireccionProveedor",
                table: "RemisionesProveedorWorldOffice",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "PlazoProveedor",
                table: "RemisionesProveedorWorldOffice",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.CreateTable(
                name: "CreacionesFacturaCompra",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    FacturaProveedorId = table.Column<int>(type: "int", nullable: false),
                    Estado = table.Column<int>(type: "int", nullable: false),
                    Prefijo = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    DatosJson = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    Total = table.Column<decimal>(type: "decimal(18,2)", nullable: false),
                    NetoAPagar = table.Column<decimal>(type: "decimal(18,2)", nullable: false),
                    AprobadoPorUsuarioId = table.Column<int>(type: "int", nullable: false),
                    AprobadoPor = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    FechaAprobacion = table.Column<DateTime>(type: "datetime2", nullable: false),
                    NumeroWO = table.Column<decimal>(type: "decimal(18,0)", precision: 18, scale: 0, nullable: true),
                    IdAsientoContableWO = table.Column<int>(type: "int", nullable: true),
                    FechaCreacionWO = table.Column<DateTime>(type: "datetime2", nullable: true),
                    MensajeError = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CreacionesFacturaCompra", x => x.Id);
                    table.ForeignKey(
                        name: "FK_CreacionesFacturaCompra_FacturasProveedor_FacturaProveedorId",
                        column: x => x.FacturaProveedorId,
                        principalTable: "FacturasProveedor",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.UpdateData(
                table: "Roles",
                keyColumn: "Id",
                keyValue: 1,
                column: "PuedeContabilizarFacturasProveedor",
                value: false);

            migrationBuilder.CreateIndex(
                name: "IX_CreacionesFacturaCompra_Estado",
                table: "CreacionesFacturaCompra",
                column: "Estado");

            migrationBuilder.CreateIndex(
                name: "IX_CreacionesFacturaCompra_FacturaProveedorId_Estado",
                table: "CreacionesFacturaCompra",
                columns: new[] { "FacturaProveedorId", "Estado" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "CreacionesFacturaCompra");

            migrationBuilder.DropColumn(
                name: "PuedeContabilizarFacturasProveedor",
                table: "Roles");

            migrationBuilder.DropColumn(
                name: "IdDireccionProveedor",
                table: "RemisionesProveedorWorldOffice");

            migrationBuilder.DropColumn(
                name: "PlazoProveedor",
                table: "RemisionesProveedorWorldOffice");
        }
    }
}
