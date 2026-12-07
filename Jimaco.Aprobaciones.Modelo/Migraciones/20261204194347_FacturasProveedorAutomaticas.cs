using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Jimaco.Aprobaciones.Modelo.Migraciones
{
    /// <inheritdoc />
    public partial class FacturasProveedorAutomaticas : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "UltimaSincronizacionRemisiones",
                table: "SincronizacionConciliacion",
                type: "datetime2",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "ReteFuente",
                table: "FacturasProveedor",
                type: "decimal(18,2)",
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<decimal>(
                name: "ReteIca",
                table: "FacturasProveedor",
                type: "decimal(18,2)",
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<decimal>(
                name: "ReteIva",
                table: "FacturasProveedor",
                type: "decimal(18,2)",
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<decimal>(
                name: "Base",
                table: "FacturasCompraWorldOffice",
                type: "decimal(18,2)",
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<string>(
                name: "CuentaReteFuente",
                table: "FacturasCompraWorldOffice",
                type: "nvarchar(20)",
                maxLength: 20,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "FormaPago",
                table: "FacturasCompraWorldOffice",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "Iva",
                table: "FacturasCompraWorldOffice",
                type: "decimal(18,2)",
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<decimal>(
                name: "ReteFuente",
                table: "FacturasCompraWorldOffice",
                type: "decimal(18,2)",
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<decimal>(
                name: "ReteIca",
                table: "FacturasCompraWorldOffice",
                type: "decimal(18,2)",
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<decimal>(
                name: "ReteIva",
                table: "FacturasCompraWorldOffice",
                type: "decimal(18,2)",
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<decimal>(
                name: "TasaReteFuente",
                table: "FacturasCompraWorldOffice",
                type: "decimal(9,6)",
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<decimal>(
                name: "ValorCaja",
                table: "FacturasCompraWorldOffice",
                type: "decimal(18,2)",
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<decimal>(
                name: "ValorProveedores",
                table: "FacturasCompraWorldOffice",
                type: "decimal(18,2)",
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.CreateTable(
                name: "ConfiguracionFacturasProveedor",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false),
                    ToleranciaPesos = table.Column<decimal>(type: "decimal(18,2)", nullable: false),
                    ValorUvt = table.Column<decimal>(type: "decimal(18,2)", nullable: false),
                    UmbralReteFuenteUvt = table.Column<decimal>(type: "decimal(9,2)", nullable: false),
                    UmbralReteIcaUvt = table.Column<decimal>(type: "decimal(9,2)", nullable: false),
                    TarifaReteFuente = table.Column<decimal>(type: "decimal(9,4)", nullable: false),
                    PrefijoFacturaCompra = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    CrearEnWorldOffice = table.Column<bool>(type: "bit", nullable: false),
                    FechaActualizacion = table.Column<DateTime>(type: "datetime2", nullable: true),
                    ActualizadoPor = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ConfiguracionFacturasProveedor", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "RemisionesProveedorWorldOffice",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    IdAsientoContable = table.Column<int>(type: "int", nullable: false),
                    Numero = table.Column<int>(type: "int", nullable: false),
                    Fecha = table.Column<DateOnly>(type: "date", nullable: false),
                    IdTerceroProveedor = table.Column<int>(type: "int", nullable: false),
                    NitProveedor = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    NombreProveedor = table.Column<string>(type: "nvarchar(300)", maxLength: 300, nullable: false),
                    Referencia = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    Elaboro = table.Column<string>(type: "nvarchar(300)", maxLength: 300, nullable: true),
                    Anulada = table.Column<bool>(type: "bit", nullable: false),
                    AplicaReteIca = table.Column<bool>(type: "bit", nullable: false),
                    TarifaIca = table.Column<decimal>(type: "decimal(9,6)", nullable: false),
                    IdPropiedadRetencion = table.Column<int>(type: "int", nullable: true),
                    FechaSincronizacion = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RemisionesProveedorWorldOffice", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "RemisionProveedorWorldOfficeRenglones",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    RemisionProveedorWorldOfficeId = table.Column<int>(type: "int", nullable: false),
                    IdRenglonWO = table.Column<int>(type: "int", nullable: false),
                    IdInventario = table.Column<int>(type: "int", nullable: false),
                    Codigo = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true),
                    Descripcion = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: false),
                    Cantidad = table.Column<decimal>(type: "decimal(18,4)", nullable: false),
                    ValorUnitario = table.Column<decimal>(type: "decimal(18,4)", nullable: false),
                    PorcentajeIva = table.Column<decimal>(type: "decimal(5,2)", nullable: false),
                    Bodega = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: true),
                    Unidad = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: true),
                    CuentaInventario = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: true),
                    CuentaIva = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: true),
                    NumeroOrdenCompra = table.Column<int>(type: "int", nullable: true),
                    IdAsientoFacturaCompra = table.Column<int>(type: "int", nullable: true),
                    NumeroFacturaCompra = table.Column<int>(type: "int", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RemisionProveedorWorldOfficeRenglones", x => x.Id);
                    table.ForeignKey(
                        name: "FK_RemisionProveedorWorldOfficeRenglones_RemisionesProveedorWorldOffice_RemisionProveedorWorldOfficeId",
                        column: x => x.RemisionProveedorWorldOfficeId,
                        principalTable: "RemisionesProveedorWorldOffice",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.InsertData(
                table: "ConfiguracionFacturasProveedor",
                columns: new[] { "Id", "ActualizadoPor", "CrearEnWorldOffice", "FechaActualizacion", "PrefijoFacturaCompra", "TarifaReteFuente", "ToleranciaPesos", "UmbralReteFuenteUvt", "UmbralReteIcaUvt", "ValorUvt" },
                values: new object[] { 1, null, false, null, "FCJ-2", 2.5m, 1000m, 10m, 27m, 52374m });

            migrationBuilder.CreateIndex(
                name: "IX_RemisionesProveedorWorldOffice_Fecha",
                table: "RemisionesProveedorWorldOffice",
                column: "Fecha");

            migrationBuilder.CreateIndex(
                name: "IX_RemisionesProveedorWorldOffice_IdAsientoContable",
                table: "RemisionesProveedorWorldOffice",
                column: "IdAsientoContable",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_RemisionesProveedorWorldOffice_NitProveedor",
                table: "RemisionesProveedorWorldOffice",
                column: "NitProveedor");

            migrationBuilder.CreateIndex(
                name: "IX_RemisionProveedorWorldOfficeRenglones_IdAsientoFacturaCompra",
                table: "RemisionProveedorWorldOfficeRenglones",
                column: "IdAsientoFacturaCompra");

            migrationBuilder.CreateIndex(
                name: "IX_RemisionProveedorWorldOfficeRenglones_RemisionProveedorWorldOfficeId",
                table: "RemisionProveedorWorldOfficeRenglones",
                column: "RemisionProveedorWorldOfficeId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ConfiguracionFacturasProveedor");

            migrationBuilder.DropTable(
                name: "RemisionProveedorWorldOfficeRenglones");

            migrationBuilder.DropTable(
                name: "RemisionesProveedorWorldOffice");

            migrationBuilder.DropColumn(
                name: "UltimaSincronizacionRemisiones",
                table: "SincronizacionConciliacion");

            migrationBuilder.DropColumn(
                name: "ReteFuente",
                table: "FacturasProveedor");

            migrationBuilder.DropColumn(
                name: "ReteIca",
                table: "FacturasProveedor");

            migrationBuilder.DropColumn(
                name: "ReteIva",
                table: "FacturasProveedor");

            migrationBuilder.DropColumn(
                name: "Base",
                table: "FacturasCompraWorldOffice");

            migrationBuilder.DropColumn(
                name: "CuentaReteFuente",
                table: "FacturasCompraWorldOffice");

            migrationBuilder.DropColumn(
                name: "FormaPago",
                table: "FacturasCompraWorldOffice");

            migrationBuilder.DropColumn(
                name: "Iva",
                table: "FacturasCompraWorldOffice");

            migrationBuilder.DropColumn(
                name: "ReteFuente",
                table: "FacturasCompraWorldOffice");

            migrationBuilder.DropColumn(
                name: "ReteIca",
                table: "FacturasCompraWorldOffice");

            migrationBuilder.DropColumn(
                name: "ReteIva",
                table: "FacturasCompraWorldOffice");

            migrationBuilder.DropColumn(
                name: "TasaReteFuente",
                table: "FacturasCompraWorldOffice");

            migrationBuilder.DropColumn(
                name: "ValorCaja",
                table: "FacturasCompraWorldOffice");

            migrationBuilder.DropColumn(
                name: "ValorProveedores",
                table: "FacturasCompraWorldOffice");
        }
    }
}
