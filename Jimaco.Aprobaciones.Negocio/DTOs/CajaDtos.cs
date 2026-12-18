using Jimaco.Aprobaciones.Modelo.Entidades;

namespace Jimaco.Aprobaciones.Negocio.DTOs;

// ---- Cajas menores (2026-11-27) ----

/// <summary>Una caja con su saldo en tiempo real y lo que puede hacer quien la consulta.</summary>
public record CajaResumenDto(
    int Id,
    Empresa Empresa,
    string Nombre,
    decimal Tope,
    decimal SaldoMinimoAlerta,
    decimal SaldoActual,
    // Plata en manos de alguien: giros abiertos (sin legalizar).
    int GirosAbiertos,
    decimal ValorGirosAbiertos,
    // Vueltas que alguien debe devolver.
    int GirosConVueltaPendiente,
    decimal ValorVueltasPendientes,
    // Cuánto falta para llegar al tope (sugerencia de recarga; 0 si ya está en el tope o más).
    decimal FaltaParaTope,
    bool SaldoBajo,
    bool EsAdministrador,
    bool EsGirador,
    DateTime? FechaActualizacion,
    string? ActualizadoPor,
    // "Exigir giro a las OC" (null = apagado) y las OC que hoy lo están esperando (llegaron después).
    DateTime? ExigirGiroDesde,
    int OrdenesEsperandoGiro,
    decimal ValorOrdenesEsperandoGiro,
    int HorasCorreccionGirador = 24);

public record ConceptoCajaDto(int Id, string Nombre, bool Activo, bool EsPagoOrdenCompra = false);

public record GuardarConceptoCajaDto(string Nombre, bool Activo = true);

/// <summary><paramref name="HorasCorreccionGirador"/> null = no cambia.</summary>
public record ActualizarCajaDto(decimal Tope, decimal SaldoMinimoAlerta, bool ExigirGiro = false, int? HorasCorreccionGirador = null);

public record BeneficiarioCajaDto(int Id, string Nombre, string Cedula, string? Telefono, string? Correo, bool? EsInterno, bool Activo);

public record GuardarBeneficiarioCajaDto(string Nombre, string Cedula, string? Telefono, string? Correo, bool? EsInterno, bool Activo = true);

public record RegistrarRecargaDto(decimal Valor, string? Nota);

/// <summary>Arqueo: el administrador cuenta el efectivo; si no cuadra con el sistema se ajusta por la diferencia.</summary>
public record RegistrarArqueoDto(decimal EfectivoContado, string? Motivo);

public record ResultadoArqueoDto(decimal SaldoSistema, decimal EfectivoContado, decimal Diferencia, MovimientoCajaDto? Ajuste);

public record CrearGiroCajaDto(
    int BeneficiarioId,
    // Con OC se ignora: el giro queda con el concepto fijo "PAGO ORDEN DE COMPRA" de la caja.
    int? ConceptoId,
    decimal ValorEntregado,
    string? Nota,
    // OC de contado hasta $300.000 que se pagan con este giro (pueden ser varias). Vacío = vale normal.
    IReadOnlyList<int>? OrdenesCompraIds);

/// <summary>
/// Legalización cuadrada (2026-12-03): lo utilizado no puede pasar de lo girado y en el mismo paso se
/// registran las vueltas que entrega la persona. Utilizado + vueltas tiene que dar exacto lo girado.
/// </summary>
/// <summary>
/// Legalización cuadrada. En un giro de OC (con vuelta pendiente) va <paramref name="PagosOc"/> con lo que de verdad
/// se pagó por cada OC; ahí <paramref name="ValorGastado"/> se ignora (es la suma de los pagos) y
/// <paramref name="ValorVueltas"/> son las vueltas que entrega ahora, además de las ya recibidas.
/// </summary>
public record LegalizarGiroCajaDto(decimal ValorGastado, string? Nota, decimal? ValorVueltas = null,
    IReadOnlyList<PagoOrdenCompraGiroDto>? PagosOc = null, IReadOnlyList<OtroGastoGiroDto>? OtrosGastos = null);

/// <summary>Plata del giro de OC usada en otra cosa: concepto de la caja + valor.</summary>
public record OtroGastoGiroDto(int ConceptoCajaId, decimal Valor);

public record OtroGastoGiroResumenDto(int ConceptoCajaId, string Concepto, decimal Valor);

public record PagoOrdenCompraGiroDto(int InstanciaDocumentoId, decimal ValorPagado);

/// <summary>Archivo recibido para adjuntar a un giro (el controlador abre el stream).</summary>
public record ArchivoGiroCajaDto(string NombreArchivo, string? ContentType, Stream Contenido);

public record AdjuntoGiroCajaDto(int Id, EtapaAdjuntoGiroCaja Etapa, string NombreArchivo, string ContentType, long TamanoBytes,
    DateTime Fecha, string SubidoPor);

public record RecibirVueltaDto(decimal Valor, string? Nota);

public record AnularDto(string Motivo);

/// <summary><paramref name="ValorPagado"/>: lo que de verdad se pagó (igual a <paramref name="Valor"/> si no hubo diferencia).
/// <paramref name="Liberada"/> (2026-12-18): la plata de esta OC no se usó y la OC se puede pagar en otro giro
/// (<paramref name="PagadaEnGiroNumero"/> = el giro que la pagó después, si ya hay uno).
/// <paramref name="PuedeMarcarNoUsada"/>: el administrador puede ratificar aquí que esa plata no se usó.</summary>
public record OrdenCompraGiroDto(int InstanciaDocumentoId, string? NumeroReferencia, string? Proveedor, decimal Valor, string? PasoActual,
    decimal ValorPagado, bool Liberada = false, DateTime? FechaLiberacion = null, string? LiberadaPor = null, string? MotivoLiberacion = null,
    int? PagadaEnGiroNumero = null, bool PuedeMarcarNoUsada = false);

/// <summary>OC de contado esperando el pago en efectivo del asistente (paso que exige giro) y sin giro todavía.</summary>
public record OrdenCompraPendientePagoDto(int InstanciaDocumentoId, string? NumeroReferencia, string? Proveedor, decimal Valor,
    DateTime FechaCreacion, string PasoActual);

public record MovimientoCajaDto(
    int Id,
    TipoMovimientoCaja Tipo,
    decimal Valor,
    decimal SaldoDespues,
    DateTime Fecha,
    string Usuario,
    string? Nota,
    int? GiroId,
    int? GiroNumero,
    string? Beneficiario,
    string? Concepto,
    bool Anulado,
    string? MotivoAnulacion,
    string? AnuladoPor,
    DateTime? FechaAnulacion);

public record GiroCajaResumenDto(
    int Id,
    int Numero,
    EstadoGiroCaja Estado,
    DateTime Fecha,
    string Beneficiario,
    string BeneficiarioCedula,
    string Concepto,
    decimal ValorEntregado,
    decimal? ValorLegalizado,
    decimal VueltaPendiente,
    string GiradoPor,
    // Horas desde el giro (abierto) o desde la legalización (vuelta pendiente) — para resaltar los atrasados.
    double HorasPendiente,
    IReadOnlyList<string> OrdenesCompra,
    // Detalle para las tablas (2026-12-03): notas y cuántos archivos tiene.
    string? Nota = null,
    string? NotaLegalizacion = null,
    int CantidadAdjuntos = 0);

/// <summary>Filtros de las pestañas Pendientes y Giros (2026-12-03: las mismas búsquedas que el historial).</summary>
public record FiltroGirosCajaDto(
    bool SoloPendientes = false,
    EstadoGiroCaja? Estado = null,
    int? ConceptoId = null,
    DateTime? Desde = null,
    DateTime? Hasta = null,
    string? Texto = null,
    int Pagina = 1,
    int TamanoPagina = 50);

public record GirosCajaPaginaDto(IReadOnlyList<GiroCajaResumenDto> Giros, int Total, decimal TotalEntregado);

public record GiroCajaDto(
    int Id,
    int CajaId,
    Empresa Empresa,
    int Numero,
    EstadoGiroCaja Estado,
    DateTime Fecha,
    BeneficiarioCajaDto Beneficiario,
    ConceptoCajaDto Concepto,
    decimal ValorEntregado,
    string? Nota,
    string GiradoPor,
    decimal? ValorLegalizado,
    DateTime? FechaLegalizacion,
    string? LegalizadoPor,
    string? NotaLegalizacion,
    decimal ValorVueltasRecibidas,
    decimal VueltaPendiente,
    bool TieneSoporte,
    string? SoporteNombreArchivo,
    DateTime? FechaAnulacion,
    string? AnuladoPor,
    string? MotivoAnulacion,
    IReadOnlyList<OrdenCompraGiroDto> OrdenesCompra,
    IReadOnlyList<MovimientoCajaDto> Movimientos,
    IReadOnlyList<AdjuntoGiroCajaDto> Adjuntos,
    // Si quien consulta puede anular/corregir este giro (administrador, o quien lo giró dentro del plazo).
    bool PuedeAnular = false,
    IReadOnlyList<OtroGastoGiroResumenDto>? OtrosGastos = null);

public record FiltroHistorialCajaDto(
    DateTime? Desde = null,
    DateTime? Hasta = null,
    TipoMovimientoCaja? Tipo = null,
    int? BeneficiarioId = null,
    int? ConceptoId = null,
    string? Texto = null,
    bool IncluirAnulados = true,
    int Pagina = 1,
    int TamanoPagina = 50);

/// <summary>
/// Flujo de OC de contado con tope de valor (ej. "OC Contado hasta $300.000"): el administrador elige
/// en qué paso se entrega el efectivo de la caja (ahí se exige el giro para aprobar), o ninguno.
/// </summary>

public record HistorialCajaDto(IReadOnlyList<MovimientoCajaDto> Movimientos, int Total, decimal TotalEntradas, decimal TotalSalidas);
