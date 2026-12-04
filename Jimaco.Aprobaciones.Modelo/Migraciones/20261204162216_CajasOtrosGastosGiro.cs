using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Jimaco.Aprobaciones.Modelo.Migraciones
{
    /// <inheritdoc />
    public partial class CajasOtrosGastosGiro : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "GastosAdicionalesGirosCaja",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    GiroCajaId = table.Column<int>(type: "int", nullable: false),
                    ConceptoCajaId = table.Column<int>(type: "int", nullable: false),
                    Valor = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_GastosAdicionalesGirosCaja", x => x.Id);
                    table.ForeignKey(
                        name: "FK_GastosAdicionalesGirosCaja_ConceptosCaja_ConceptoCajaId",
                        column: x => x.ConceptoCajaId,
                        principalTable: "ConceptosCaja",
                        principalColumn: "Id");
                    table.ForeignKey(
                        name: "FK_GastosAdicionalesGirosCaja_GirosCaja_GiroCajaId",
                        column: x => x.GiroCajaId,
                        principalTable: "GirosCaja",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_GastosAdicionalesGirosCaja_ConceptoCajaId",
                table: "GastosAdicionalesGirosCaja",
                column: "ConceptoCajaId");

            migrationBuilder.CreateIndex(
                name: "IX_GastosAdicionalesGirosCaja_GiroCajaId",
                table: "GastosAdicionalesGirosCaja",
                column: "GiroCajaId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "GastosAdicionalesGirosCaja");
        }
    }
}
