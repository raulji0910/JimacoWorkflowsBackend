using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Jimaco.Aprobaciones.Modelo.Migraciones
{
    /// <inheritdoc />
    public partial class CajasHorasCorreccionGirador : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "HorasCorreccionGirador",
                table: "Cajas",
                type: "int",
                nullable: false,
                defaultValue: 24);

            migrationBuilder.UpdateData(
                table: "Cajas",
                keyColumn: "Id",
                keyValue: 1,
                column: "HorasCorreccionGirador",
                value: 24);

            migrationBuilder.UpdateData(
                table: "Cajas",
                keyColumn: "Id",
                keyValue: 2,
                column: "HorasCorreccionGirador",
                value: 24);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "HorasCorreccionGirador",
                table: "Cajas");
        }
    }
}
