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
    IReadOnlyList<RemisionProveedorRenglonEntradaDto> Renglones);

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
    bool? CuadraOrdenCompra = null);

public record RemisionSinFacturaDto(
    int Numero,
    DateOnly Fecha,
    string NitProveedor,
    string NombreProveedor,
    decimal Subtotal,
    decimal Iva,
    IReadOnlyList<int> OrdenesCompra,
    int Dias,
    string? Elaboro);

public record ResumenFacturasAutomaticasDto(
    int Listas,
    int RevisarRetenciones,
    int ConDiferencia,
    int FaltaRemision,
    int Manuales,
    int Registradas,
    int Coinciden,
    int Difieren,
    int RemisionesSinFactura);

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
    string? ActualizadoPor);

public record ActualizarConfiguracionFacturasProveedorDto(
    decimal ToleranciaPesos,
    decimal ValorUvt,
    decimal UmbralReteFuenteUvt,
    decimal UmbralReteIcaUvt,
    decimal TarifaReteFuente,
    string PrefijoFacturaCompra);
