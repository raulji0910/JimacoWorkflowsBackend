using Jimaco.Aprobaciones.Modelo;
using Jimaco.Aprobaciones.Negocio.DTOs;
using Jimaco.Aprobaciones.Negocio.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace Jimaco.Aprobaciones.Negocio.Servicios;

public class AuthService(AppDbContext db, IJwtGenerador jwtGenerador) : IAuthService
{
    public async Task<LoginResponseDto?> LoginAsync(string email, string password, CancellationToken ct = default)
    {
        var usuario = await db.Usuarios
            .Include(u => u.UsuarioRoles).ThenInclude(ur => ur.Rol)
            .FirstOrDefaultAsync(u => u.Email == email && u.Activo, ct);

        if (usuario is null || !BCrypt.Net.BCrypt.Verify(password, usuario.PasswordHash))
            return null;

        var rolesActivos = usuario.UsuarioRoles.Where(ur => ur.Rol.Activo).Select(ur => ur.Rol).ToList();
        var roles = rolesActivos.Select(r => r.Nombre).ToList();
        var puedeDevolverCualquierDocumento = rolesActivos.Any(r => r.PuedeDevolverCualquierDocumento);
        var puedeGestionarAlistamiento = rolesActivos.Any(r => r.PuedeGestionarAlistamiento);
        var puedeVerAlistamiento = rolesActivos.Any(r => r.PuedeVerAlistamiento);
        var puedeVerCuentasPorPagar = rolesActivos.Any(r => r.PuedeVerCuentasPorPagar);
        var puedePagarCuentas = rolesActivos.Any(r => r.PuedePagarCuentas);
        var puedeGestionarAlistamientoFerrealiados = rolesActivos.Any(r => r.PuedeGestionarAlistamientoFerrealiados);
        var puedeVerAlistamientoFerrealiados = rolesActivos.Any(r => r.PuedeVerAlistamientoFerrealiados);
        var puedeConsultarPagos = rolesActivos.Any(r => r.PuedeConsultarPagos);
        var puedeVerConciliacion = rolesActivos.Any(r => r.PuedeVerConciliacion);
        var puedeCrearCotizaciones = rolesActivos.Any(r => r.PuedeCrearCotizaciones);
        var puedeVerCajas = rolesActivos.Any(r => r.PuedeAdministrarCajaJimaco || r.PuedeGirarCajaJimaco || r.PuedeAdministrarCajaFerrealiados || r.PuedeGirarCajaFerrealiados);
        var puedeContabilizarFacturasProveedor = rolesActivos.Any(r => r.PuedeContabilizarFacturasProveedor);
        var token = jwtGenerador.GenerarToken(usuario, roles);
        return new LoginResponseDto(token, usuario.Nombre, usuario.Email, roles, puedeDevolverCualquierDocumento,
            puedeGestionarAlistamiento, puedeVerAlistamiento, puedeVerCuentasPorPagar, puedePagarCuentas,
            puedeGestionarAlistamientoFerrealiados, puedeVerAlistamientoFerrealiados, puedeConsultarPagos, puedeVerConciliacion, puedeCrearCotizaciones, puedeVerCajas,
            puedeContabilizarFacturasProveedor);
    }
}
