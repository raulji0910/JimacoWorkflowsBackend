using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Jimaco.Aprobaciones.Modelo.Migraciones
{
    /// <inheritdoc />
    public partial class LlegadasRpjHojaAlistamiento : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<decimal>(
                name: "CantidadComprada",
                table: "RenglonesDocumentoVinculado",
                type: "decimal(18,3)",
                precision: 18,
                scale: 3,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<decimal>(
                name: "CantidadInventario",
                table: "RenglonesDocumentoVinculado",
                type: "decimal(18,3)",
                precision: 18,
                scale: 3,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<decimal>(
                name: "CantidadRecibida",
                table: "RenglonesDocumentoVinculado",
                type: "decimal(18,3)",
                precision: 18,
                scale: 3,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<bool>(
                name: "InventarioIncluyeLlegadas",
                table: "RenglonesDocumentoVinculado",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<DateTime>(
                name: "LlegadasActualizadas",
                table: "DocumentosVinculados",
                type: "datetime2",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ProductosFueraDeCotizacion",
                table: "DocumentosVinculados",
                type: "nvarchar(4000)",
                maxLength: 4000,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "LlegadasRenglon",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    RenglonDocumentoVinculadoId = table.Column<int>(type: "int", nullable: false),
                    NumeroOrdenCompra = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: false),
                    NumeroRemisionProveedor = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: false),
                    Fecha = table.Column<DateTime>(type: "datetime2", nullable: false),
                    Cantidad = table.Column<decimal>(type: "decimal(18,3)", precision: 18, scale: 3, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_LlegadasRenglon", x => x.Id);
                    table.ForeignKey(
                        name: "FK_LlegadasRenglon_RenglonesDocumentoVinculado_RenglonDocumentoVinculadoId",
                        column: x => x.RenglonDocumentoVinculadoId,
                        principalTable: "RenglonesDocumentoVinculado",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_LlegadasRenglon_RenglonDocumentoVinculadoId",
                table: "LlegadasRenglon",
                column: "RenglonDocumentoVinculadoId");

            // Lo que Logística ya marcó pasa a ser "lo manual"; como antes marcaban todo junto (lo que
            // llegó + lo de bodega), queda con InventarioIncluyeLlegadas = 1 para no contar dos veces lo
            // que ahora trae la RPJ (ver RenglonDocumentoVinculado.InventarioIncluyeLlegadas).
            migrationBuilder.Sql("""
                UPDATE RenglonesDocumentoVinculado
                SET CantidadInventario = CantidadDisponible,
                    InventarioIncluyeLlegadas = CASE WHEN CantidadDisponible > 0 THEN 1 ELSE 0 END;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "LlegadasRenglon");

            migrationBuilder.DropColumn(
                name: "CantidadComprada",
                table: "RenglonesDocumentoVinculado");

            migrationBuilder.DropColumn(
                name: "CantidadInventario",
                table: "RenglonesDocumentoVinculado");

            migrationBuilder.DropColumn(
                name: "CantidadRecibida",
                table: "RenglonesDocumentoVinculado");

            migrationBuilder.DropColumn(
                name: "InventarioIncluyeLlegadas",
                table: "RenglonesDocumentoVinculado");

            migrationBuilder.DropColumn(
                name: "LlegadasActualizadas",
                table: "DocumentosVinculados");

            migrationBuilder.DropColumn(
                name: "ProductosFueraDeCotizacion",
                table: "DocumentosVinculados");
        }
    }
}
