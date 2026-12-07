using System.ComponentModel.DataAnnotations;

namespace Jimaco.Aprobaciones.Modelo.Entidades;

/// <summary>
/// Rol de negocio (ej. "Gerente Comercial", "Asistente Contable"). No es un enum fijo:
/// se crea/edita desde la administración, para que agregar un rol nuevo sea configuración,
/// no un cambio de código.
/// </summary>
public class Rol
{
    public int Id { get; set; }

    [MaxLength(100)]
    public required string Nombre { get; set; }

    [MaxLength(300)]
    public string? Descripcion { get; set; }

    public bool Activo { get; set; } = true;

    /// <summary>
    /// Permiso administrativo transversal (2026-09-23): quien tenga un rol con esto en true puede
    /// buscar CUALQUIER documento (sin importar su paso actual ni si tiene el rol habilitado ahí) y
    /// devolverlo al emisor — anula el paso en curso y SIEMPRE refleja "en espera de aprobación" en
    /// World Office (a diferencia de la devolución normal desde un paso posterior, que no toca WO —
    /// ver InstanciaDocumentoService.DevolverForzadoAsync). Pensado para casos administrativos, no
    /// para el flujo normal.
    /// </summary>
    public bool PuedeDevolverCualquierDocumento { get; set; }

    /// <summary>
    /// Control de alistamiento (2026-09-28): quien tenga un rol con esto en true puede registrar la
    /// cantidad disponible de cada renglón de cualquier Hoja de Alistamiento (DocumentoVinculado),
    /// sin importar el paso actual del documento — es un proceso paralelo al flujo de aprobación,
    /// no depende de tener el rol habilitado en ningún paso puntual. También implica poder ver el
    /// dashboard de alistamiento (ver <see cref="PuedeVerAlistamiento"/>, que alcanza con cualquiera
    /// de los dos).
    /// </summary>
    public bool PuedeGestionarAlistamiento { get; set; }

    /// <summary>
    /// Solo ver el dashboard de alistamiento (completitud/antigüedad de las Hojas de Alistamiento),
    /// sin poder editar cantidades — pensado para Gerencia Comercial (supervisión), separado de
    /// <see cref="PuedeGestionarAlistamiento"/> para no darle a quien solo supervisa el permiso de
    /// tocar datos que le corresponden a Transporte.
    /// </summary>
    public bool PuedeVerAlistamiento { get; set; }

    /// <summary>
    /// Lo mismo que <see cref="PuedeGestionarAlistamiento"/> pero para las Hojas de Alistamiento de
    /// FERREALIADOS (2026-11-13) — dashboard aparte, mismas reglas. Permisos separados para decidir
    /// qué personas de Logística ven cada empresa.
    /// </summary>
    public bool PuedeGestionarAlistamientoFerrealiados { get; set; }

    /// <summary>Solo consultar el dashboard de alistamiento de FERREALIADOS.</summary>
    public bool PuedeVerAlistamientoFerrealiados { get; set; }

    /// <summary>
    /// Módulo de Cuentas por Pagar (2026-11-05): ver el estado de lo que se les debe a los
    /// proveedores (foto de World Office) y decidir qué facturas se mandan a pagar — pensado para
    /// Gerencia Comercial. Cada decisión crea un documento "Pago a Proveedor" que sigue el flujo
    /// normal (Contabilidad genera el CEJ, Gerencia General paga).
    /// </summary>
    public bool PuedeVerCuentasPorPagar { get; set; }

    /// <summary>
    /// "Pagador de cuentas" (2026-11-09): menú propio "Pagos" donde se ven las relaciones de pago que
    /// mandó Gerencia Comercial (y los pagos extraordinarios), se eligen las que se pagan como un lote
    /// con UN solo soporte, y se rechaza lo que no. Pensado para Gerencia General.
    /// </summary>
    public bool PuedePagarCuentas { get; set; }

    /// <summary>
    /// "Consulta de pagos" (2026-11-23, pedido para el contable): ve en el menú "Pagos" los lotes
    /// pagados con sus CE, soportes y rechazados, y el Seguimiento de pagos — SOLO lectura: no paga ni
    /// rechaza. Además recibe por correo el reporte de cada lote pagado (terceros, facturas, CE
    /// generados y los soportes adjuntos).
    /// </summary>
    public bool PuedeConsultarPagos { get; set; }

    /// <summary>
    /// "Conciliador" (2026-11-24): menú Conciliación — cruce de las facturas electrónicas de los
    /// proveedores (XML DIAN) contra las OC de World Office. Ve el cruce, carga ZIP de la DIAN,
    /// descarga XML y escribe observaciones (OC sin factura, facturas parciales o con diferencia).
    /// </summary>
    public bool PuedeVerConciliacion { get; set; }

    /// <summary>
    /// "Crea cotizaciones" (2026-11-25): menú Cotizaciones — arma la cotización en el portal y el
    /// Sincronizador la crea en World Office (WO le asigna el número). Ver CLAUDE.md, "Creación de
    /// documentos en World Office".
    /// </summary>
    public bool PuedeCrearCotizaciones { get; set; }

    /// <summary>
    /// "Contabiliza facturas de proveedor" (2026-12-07, Contabilidad / Camilo): aprueba en la bandeja de
    /// Facturas de proveedor las FCJ que el Sincronizador graba en World Office. Ver CreacionFacturaCompra.
    /// </summary>
    public bool PuedeContabilizarFacturasProveedor { get; set; }

    /// <summary>
    /// Cajas menores (2026-11-27): "Administrador de caja" — tope, saldo mínimo, conceptos, recargas,
    /// arqueos/ajustes y anulaciones, además de todo lo del girador. Uno por empresa (cada empresa
    /// tiene su caja). Ver <see cref="Caja"/>.
    /// </summary>
    public bool PuedeAdministrarCajaJimaco { get; set; }
    public bool PuedeAdministrarCajaFerrealiados { get; set; }

    /// <summary>"Girador": entrega el efectivo (giros), legaliza, recibe vueltas y paga reintegros.</summary>
    public bool PuedeGirarCajaJimaco { get; set; }
    public bool PuedeGirarCajaFerrealiados { get; set; }

    public ICollection<UsuarioRol> UsuarioRoles { get; set; } = [];
    public ICollection<PasoFlujoRol> PasoFlujoRoles { get; set; } = [];
}

/// <summary>Asignación de un rol a un usuario (muchos a muchos: un usuario puede tener varios roles).</summary>
public class UsuarioRol
{
    public int UsuarioId { get; set; }
    public Usuario Usuario { get; set; } = null!;

    public int RolId { get; set; }
    public Rol Rol { get; set; } = null!;
}
