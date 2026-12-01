using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Jimaco.Aprobaciones.Modelo.Migraciones
{
    /// <inheritdoc />
    public partial class ConceptoPagoOrdenCompra : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "EsPagoOrdenCompra",
                table: "ConceptosCaja",
                type: "bit",
                nullable: false,
                defaultValue: false);

            // Cada caja queda con su concepto fijo de pago de OC (si ya hay uno con ese nombre, se marca ese).
            migrationBuilder.Sql(@"
UPDATE ConceptosCaja SET EsPagoOrdenCompra = 1, Activo = 1 WHERE Nombre = N'PAGO ORDEN DE COMPRA';
INSERT INTO ConceptosCaja (CajaId, Nombre, Activo, EsPagoOrdenCompra)
SELECT c.Id, N'PAGO ORDEN DE COMPRA', 1, 1 FROM Cajas c
WHERE NOT EXISTS (SELECT 1 FROM ConceptosCaja k WHERE k.CajaId = c.Id AND k.EsPagoOrdenCompra = 1);");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "EsPagoOrdenCompra",
                table: "ConceptosCaja");
        }
    }
}
