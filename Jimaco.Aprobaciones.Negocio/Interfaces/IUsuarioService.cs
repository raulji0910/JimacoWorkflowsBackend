using Jimaco.Aprobaciones.Negocio.DTOs;

namespace Jimaco.Aprobaciones.Negocio.Interfaces;

public interface IUsuarioService
{
    Task<IReadOnlyList<UsuarioDto>> ListarAsync(CancellationToken ct = default);

    /// <summary>Busca personas (terceros) de World Office por nombre o cédula — para "Elaborado por" (2026-11-30).</summary>
    Task<IReadOnlyList<TerceroUsuarioDto>> BuscarTercerosWOAsync(string? texto, CancellationToken ct = default);
    Task<UsuarioDto> CrearAsync(CrearUsuarioDto dto, CancellationToken ct = default);
    Task<UsuarioDto> ActualizarAsync(int id, ActualizarUsuarioDto dto, int usuarioQueEditaId, CancellationToken ct = default);
    Task CambiarPasswordAsync(int id, CambiarPasswordDto dto, CancellationToken ct = default);
    Task RestablecerPasswordAsync(int id, RestablecerPasswordDto dto, CancellationToken ct = default);
}
