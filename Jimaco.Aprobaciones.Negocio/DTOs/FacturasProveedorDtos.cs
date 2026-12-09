using Jimaco.Aprobaciones.Negocio.FacturasProveedor;

namespace Jimaco.Aprobaciones.Negocio.DTOs;

// Facturas de proveedor automáticas (2026-12-04). Ver MotorFacturasProveedor.

// ---- Lo que sube el Sincronizador (modo --conciliacion) ----

public record RemisionProveedorRenglonEntradaDto(
    int IdRenglonWO,
    int IdInventario,
    string? Codigo,
    string Descripcion,
    decimal Cantidad,
    decimal ValorUnitario,
    decimal PorcentajeIva,
    string? Bodega,
    string? Unidad,
    string? CuentaInventario,
    string? CuentaIva,
    int? NumeroOrdenCompra,
    int? IdAsientoFacturaCompra,
    int? NumeroFacturaCompra,
    int? FormaPagoOrdenCompra = null,
    decimal? CantidadOrdenCompra = null,
    decimal? ValorUnitarioOrdenCompra = null);

public record RemisionProveedorEntradaDto(
    int IdAsientoContable,
    int Numero,
    DateOnly Fecha,
    int IdTerceroProveedor,
    string NitProveedor,
    string NombreProveedor,
    string? Referencia,
    string? Elaboro,
    bool Anulada,
    bool AplicaReteIca,
    decimal TarifaIca,
    int? IdPropiedadRetencion,
    IReadOnlyList<RemisionProveedorRenglonEntradaDto> Renglones,
    // Para grabar la FCJ (fase 2): Terceros.Plazo y la sucursal (IdDirecciónExterno) de la RPJ.
    int PlazoProveedor = 0,
    int? IdDireccionProveedor = null);

public record SincronizacionRemisionesResultadoDto(int Nuevas, int Actualizadas);

/// <summary>Al final de la subida por lotes: las RPJ de la ventana que no vinieron se borraron en WO.</summary>
public record DepuracionRemisionesEntradaDto(DateOnly Desde, IReadOnlyList<int> IdsAsientoContable);

public record DepuracionRemisionesResultadoDto(int Eliminadas);

// ---- Pantalla ----

public record FacturaAutomaticaDto(
    int FacturaId,
    string Numero,
    DateOnly FechaEmision,
    string NitProveedor,
    string NombreProveedor,
    decimal Subtotal,
    decimal Iva,
    decimal Total,
    EstadoFacturaAutomatica Estado,
    IReadOnlyList<int> Remisiones,
    IReadOnlyList<int> OrdenesCompra,
    decimal? DiferenciaSubtotal,
    decimal? DiferenciaIva,
    decimal? ReteFuente,
    decimal? ReteIca,
    decimal? NetoAPagar,
    bool? Contado,
    string Detalle,
    IReadOnlyList<string> Avisos,
    int? FacturaCompraNumero,
    ResultadoComparacion? Comparacion,
    IReadOnlyList<string> DiferenciasComparacion,
    // Si la propuesta habría quedado "Lista para crear" (en las registradas: lo que habría hecho el sistema solo).
    bool? PropuestaSegura = null,
    // Tercer lado del cruce: lo recibido valorado a precio de la OC y su diferencia con la remisión.
    decimal? ValorSegunOrdenCompra = null,
    decimal? DiferenciaOrdenCompra = null,
    bool? CuadraOrdenCompra = null,
    // Fase 2: la creación en WO de esta factura (si Contabilidad la aprobó).
    int? CreacionId = null,
    string? DocumentoWO = null,
    string? MensajeError = null,
    string? AprobadoPor = null,
    DateTime? FechaAprobacion = null);

public record RemisionSinFacturaDto(
    int Numero,
    DateOnly Fecha,
    string NitProveedor,
    string NombreProveedor,
    decimal Subtotal,
    decimal Iva,
    IReadOnlyList<int> OrdenesCompra,
    int Dias,
    string? Elaboro,
    int IdAsientoContable = 0);

/// <summary>
/// Detalle de una RPJ sin factura (2026-12-07): la OC, la remisión renglón por renglón contra la OC y las facturas del
/// proveedor que llegaron pero no se cruzaron (a veces la factura sí llegó, con otro valor).
/// </summary>
public record DetalleRemisionSinFacturaDto(
    RemisionSinFacturaDto Remision,
    RemisionDetalleDto Detalle,
    IReadOnlyList<OrdenCompraCruceDto> OrdenesCompra,
    decimal ValorSegunOrdenCompra,
    bool CuadraOrdenCompra,
    IReadOnlyList<FacturaAutomaticaDto> FacturasDelProveedor);

public record ResumenFacturasAutomaticasDto(
    int Listas,
    int RevisarRetenciones,
    int ConDiferencia,
    int FaltaRemision,
    int Manuales,
    int Registradas,
    int Coinciden,
    int Difieren,
    int RemisionesSinFactura,
    int Aprobadas = 0,
    int ConError = 0);

public record BandejaFacturasProveedorDto(
    DateOnly Desde,
    DateOnly Hasta,
    ResumenFacturasAutomaticasDto Resumen,
    IReadOnlyList<FacturaAutomaticaDto> Facturas,
    IReadOnlyList<RemisionSinFacturaDto> RemisionesSinFactura,
    DateTime? UltimaSincronizacionRemisiones,
    ConfiguracionFacturasProveedorDto Configuracion);

public record RenglonRemisionDto(
    string? Codigo,
    string Descripcion,
    decimal Cantidad,
    decimal ValorUnitario,
    decimal Base,
    decimal PorcentajeIva,
    string? CuentaInventario,
    int? NumeroOrdenCompra,
    decimal? CantidadOrdenCompra = null,
    decimal? ValorUnitarioOrdenCompra = null);

/// <summary>Una OC del cruce: su valor en WO y lo que esta factura recibe de ella, a precio de la OC.</summary>
public record OrdenCompraCruceDto(
    int Numero,
    DateOnly? Fecha,
    string? Emisor,
    decimal? Subtotal,
    decimal? Iva,
    decimal RecibidoEnEstaFactura,
    decimal RecibidoAPrecioOc);

public record RemisionDetalleDto(
    int Numero,
    DateOnly Fecha,
    string? Elaboro,
    decimal Subtotal,
    decimal Iva,
    IReadOnlyList<RenglonRemisionDto> Renglones);

public record RetencionesXmlDto(decimal ReteFuente, decimal ReteIca, decimal ReteIva);

public record FacturaCompraRegistradaDto(
    int Numero,
    DateOnly Fecha,
    decimal Base,
    decimal Iva,
    decimal ReteFuente,
    decimal ReteIca,
    decimal ReteIva,
    bool Contado,
    decimal Neto);

public record DetalleFacturaAutomaticaDto(
    FacturaAutomaticaDto Factura,
    IReadOnlyList<RenglonComparacionDto> RenglonesFactura,
    IReadOnlyList<RemisionDetalleDto> Remisiones,
    FcjPropuesta? Propuesta,
    RetencionesXmlDto RetencionesXml,
    FacturaCompraRegistradaDto? FacturaCompra,
    IReadOnlyList<OrdenCompraCruceDto>? OrdenesCompra = null);

public record ConfiguracionFacturasProveedorDto(
    decimal ToleranciaPesos,
    decimal ValorUvt,
    decimal UmbralReteFuenteUvt,
    decimal UmbralReteIcaUvt,
    decimal TarifaReteFuente,
    string PrefijoFacturaCompra,
    bool CrearEnWorldOffice,
    DateTime? FechaActualizacion,
    string? ActualizadoPor,
    DateOnly? FechaInicio = null);

public record ActualizarConfiguracionFacturasProveedorDto(
    decimal ToleranciaPesos,
    decimal ValorUvt,
    decimal UmbralReteFuenteUvt,
    decimal UmbralReteIcaUvt,
    decimal TarifaReteFuente,
    string PrefijoFacturaCompra,
    // Interruptor de la fase 2 (null = no se toca).
    bool? CrearEnWorldOffice = null,
    // Desde qué fecha toma facturas y remisiones (null = no se toca).
    DateOnly? FechaInicio = null);

// ---- Fase 2: aprobar y grabar la FCJ en WO (2026-12-07) ----

/// <summary>
/// Una factura que Contabilidad aprueba. Revisada: confirma que revisó una factura de "Revisar" (obligatorio
/// para esas). ReteFuente/ReteIca: los valores que fija Contabilidad (null = los calculados).
/// </summary>
public record AprobacionFacturaProveedorDto(int FacturaId, bool Revisada = false, decimal? ReteFuente = null, decimal? ReteIca = null);

public record CrearFacturasCompraDto(IReadOnlyList<AprobacionFacturaProveedorDto> Facturas);

public record CrearFacturasCompraResultadoDto(int Aprobadas, IReadOnlyList<string> Rechazadas);

/// <summary>Un renglón de RPJ que la FCJ factura (el writer copia el renglón de WO y lo cruza).</summary>
public record RenglonFcjDto(int IdRenglonRpj, int IdInventario, decimal Cantidad, decimal ValorUnitario, decimal PorcentajeIva);

/// <summary>
/// La FCJ CONGELADA al aprobar: lo que graba el Sincronizador (encabezado, renglones de las RPJ y asiento)
/// y lo que muestra la bandeja después (remisiones y propuesta tal como se aprobaron).
/// </summary>
public record FcjCongeladaDto(
    int FacturaId,
    DateOnly Fecha,
    string NumeroFactura,
    int IdTerceroProveedor,
    string NitProveedor,
    int? IdDireccionProveedor,
    int PlazoProveedor,
    string? OrdenesCompra,
    int FormaPago,
    int IdTerceroElabora,
    string UsuarioWO,
    IReadOnlyList<RenglonFcjDto> Renglones,
    FcjPropuesta Propuesta,
    IReadOnlyList<RemisionProveedor> Remisiones);

public record PendienteFacturaCompraDto(int CreacionId, string Prefijo, FcjCongeladaDto Datos);

// Gastos va APARTE (2026-12-09): un Sincronizador viejo no lo conoce, lo ignora y no intenta grabar un gasto como CREM.
public record PendientesFacturasCompraDto(bool CrearEnWorldOffice, int EnCola, IReadOnlyList<PendienteFacturaCompraDto> Pendientes,
    IReadOnlyList<PendienteFacturaGastoDto>? Gastos = null);

public record FacturaCompraCreadaDto(string Prefijo, decimal Numero, int IdAsientoContable);

public record ErrorCreacionFacturaCompraDto(string Mensaje);

// ---- FCJ de GASTO (2026-12-09): facturas sin remisión, FC con producto de servicio ----

/// <summary>Lo que el Sincronizador necesita leer de WO: los códigos de las cuentas del selector y los NIT de los XML.</summary>
public record NecesidadesCatalogoGastoDto(IReadOnlyList<string> Codigos, IReadOnlyList<string> Nits);

public record ProductoGastoEntradaDto(int IdInventario, string Codigo, string Descripcion, string? Unidad, IReadOnlyList<CuentaContabilizacionGasto> Cuentas);

public record TerceroProveedorEntradaDto(
    int IdTercero,
    string Nit,
    string Nombre,
    int? IdPropiedadRetencion,
    bool AplicaReteIca,
    decimal TarifaIca,
    int Plazo,
    int? IdDireccion,
    IReadOnlyList<string> ProductosRecientes);

/// <summary>Se reemplaza completo: productos de las cuentas del selector y proveedores de los XML.</summary>
public record CatalogoGastoEntradaDto(IReadOnlyList<ProductoGastoEntradaDto> Productos, IReadOnlyList<TerceroProveedorEntradaDto> Terceros);

public record CatalogoGastoResultadoDto(int Productos, int Terceros);

/// <summary>Una cuenta del selector (TiposGiro) y si tiene producto de servicio en WO para poder grabarla.</summary>
public record CuentaGastoOpcionDto(int Id, string Nombre, string? Grupo, string CodigoCuenta, string? CodigoProducto, bool Disponible);

/// <summary>La cuenta escogida para el renglón de una tasa de IVA.</summary>
public record RenglonGastoSeleccionDto(decimal PorcentajeIva, int? TipoGiroId);

/// <summary>El IVA que el contador le pone a una línea del XML (Indice = posición de la línea, desde 0).</summary>
public record CambioIvaLineaDto(int Indice, decimal PorcentajeIva);

/// <summary>Una línea del XML en el diálogo: el IVA que trae y el que se usa (distinto si el contador lo cambió).</summary>
public record LineaGastoDto(int Indice, string Descripcion, decimal Cantidad, decimal Subtotal, decimal? PorcentajeIvaXml, decimal PorcentajeIva);

/// <summary>
/// Una factura de gasto: forma de pago (1 contado, 2 crédito) y la cuenta de cada tasa de IVA. Revisada/ReteFuente/ReteIca
/// como en las de remisión (solo al aprobar).
/// </summary>
public record FacturaGastoSeleccionDto(
    int FacturaId,
    int FormaPago,
    IReadOnlyList<RenglonGastoSeleccionDto> Renglones,
    bool Revisada = false,
    decimal? ReteFuente = null,
    decimal? ReteIca = null,
    IReadOnlyList<CambioIvaLineaDto>? CambiosIva = null);

public record PrevisualizarGastosDto(IReadOnlyList<FacturaGastoSeleccionDto> Facturas);

/// <summary>Un grupo de IVA de la factura (un renglón de la FCJ), con la cuenta escogida o la sugerida.</summary>
public record GrupoIvaGastoDto(decimal PorcentajeIva, decimal Base, decimal Iva, IReadOnlyList<string> Descripciones, int? TipoGiroId, bool Sugerida);

/// <summary>
/// La FCJ de gasto que saldría: Error = no se puede crear (con el motivo); Propuesta null mientras falte escoger cuentas.
/// </summary>
public record FacturaGastoPrevisualizacionDto(
    int FacturaId,
    string Numero,
    DateOnly FechaEmision,
    string NitProveedor,
    string NombreProveedor,
    decimal Subtotal,
    decimal Iva,
    decimal Total,
    int FormaPago,
    IReadOnlyList<GrupoIvaGastoDto> Grupos,
    FcjPropuesta? Propuesta,
    string? Error,
    string? TipoProveedor,
    IReadOnlyList<LineaGastoDto>? Lineas = null);

/// <summary>La FCJ de gasto CONGELADA al aprobar: lo que graba el Sincronizador (FC sin cruces).</summary>
public record FcjGastoCongeladaDto(
    int FacturaId,
    DateOnly Fecha,
    string NumeroFactura,
    int IdTerceroProveedor,
    string NitProveedor,
    int? IdDireccionProveedor,
    int PlazoProveedor,
    int FormaPago,
    int IdTerceroElabora,
    string UsuarioWO,
    IReadOnlyList<RenglonGasto> Renglones,
    FcjPropuesta Propuesta);

public record PendienteFacturaGastoDto(int CreacionId, string Prefijo, FcjGastoCongeladaDto Datos);
