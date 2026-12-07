using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Jimaco.Aprobaciones.Modelo.Entidades;

// ---------------------------------------------------------------------------------------------
// Facturas de proveedor automáticas (2026-12-04). Hoy Contabilidad (Camilo) revisa a mano la OC, la
// remisión de proveedor (RPJ) y el XML de la DIAN y graba la factura de compra (FCJ) en World
// Office. Fase 1: el Sincronizador sube las RPJ y el sistema propone la FCJ (renglones, IVA,
// retenciones, cuenta) SIN escribir en WO, para compararla con lo que graba Camilo. Ver memoria
// project_jimaco_facturas_proveedor_auto.
// ---------------------------------------------------------------------------------------------

/// <summary>
/// Copia de una remisión de proveedor (prefijo "RPJ") de World Office: la mercancía que llegó contra
/// una OC. Sus renglones cruzan los de la OC y, al facturarse, la FCJ cruza cada renglón completo
/// (en WO nunca se factura un renglón por partes: 2.710 cruces sep–nov, cero parciales).
/// Identidad: IdAsientoContable de WO.
/// </summary>
public class RemisionProveedorWorldOffice
{
    public int Id { get; set; }

    public int IdAsientoContable { get; set; }

    public int Numero { get; set; }

    public DateOnly Fecha { get; set; }

    /// <summary>IdTerceroExterno de la RPJ (el proveedor), para grabar la FCJ en la fase 2.</summary>
    public int IdTerceroProveedor { get; set; }

    [MaxLength(20)]
    public required string NitProveedor { get; set; }

    [MaxLength(300)]
    public required string NombreProveedor { get; set; }

    /// <summary>NúmDocumentoExterno / Nota de la RPJ: la OC que escribió quien recibió.</summary>
    [MaxLength(200)]
    public string? Referencia { get; set; }

    /// <summary>Quién hizo la RPJ en WO ("elaborado por").</summary>
    [MaxLength(300)]
    public string? Elaboro { get; set; }

    public bool Anulada { get; set; }

    // ---- Configuración tributaria del proveedor en WO (copia al sincronizar) ----

    public bool AplicaReteIca { get; set; }

    /// <summary>Terceros.TarifaIca tal cual (fracción: 0.01104 = 11,04 por mil).</summary>
    [Column(TypeName = "decimal(9,6)")]
    public decimal TarifaIca { get; set; }

    public int? IdPropiedadRetencion { get; set; }

    /// <summary>Terceros.Plazo (días): vencimiento de la deuda = fecha de la factura + plazo (921 de 933 CREM).</summary>
    public int PlazoProveedor { get; set; }

    /// <summary>IdDirecciónExterno de la RPJ (sucursal del proveedor): la FCJ lleva la misma.</summary>
    public int? IdDireccionProveedor { get; set; }

    public DateTime FechaSincronizacion { get; set; }

    public ICollection<RemisionProveedorWorldOfficeRenglon> Renglones { get; set; } = [];
}

public class RemisionProveedorWorldOfficeRenglon
{
    public int Id { get; set; }

    public int RemisionProveedorWorldOfficeId { get; set; }
    public RemisionProveedorWorldOffice? RemisionProveedorWorldOffice { get; set; }

    /// <summary>CCA_M_Inventarios.Renglón en WO (la FCJ lo cruza en [Documentos Cruces]).</summary>
    public int IdRenglonWO { get; set; }

    public int IdInventario { get; set; }

    [MaxLength(100)]
    public string? Codigo { get; set; }

    [MaxLength(500)]
    public required string Descripcion { get; set; }

    [Column(TypeName = "decimal(18,4)")]
    public decimal Cantidad { get; set; }

    [Column(TypeName = "decimal(18,4)")]
    public decimal ValorUnitario { get; set; }

    [Column(TypeName = "decimal(5,2)")]
    public decimal PorcentajeIva { get; set; }

    [MaxLength(50)]
    public string? Bodega { get; set; }

    [MaxLength(50)]
    public string? Unidad { get; set; }

    /// <summary>Cuenta de inventario según la contabilización del producto en WO (documento FC, débito).</summary>
    [MaxLength(20)]
    public string? CuentaInventario { get; set; }

    [MaxLength(20)]
    public string? CuentaIva { get; set; }

    /// <summary>Número de la OC cuyo renglón cruza (null si la RPJ se hizo sin OC).</summary>
    public int? NumeroOrdenCompra { get; set; }

    /// <summary>IdFormaDePago de esa OC en WO (1 contado, 2 crédito).</summary>
    public int? FormaPagoOrdenCompra { get; set; }

    /// <summary>Cantidad pedida en el renglón de la OC que este renglón cruza (cruce exacto de WO, no por código).</summary>
    [Column(TypeName = "decimal(18,4)")]
    public decimal? CantidadOrdenCompra { get; set; }

    /// <summary>Precio unitario de ese renglón de la OC.</summary>
    [Column(TypeName = "decimal(18,4)")]
    public decimal? ValorUnitarioOrdenCompra { get; set; }

    /// <summary>La FCJ que ya facturó este renglón (null = pendiente de facturar).</summary>
    public int? IdAsientoFacturaCompra { get; set; }

    public int? NumeroFacturaCompra { get; set; }
}

public enum EstadoCreacionFacturaCompra
{
    /// <summary>Aprobada por Contabilidad, esperando al Sincronizador.</summary>
    PorCrear = 1,
    /// <summary>Grabada en WO (Prefijo/Numero/IdAsientoContableWO).</summary>
    Creada = 2,
    /// <summary>WO no la aceptó (MensajeError). Contabilidad la descarta y vuelve a la bandeja.</summary>
    Error = 3,
    /// <summary>Descartada después de un error: la factura vuelve a la bandeja.</summary>
    Descartada = 4
}

/// <summary>
/// Una FCJ aprobada en el portal para grabarla en WO (fase 2, 2026-12-07). <see cref="DatosJson"/> guarda
/// la FCJ CONGELADA tal como la aprobó Contabilidad (renglones de las RPJ, asiento, retenciones): el
/// Sincronizador graba eso, no lo que se recalcule después. Una factura tiene a lo sumo una creación
/// activa (PorCrear, Creada o Error).
/// </summary>
public class CreacionFacturaCompra
{
    public int Id { get; set; }

    public int FacturaProveedorId { get; set; }
    public FacturaProveedor? FacturaProveedor { get; set; }

    public EstadoCreacionFacturaCompra Estado { get; set; } = EstadoCreacionFacturaCompra.PorCrear;

    /// <summary>Prefijo de WO con que se aprobó (FCJ-2 pruebas / FCJ).</summary>
    [MaxLength(20)]
    public required string Prefijo { get; set; }

    /// <summary>La FCJ congelada (FcjParaCrearDto en JSON).</summary>
    public required string DatosJson { get; set; }

    /// <summary>Base + IVA (lo que WO guarda en TotalesDocumentos).</summary>
    [Column(TypeName = "decimal(18,2)")]
    public decimal Total { get; set; }

    [Column(TypeName = "decimal(18,2)")]
    public decimal NetoAPagar { get; set; }

    public int AprobadoPorUsuarioId { get; set; }

    [MaxLength(200)]
    public required string AprobadoPor { get; set; }

    public DateTime FechaAprobacion { get; set; }

    public decimal? NumeroWO { get; set; }

    public int? IdAsientoContableWO { get; set; }

    public DateTime? FechaCreacionWO { get; set; }

    [MaxLength(1000)]
    public string? MensajeError { get; set; }
}

/// <summary>
/// Parámetros de las facturas automáticas (una sola fila, Id = 1). Los edita el administrador.
/// </summary>
public class ConfiguracionFacturasProveedor
{
    public int Id { get; set; }

    /// <summary>
    /// Desde qué fecha toma el módulo facturas (XML) y remisiones (2026-12-07, pedido: solo noviembre y diciembre).
    /// Lo anterior no aparece en las bandejas; las FCJ viejas solo sirven de historial de retenciones.
    /// </summary>
    public DateOnly FechaInicio { get; set; } = new(2026, 11, 1);

    /// <summary>Diferencia máxima (faltante o sobrante) entre XML y remisiones para darla por buena. Pedido: $1.000.</summary>
    [Column(TypeName = "decimal(18,2)")]
    public decimal ToleranciaPesos { get; set; } = 1000m;

    /// <summary>Valor de la UVT del año (2026 = 52.374).</summary>
    [Column(TypeName = "decimal(18,2)")]
    public decimal ValorUvt { get; set; } = 52374m;

    /// <summary>Base mínima de la retención en la fuente por compras, en UVT (real en WO: 10).</summary>
    [Column(TypeName = "decimal(9,2)")]
    public decimal UmbralReteFuenteUvt { get; set; } = 10m;

    /// <summary>Base mínima de la ReteICA, en UVT (real en WO: 27).</summary>
    [Column(TypeName = "decimal(9,2)")]
    public decimal UmbralReteIcaUvt { get; set; } = 27m;

    /// <summary>Tarifa de retención en la fuente por compras cuando el proveedor no tiene historial (2,5 %).</summary>
    [Column(TypeName = "decimal(9,4)")]
    public decimal TarifaReteFuente { get; set; } = 2.5m;

    /// <summary>Prefijo de WO donde se crearán las FCJ (fase 2). "FCJ-2" = pruebas.</summary>
    [MaxLength(20)]
    public string PrefijoFacturaCompra { get; set; } = "FCJ-2";

    /// <summary>Interruptor de la fase 2 (grabar en WO). En la fase 1 siempre apagado.</summary>
    public bool CrearEnWorldOffice { get; set; }

    public DateTime? FechaActualizacion { get; set; }

    [MaxLength(200)]
    public string? ActualizadoPor { get; set; }
}
