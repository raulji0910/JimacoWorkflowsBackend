using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Jimaco.Aprobaciones.Modelo.Migraciones
{
    /// <inheritdoc />
    public partial class CondicionesTerceroWO : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "IdFormaPagoWO",
                table: "TercerosWO",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "Plazo",
                table: "TercerosWO",
                type: "int",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "IdFormaPagoWO",
                table: "TercerosWO");

            migrationBuilder.DropColumn(
                name: "Plazo",
                table: "TercerosWO");
        }
    }
}
