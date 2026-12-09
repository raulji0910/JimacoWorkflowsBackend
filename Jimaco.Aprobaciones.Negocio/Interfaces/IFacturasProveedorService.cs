using Jimaco.Aprobaciones.Negocio.DTOs;

namespace Jimaco.Aprobaciones.Negocio.Interfaces;

/// <summary>Facturas de proveedor automáticas (XML ↔ RPJ ↔ OC → FCJ propuesta) — ver FacturasProveedorService.</summary>
public interface IFacturasProveedorService
{
    // Sincronizador (usuario de servicio).
    Task<SincronizacionRemisionesResultadoDto> SincronizarRemisionesAsync(IReadOnlyList<RemisionProveedorEntradaDto> remisiones, CancellationToken ct = default);
    Task<DepuracionRemisionesResultadoDto> DepurarRemisionesAsync(DepuracionRemisionesEntradaDto entrada, CancellationToken ct = default);

    // Pantalla (Rol.PuedeVerConciliacion; la configuración la cambia solo el administrador).
    Task<BandejaFacturasProveedorDto> ObtenerBandejaAsync(DateOnly desde, DateOnly hasta, int usuarioId, CancellationToken ct = default);
    Task<DetalleFacturaAutomaticaDto?> ObtenerDetalleAsync(int facturaId, int usuarioId, CancellationToken ct = default);
    Task<DetalleRemisionSinFacturaDto?> ObtenerDetalleRemisionAsync(int idAsientoContable, int usuarioId, CancellationToken ct = default);
    Task<ConfiguracionFacturasProveedorDto> ObtenerConfiguracionAsync(int usuarioId, CancellationToken ct = default);
    Task<ConfiguracionFacturasProveedorDto> ActualizarConfiguracionAsync(ActualizarConfiguracionFacturasProveedorDto dto, int usuarioId, CancellationToken ct = default);

    // Fase 2 (Rol.PuedeContabilizarFacturasProveedor): aprobar → el Sincronizador graba la FCJ en WO.
    Task<CrearFacturasCompraResultadoDto> AprobarAsync(CrearFacturasCompraDto dto, int usuarioId, CancellationToken ct = default);
    Task DescartarCreacionAsync(int creacionId, int usuarioId, CancellationToken ct = default);

    // FCJ de gasto (2026-12-09): facturas sin remisión (Manuales).
    Task<IReadOnlyList<CuentaGastoOpcionDto>> ListarCuentasGastoAsync(int usuarioId, CancellationToken ct = default);
    Task<IReadOnlyList<FacturaGastoPrevisualizacionDto>> PrevisualizarGastosAsync(PrevisualizarGastosDto dto, int usuarioId, CancellationToken ct = default);
    Task<CrearFacturasCompraResultadoDto> AprobarGastosAsync(PrevisualizarGastosDto dto, int usuarioId, CancellationToken ct = default);
    Task<NecesidadesCatalogoGastoDto> NecesidadesCatalogoGastoAsync(CancellationToken ct = default);
    Task<CatalogoGastoResultadoDto> SincronizarCatalogoGastoAsync(CatalogoGastoEntradaDto entrada, CancellationToken ct = default);

    // Sincronizador --documentos.
    Task<PendientesFacturasCompraDto> ListarPendientesCreacionAsync(CancellationToken ct = default);
    Task ConfirmarCreadaAsync(int creacionId, FacturaCompraCreadaDto dto, CancellationToken ct = default);
    Task ReportarErrorCreacionAsync(int creacionId, string mensaje, CancellationToken ct = default);
}
