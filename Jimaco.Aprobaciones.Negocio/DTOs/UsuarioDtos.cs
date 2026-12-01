namespace Jimaco.Aprobaciones.Negocio.DTOs;

public record UsuarioDto(int Id, string Nombre, string Email, string? Telefono, string? UsuarioWO, bool Activo, IReadOnlyList<RolDto> Roles, string? NombresCompletosWO, string? UsuarioWOFerrealiados = null,
    // Tercero "elaborado por" de WO para los documentos que crea desde el portal (2026-11-25).
    int? IdTerceroWO = null,
    // Nombre y cédula de la persona (tercero) de WO, para mostrarlo en el modal (2026-11-30).
    string? TerceroWONombre = null,
    string? TerceroWOIdentificacion = null);

/// <summary>Persona (tercero) de World Office para "Elaborado por" — buscador del modal de usuario.</summary>
public record TerceroUsuarioDto(int IdTerceroWO, string Identificacion, string Nombre);

public record CrearUsuarioDto(string Nombre, string Email, string Password, string? Telefono, string? UsuarioWO, IReadOnlyList<int> RolesIds, string? NombresCompletosWO = null, string? UsuarioWOFerrealiados = null, int? IdTerceroWO = null);

public record ActualizarUsuarioDto(string Nombre, string Email, string? Telefono, string? UsuarioWO, bool Activo, IReadOnlyList<int> RolesIds, string? NombresCompletosWO = null, string? UsuarioWOFerrealiados = null, int? IdTerceroWO = null);

public record CambiarPasswordDto(string PasswordActual, string PasswordNueva);

/// <summary>Restablecimiento de contraseña por un Administrador — a diferencia de <see cref="CambiarPasswordDto"/>, no exige la contraseña actual (para eso está restringido a rol Admin en el controller).</summary>
public record RestablecerPasswordDto(string PasswordNueva);
