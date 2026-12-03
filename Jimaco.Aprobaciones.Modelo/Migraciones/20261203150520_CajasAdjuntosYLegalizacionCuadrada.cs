using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Jimaco.Aprobaciones.Modelo.Migraciones
{
    /// <inheritdoc />
    public partial class CajasAdjuntosYLegalizacionCuadrada : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "AdjuntosGirosCaja",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    GiroCajaId = table.Column<int>(type: "int", nullable: false),
                    Etapa = table.Column<int>(type: "int", nullable: false),
                    NombreArchivo = table.Column<string>(type: "nvarchar(300)", maxLength: 300, nullable: false),
                    RutaArchivo = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: false),
                    ContentType = table.Column<string>(type: "nvarchar(150)", maxLength: 150, nullable: false),
                    TamanoBytes = table.Column<long>(type: "bigint", nullable: false),
                    Fecha = table.Column<DateTime>(type: "datetime2", nullable: false),
                    SubidoPorUsuarioId = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AdjuntosGirosCaja", x => x.Id);
                    table.ForeignKey(
                        name: "FK_AdjuntosGirosCaja_GirosCaja_GiroCajaId",
                        column: x => x.GiroCajaId,
                        principalTable: "GirosCaja",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_AdjuntosGirosCaja_Usuarios_SubidoPorUsuarioId",
                        column: x => x.SubidoPorUsuarioId,
                        principalTable: "Usuarios",
                        principalColumn: "Id");
                });

            migrationBuilder.CreateIndex(
                name: "IX_AdjuntosGirosCaja_GiroCajaId",
                table: "AdjuntosGirosCaja",
                column: "GiroCajaId");

            migrationBuilder.CreateIndex(
                name: "IX_AdjuntosGirosCaja_SubidoPorUsuarioId",
                table: "AdjuntosGirosCaja",
                column: "SubidoPorUsuarioId");

            // El soporte único de antes pasa a ser el primer adjunto del giro (los archivos no se mueven).
            migrationBuilder.Sql("""
                INSERT INTO AdjuntosGirosCaja (GiroCajaId, Etapa, NombreArchivo, RutaArchivo, ContentType, TamanoBytes, Fecha, SubidoPorUsuarioId)
                SELECT g.Id, 1, COALESCE(g.SoporteNombreArchivo, 'soporte'), g.SoporteRutaArchivo,
                       COALESCE(g.SoporteContentType, 'application/octet-stream'), 0,
                       COALESCE(g.FechaLegalizacion, g.Fecha), COALESCE(g.LegalizadoPorUsuarioId, g.GiradoPorUsuarioId)
                FROM GirosCaja g
                WHERE g.SoporteRutaArchivo IS NOT NULL;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "AdjuntosGirosCaja");
        }
    }
}
