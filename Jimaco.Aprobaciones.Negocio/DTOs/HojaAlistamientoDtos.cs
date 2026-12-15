namespace Jimaco.Aprobaciones.Negocio.DTOs;

/// <summary>Una Remisión real de World Office que aportó cantidad a un renglón puntual (2026-10-26) — un mismo renglón puede tener varias si se despachó en partes.</summary>
public record DespachoRemisionDto(string NumeroRemision, DateTime Fecha, decimal Cantidad);

/// <summary>Un renglón de una Hoja de Alistamiento, con lo pedido, lo que Transporte ya tiene disponible, y lo que World Office ya remisionó.</summary>
public record RenglonHojaAlistamientoDto(
    int Id,
    string? Codigo,
    string Descripcion,
    decimal Cantidad,
    string? UnidadMedida,
    decimal CantidadDisponible,
    // Suma de DespachosRemision — informativo, ya está implícito en la lista, pero evita que el
    // frontend tenga que sumarlo.
    decimal CantidadRemisionada,
    IReadOnlyList<DespachoRemisionDto> DespachosRemision,
    // ---- Llegadas por RPJ (2026-12-15) — ver DocumentoVinculado.LlegadasActualizadas ----
    decimal CantidadRecibida = 0,
    decimal CantidadComprada = 0,
    // Lo que Logística marcó como sacado de inventario (en renglones marcados antes de las RPJ, la
    // parte que no explica lo recibido).
    decimal CantidadInventario = 0,
    // Comprado en OC que todavía no llega por RPJ.
    decimal FaltaPorLlegar = 0,
    // Lo que NO se compró en ninguna OC de esta COT (o la OC compartida no alcanzó): tiene que salir de inventario.
    decimal DebeSalirDeInventario = 0,
    IReadOnlyList<LlegadaRpjDto>? Llegadas = null,
    /// <summary>Lo que Logística marcó a mano ANTES de las llegadas por RPJ, cuando explica más de lo que hoy dan RPJ + inventario (se respeta, opción A del usuario 2026-12-15). Null si no aplica.</summary>
    decimal? MarcadoAntesDeRpj = null);

/// <summary>Una llegada por RPJ a una OC de la COT (2026-12-15), con la cantidad que le tocó a esta COT.</summary>
public record LlegadaRpjDto(string NumeroOrdenCompra, string NumeroRemisionProveedor, DateTime Fecha, decimal Cantidad);

/// <summary>Algo comprado/recibido en una OC de la COT con un código que la COT no tiene (2026-12-15) — informativo.</summary>
public record ProductoFueraDeCotizacionDto(string? Codigo, string Descripcion, string NumeroOrdenCompra, decimal Comprada, decimal Recibida);

/// <summary>Lo comprado y recibido de un código de la COT, ya repartido a esta COT (OC compartidas incluidas).</summary>
public record LlegadaCodigoInputDto(string Codigo, decimal Comprada, decimal Recibida, IReadOnlyList<LlegadaRpjDto> Detalle);

/// <summary>
/// Lo que manda el Sincronizador por cada Hoja pendiente (2026-12-15): TODOS los códigos de la COT
/// (en 0 si no hay OC/RPJ), así una RPJ anulada o editada en WO también se refleja.
/// </summary>
public record LlegadasHojaInputDto(
    string PrefijoOrigen,
    string NumeroReferencia,
    IReadOnlyList<LlegadaCodigoInputDto> Codigos,
    IReadOnlyList<ProductoFueraDeCotizacionDto> FueraDeCotizacion);

/// <summary>
/// Una OC que comparte una Hoja de Alistamiento con otras (misma Cotización real de WO ligada a más
/// de una OC) — ver la nota de agrupación en HojaAlistamientoResumenDto.
/// </summary>
public record OcVinculadaAlistamientoDto(int InstanciaDocumentoId, string? NumeroReferencia);

/// <summary>Una Hoja de Alistamiento completa (cabecera + renglones) — vista propia, sin el resto de la OC.</summary>
public record HojaAlistamientoDetalleDto(
    int Id,
    IReadOnlyList<OcVinculadaAlistamientoDto> Ocs,
    string NumeroReferencia,
    string? Cliente,
    string? Direccion,
    string? Ciudad,
    string? Telefono,
    string? CampoEntrega,
    // Momento en que Gerencia Comercial aprobó el primer paso de la OC (no cuándo se generó la
    // hoja) — es el reloj real de Transporte, ver HojaAlistamientoService. Si la hoja es compartida
    // por varias OC, es la aprobación MÁS ANTIGUA entre ellas.
    DateTime FechaAprobacionComercial,
    bool Completa,
    // Informativo para Logística (pedido explícito del usuario, 2026-10-09) — misma fórmula que usa
    // el PDF real de la Hoja de Alistamiento (DocumentoPdfGenerador.AgregarHojaAlistamiento):
    // Subtotal = Σ Total de cada renglón, TotalIva = Σ Total×%IVA, Total = Subtotal + TotalIva.
    decimal Subtotal,
    decimal TotalIva,
    decimal Total,
    // Remisionado (2026-10-26, llevado a nivel de renglón — ver RenglonHojaAlistamientoDto):
    // Remisionado = TODOS los renglones están 100% remisionados; RemisionadoParcial = al menos uno
    // tiene algo remisionado pero no todos llegaron a su cantidad pedida. Independiente de Completa:
    // una hoja puede estar incompleta/atrasada en nuestro control Y remisionada en WO al mismo tiempo.
    bool Remisionado,
    bool RemisionadoParcial,
    IReadOnlyList<RenglonHojaAlistamientoDto> Renglones,
    // Llegadas por RPJ (2026-12-15): true cuando el Sincronizador ya le calcula lo recibido a esta
    // hoja — la pantalla muestra "Recibido (RPJ)" y el campo manual pasa a ser "De inventario".
    bool UsaLlegadasRpj = false,
    DateTime? LlegadasActualizadas = null,
    IReadOnlyList<ProductoFueraDeCotizacionDto>? ProductosFueraDeCotizacion = null);

/// <summary>
/// Cantidad que Logística marca a mano en un renglón. En una hoja con llegadas por RPJ
/// (UsaLlegadasRpj) es SOLO lo que sale de inventario — lo recibido lo suma el sistema; en las demás
/// (Ferrealiados, hojas sin datos de RPJ) es la cantidad disponible de siempre.
/// </summary>
public record ActualizarCantidadRenglonDto(int RenglonId, decimal CantidadDisponible);

public record ActualizarCantidadesDisponiblesDto(IReadOnlyList<ActualizarCantidadRenglonDto> Renglones);

/// <summary>
/// Una Cotización con Hoja de Alistamiento activa que todavía no está marcada como remisionada —
/// el Sincronizador pide esta lista periódicamente y busca cada una en las Remisiones reales de WO
/// (patrón "pedir y recoger", igual que el Comprobante de Egreso).
/// </summary>
public record PendienteRemisionDto(string PrefijoOrigen, string NumeroReferencia);

/// <summary>
/// Una Cotización con Hoja de Alistamiento activa que todavía NO está Completa (le falta disponible
/// en al menos un renglón) — 2026-10-14, independiente de si ya está Remisionada o no. Antes el
/// Sincronizador reusaba <see cref="PendienteRemisionDto"/> para decidir qué refrescar, pero eso
/// corta el refresco en cuanto se marca Remisionada aunque Transporte todavía no haya terminado de
/// alistarla (caso real: Hoja 16159, Remisionada pero con ítems sin completar, que dejó de
/// refrescarse) — por eso esta lista es independiente, con su propio criterio de corte.
/// </summary>
public record PendienteRefrescoDto(string PrefijoOrigen, string NumeroReferencia);

/// <summary>
/// Llegadas por RPJ (2026-12-15, ajuste del usuario): una OC de nuestro flujo ligada a una Hoja de
/// Alistamiento (cada copia de DocumentoVinculado apunta a su OC). Solo las RPJ de ESTAS OC cuentan
/// como llegada para esa Hoja — no cualquier OC de WO que mencione el número de la COT.
/// </summary>
public record OcLigadaHojaDto(string PrefijoOrigen, string NumeroReferencia, string PrefijoOrdenCompra, string NumeroOrdenCompra);

/// <summary>Un renglón real de la Remisión (código + cantidad), para cruzar contra los renglones de la Hoja.</summary>
public record RenglonRemisionadoDto(string? Codigo, decimal Cantidad);

/// <summary>
/// Lo que el Sincronizador reporta cuando encuentra, en una Remisión real, el cruce con una
/// Cotización pendiente — ahora con los renglones reales de esa Remisión (2026-10-26), para aplicar
/// la cantidad solo a los ítems que de verdad coinciden por Código, no al documento completo.
/// </summary>
public record MarcarRemisionadaDto(string PrefijoOrigen, string NumeroReferencia, string NumeroRemision, DateTime Fecha, IReadOnlyList<RenglonRemisionadoDto> Renglones);

/// <summary>
/// Una fila del dashboard de alistamiento — una Hoja de Alistamiento física (una Cotización real de
/// WO), para Transporte (gestiona) y Gerencia Comercial (supervisa). Una misma Cotización puede
/// venir ligada a más de una OC (World Office genera una copia de DocumentoVinculado por cada una),
/// pero acá se agrupan por Prefijo+Número real y se muestran UNA sola vez — pedido explícito del
/// usuario (2026-09-29): "el alistamiento acá solo debe aparecer una vez", aunque el control de OC
/// en el resto del sistema siga siendo por separado. <see cref="DocumentoVinculadoId"/> es una fila
/// representante del grupo (cualquiera de las copias sirve para entrar al detalle, que ya devuelve
/// la info fusionada).
/// </summary>
public record HojaAlistamientoResumenDto(
    int DocumentoVinculadoId,
    IReadOnlyList<OcVinculadaAlistamientoDto> Ocs,
    string NumeroReferenciaHoja,
    string? Cliente,
    // "CAMPO ENTREGA - CIUDAD - DIRECCION" de la Hoja de Alistamiento real (Personalizado2 en WO) —
    // para filtrar/ubicar en el dashboard (pedido explícito del usuario, 2026-09-30).
    string? CampoEntrega,
    // Quien elaboró la Cotización en WO — mismo pedido, para filtrar por emisor.
    string? ElaboradoPor,
    // Aprobación MÁS ANTIGUA entre las OC del grupo — apenas una se aprueba, Transporte ya puede
    // empezar a alistar esta Cotización.
    DateTime FechaAprobacionComercial,
    bool Completa,
    // true cuando sigue incompleta y ya pasó el umbral configurado (Alistamiento:HorasUmbralAlerta) desde FechaAprobacionComercial.
    bool EnAlerta,
    int TotalRenglones,
    int RenglonesCompletos,
    // Informativo para Logística — mismo cálculo que el PDF real (ver nota en HojaAlistamientoDetalleDto).
    decimal Total,
    bool Remisionado,
    bool RemisionadoParcial,
    // Cuándo pasó a completa (UTC) — para subir las recién completadas en el dashboard (2026-11-11).
    DateTime? FechaCompletada = null);
