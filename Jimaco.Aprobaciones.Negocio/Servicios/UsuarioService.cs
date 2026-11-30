using Jimaco.Aprobaciones.Modelo;
using Jimaco.Aprobaciones.Modelo.Entidades;
using Jimaco.Aprobaciones.Negocio.DTOs;
using Jimaco.Aprobaciones.Negocio.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace Jimaco.Aprobaciones.Negocio.Servicios;

public class UsuarioService(AppDbContext db) : IUsuarioService
{
    public async Task<IReadOnlyList<UsuarioDto>> ListarAsync(CancellationToken ct = default)
    {
        var usuarios = await db.Usuarios
            .Include(u => u.UsuarioRoles).ThenInclude(ur => ur.Rol)
            .OrderBy(u => u.Nombre)
            .ToListAsync(ct);

        var idsTercero = usuarios.Where(u => u.IdTerceroWO != null).Select(u => u.IdTerceroWO!.Value).Distinct().ToList();
        var terceros = await db.TercerosWO.AsNoTracking()
            .Where(t => idsTercero.Contains(t.IdTerceroWO))
            .ToDictionaryAsync(t => t.IdTerceroWO, ct);

        return usuarios.Select(u => MapearDto(u) with
        {
            TerceroWONombre = u.IdTerceroWO is { } id && terceros.TryGetValue(id, out var t) ? t.Nombre : null,
            TerceroWOIdentificacion = u.IdTerceroWO is { } id2 && terceros.TryGetValue(id2, out var t2) ? t2.Identificacion : null
        }).ToList();
    }

    public async Task<IReadOnlyList<TerceroUsuarioDto>> BuscarTercerosWOAsync(string? texto, CancellationToken ct = default)
    {
        var palabras = (texto ?? "").Trim().ToUpperInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (palabras.Length == 0) return [];
        var buscado = (texto ?? "").Trim();
        var consulta = db.TercerosWO.AsNoTracking().AsQueryable();
        foreach (var palabra in palabras)
            consulta = consulta.Where(t => t.Nombre.ToUpper().Contains(palabra) || t.Identificacion.StartsWith(palabra));
        return await consulta
            .OrderBy(t => t.Identificacion == buscado ? 0 : 1)
            .ThenBy(t => t.Nombre)
            .Take(20)
            .Select(t => new TerceroUsuarioDto(t.IdTerceroWO, t.Identificacion, t.Nombre))
            .ToListAsync(ct);
    }

    /// <summary>
    /// Quien tiene un rol que crea cotizaciones necesita los DOS datos de WO (caso real 2026-11-30: Yazmín
    /// tenía el usuario de WO pero no el tercero, y se enteró al enviar la cotización): el usuario con el
    /// que se graba el documento y la persona que sale como "Elaborado por". El tercero, si viene, tiene
    /// que existir en el catálogo de WO del portal.
    /// </summary>
    private async Task ValidarDatosWorldOfficeAsync(IReadOnlyList<Rol> roles, string? usuarioWO, int? idTerceroWO, CancellationToken ct)
    {
        if (idTerceroWO is { } id && await db.TercerosWO.AnyAsync(ct) && !await db.TercerosWO.AnyAsync(t => t.IdTerceroWO == id, ct))
            throw new InvalidOperationException($"La persona de World Office {id} no existe en el catálogo de WO. Búscala por nombre o cédula.");

        var rolCotizaciones = roles.FirstOrDefault(r => r.Activo && r.PuedeCrearCotizaciones);
        if (rolCotizaciones is null) return;
        var faltan = new List<string>();
        if (string.IsNullOrWhiteSpace(usuarioWO)) faltan.Add("el usuario de World Office");
        if (idTerceroWO is not > 0) faltan.Add("la persona de World Office (\"Elaborado por\")");
        if (faltan.Count > 0)
            throw new InvalidOperationException($"El rol \"{rolCotizaciones.Nombre}\" crea cotizaciones en World Office: falta {string.Join(" y ", faltan)}.");
    }

    public async Task<UsuarioDto> CrearAsync(CrearUsuarioDto dto, CancellationToken ct = default)
    {
        if (await db.Usuarios.AnyAsync(u => u.Email == dto.Email, ct))
            throw new InvalidOperationException($"Ya existe un usuario con el correo \"{dto.Email}\".");

        var roles = await db.Roles.Where(r => dto.RolesIds.Contains(r.Id)).ToListAsync(ct);
        if (roles.Count != dto.RolesIds.Distinct().Count())
            throw new InvalidOperationException("Uno o más roles indicados no existen.");
        await ValidarDatosWorldOfficeAsync(roles, dto.UsuarioWO, dto.IdTerceroWO, ct);

        var usuario = new Usuario
        {
            Nombre = dto.Nombre,
            Email = dto.Email,
            PasswordHash = BCrypt.Net.BCrypt.HashPassword(dto.Password),
            Telefono = dto.Telefono,
            UsuarioWO = dto.UsuarioWO,
            UsuarioWOFerrealiados = string.IsNullOrWhiteSpace(dto.UsuarioWOFerrealiados) ? null : dto.UsuarioWOFerrealiados.Trim(),
            NombresCompletosWO = NormalizarNombresCompletosWO(dto.NombresCompletosWO),
            IdTerceroWO = dto.IdTerceroWO is > 0 ? dto.IdTerceroWO : null,
            Activo = true
        };
        usuario.UsuarioRoles = roles.Select(r => new UsuarioRol { Usuario = usuario, RolId = r.Id }).ToList();

        db.Usuarios.Add(usuario);
        await db.SaveChangesAsync(ct);

        return new UsuarioDto(usuario.Id, usuario.Nombre, usuario.Email, usuario.Telefono, usuario.UsuarioWO, usuario.Activo,
            roles.Select(r => new RolDto(r.Id, r.Nombre, r.Descripcion, r.Activo, r.PuedeDevolverCualquierDocumento, r.PuedeGestionarAlistamiento, r.PuedeVerAlistamiento, r.PuedeVerCuentasPorPagar)).ToList(),
            usuario.NombresCompletosWO, usuario.UsuarioWOFerrealiados, usuario.IdTerceroWO);
    }

    public async Task<UsuarioDto> ActualizarAsync(int id, ActualizarUsuarioDto dto, int usuarioQueEditaId, CancellationToken ct = default)
    {
        var usuario = await db.Usuarios
            .Include(u => u.UsuarioRoles)
            .FirstOrDefaultAsync(u => u.Id == id, ct)
            ?? throw new KeyNotFoundException("Usuario no encontrado.");

        if (id == usuarioQueEditaId && !dto.Activo)
            throw new InvalidOperationException("No podés desactivarte a vos mismo.");

        if (await db.Usuarios.AnyAsync(u => u.Id != id && u.Email == dto.Email, ct))
            throw new InvalidOperationException($"Ya existe un usuario con el correo \"{dto.Email}\".");

        var roles = await db.Roles.Where(r => dto.RolesIds.Contains(r.Id)).ToListAsync(ct);
        if (roles.Count != dto.RolesIds.Distinct().Count())
            throw new InvalidOperationException("Uno o más roles indicados no existen.");
        await ValidarDatosWorldOfficeAsync(roles, dto.UsuarioWO, dto.IdTerceroWO, ct);

        usuario.Nombre = dto.Nombre;
        usuario.Email = dto.Email;
        usuario.Telefono = dto.Telefono;
        usuario.UsuarioWO = dto.UsuarioWO;
        usuario.UsuarioWOFerrealiados = string.IsNullOrWhiteSpace(dto.UsuarioWOFerrealiados) ? null : dto.UsuarioWOFerrealiados.Trim();
        usuario.NombresCompletosWO = NormalizarNombresCompletosWO(dto.NombresCompletosWO);
        usuario.IdTerceroWO = dto.IdTerceroWO is > 0 ? dto.IdTerceroWO : null;
        usuario.Activo = dto.Activo;

        db.UsuarioRoles.RemoveRange(usuario.UsuarioRoles);
        usuario.UsuarioRoles = roles.Select(r => new UsuarioRol { UsuarioId = usuario.Id, RolId = r.Id }).ToList();

        await db.SaveChangesAsync(ct);

        return new UsuarioDto(usuario.Id, usuario.Nombre, usuario.Email, usuario.Telefono, usuario.UsuarioWO, usuario.Activo,
            roles.Select(r => new RolDto(r.Id, r.Nombre, r.Descripcion, r.Activo, r.PuedeDevolverCualquierDocumento, r.PuedeGestionarAlistamiento, r.PuedeVerAlistamiento, r.PuedeVerCuentasPorPagar)).ToList(),
            usuario.NombresCompletosWO, usuario.UsuarioWOFerrealiados, usuario.IdTerceroWO);
    }

    /// <summary>Recorta cada nombre, descarta vacíos y repetidos, y los vuelve a unir con "; " — null si no queda ninguno.</summary>
    private static string? NormalizarNombresCompletosWO(string? valor)
    {
        var nombres = Utilidades.NombresCompletosWO.Separar(valor);
        return nombres.Count == 0 ? null : string.Join("; ", nombres);
    }

    public async Task CambiarPasswordAsync(int id, CambiarPasswordDto dto, CancellationToken ct = default)
    {
        var usuario = await db.Usuarios.FirstOrDefaultAsync(u => u.Id == id, ct)
            ?? throw new KeyNotFoundException("Usuario no encontrado.");

        if (!BCrypt.Net.BCrypt.Verify(dto.PasswordActual, usuario.PasswordHash))
            throw new InvalidOperationException("La contraseña actual no es correcta.");

        usuario.PasswordHash = BCrypt.Net.BCrypt.HashPassword(dto.PasswordNueva);
        await db.SaveChangesAsync(ct);
    }

    public async Task RestablecerPasswordAsync(int id, RestablecerPasswordDto dto, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(dto.PasswordNueva) || dto.PasswordNueva.Length < 6)
            throw new InvalidOperationException("La contraseña nueva debe tener al menos 6 caracteres.");

        var usuario = await db.Usuarios.FirstOrDefaultAsync(u => u.Id == id, ct)
            ?? throw new KeyNotFoundException("Usuario no encontrado.");

        usuario.PasswordHash = BCrypt.Net.BCrypt.HashPassword(dto.PasswordNueva);
        await db.SaveChangesAsync(ct);
    }

    private static UsuarioDto MapearDto(Usuario u) => new(
        u.Id, u.Nombre, u.Email, u.Telefono, u.UsuarioWO, u.Activo,
        u.UsuarioRoles.Select(ur => new RolDto(ur.Rol.Id, ur.Rol.Nombre, ur.Rol.Descripcion, ur.Rol.Activo, ur.Rol.PuedeDevolverCualquierDocumento, ur.Rol.PuedeGestionarAlistamiento, ur.Rol.PuedeVerAlistamiento, ur.Rol.PuedeVerCuentasPorPagar)).ToList(),
        u.NombresCompletosWO, u.UsuarioWOFerrealiados, u.IdTerceroWO);
}
