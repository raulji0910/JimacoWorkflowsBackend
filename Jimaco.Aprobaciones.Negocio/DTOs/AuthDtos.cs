namespace Jimaco.Aprobaciones.Negocio.DTOs;

public record LoginRequestDto(string Email, string Password);

public record LoginResponseDto(string Token, string Nombre, string Email, IReadOnlyList<string> Roles,
    // Si alguno de los roles del usuario tiene el permiso administrativo de buscar y devolver
    // cualquier documento (ver Rol.PuedeDevolverCualquierDocumento) — el frontend usa esto para
    // mostrar/ocultar la pantalla de búsqueda, sin tener que consultar los roles uno por uno.
    bool PuedeDevolverCualquierDocumento,
    // Ídem para el control de alistamiento — ver Rol.PuedeGestionarAlistamiento/PuedeVerAlistamiento.
    // Alcanza con cualquiera de los dos para ver el dashboard; solo el primero habilita editar.
    bool PuedeGestionarAlistamiento,
    bool PuedeVerAlistamiento,
    // Módulo de Cuentas por Pagar — ver Rol.PuedeVerCuentasPorPagar.
    bool PuedeVerCuentasPorPagar,
    // Menú "Pagos" — ver Rol.PuedePagarCuentas.
    bool PuedePagarCuentas = false,
    // Dashboard "Alistamiento Ferrealiados" (2026-11-13) — ver Rol.PuedeGestionarAlistamientoFerrealiados.
    bool PuedeGestionarAlistamientoFerrealiados = false,
    bool PuedeVerAlistamientoFerrealiados = false,
    // Consulta de pagos (contable, solo lectura) — ver Rol.PuedeConsultarPagos.
    bool PuedeConsultarPagos = false,
    // Menú Conciliación (2026-11-24) — ver Rol.PuedeVerConciliacion.
    bool PuedeVerConciliacion = false,
    // Menú Cotizaciones (2026-11-25) — ver Rol.PuedeCrearCotizaciones.
    bool PuedeCrearCotizaciones = false,
    // Cajas menores (2026-11-27): ve el menú Cajas (cualquiera de los cuatro permisos de caja).
    bool PuedeVerCajas = false,
    // Facturas de proveedor automáticas (2026-12-07): aprueba las FCJ que se graban en WO.
    bool PuedeContabilizarFacturasProveedor = false);
