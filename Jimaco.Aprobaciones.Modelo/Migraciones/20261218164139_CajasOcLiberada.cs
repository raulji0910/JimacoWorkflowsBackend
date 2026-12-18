using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Jimaco.Aprobaciones.Modelo.Migraciones
{
    /// <inheritdoc />
    public partial class CajasOcLiberada : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "FechaLiberacion",
                table: "GirosCajaOrdenesCompra",
                type: "datetime2",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "LiberadaPorUsuarioId",
                table: "GirosCajaOrdenesCompra",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "MotivoLiberacion",
                table: "GirosCajaOrdenesCompra",
                type: "nvarchar(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_GirosCajaOrdenesCompra_LiberadaPorUsuarioId",
                table: "GirosCajaOrdenesCompra",
                column: "LiberadaPorUsuarioId");

            migrationBuilder.AddForeignKey(
                name: "FK_GirosCajaOrdenesCompra_Usuarios_LiberadaPorUsuarioId",
                table: "GirosCajaOrdenesCompra",
                column: "LiberadaPorUsuarioId",
                principalTable: "Usuarios",
                principalColumn: "Id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_GirosCajaOrdenesCompra_Usuarios_LiberadaPorUsuarioId",
                table: "GirosCajaOrdenesCompra");

            migrationBuilder.DropIndex(
                name: "IX_GirosCajaOrdenesCompra_LiberadaPorUsuarioId",
                table: "GirosCajaOrdenesCompra");

            migrationBuilder.DropColumn(
                name: "FechaLiberacion",
                table: "GirosCajaOrdenesCompra");

            migrationBuilder.DropColumn(
                name: "LiberadaPorUsuarioId",
                table: "GirosCajaOrdenesCompra");

            migrationBuilder.DropColumn(
                name: "MotivoLiberacion",
                table: "GirosCajaOrdenesCompra");
        }
    }
}
