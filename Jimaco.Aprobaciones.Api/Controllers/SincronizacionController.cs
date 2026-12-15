using Jimaco.Aprobaciones.Modelo.Entidades;
using Jimaco.Aprobaciones.Negocio.DTOs;
using Jimaco.Aprobaciones.Negocio.Interfaces;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Filters;

namespace Jimaco.Aprobaciones.Api.Controllers;

/// <summary>
/// Endpoints que usa Jimaco.Aprobaciones.Sincronizador (no la UI) para reflejar en World Office la
/// aprobación del primer paso de un documento sincronizado — ver "Escritura de vuelta a World
/// Office" en CLAUDE.md. El Sincronizador ya se autentica como un Usuario normal (usuario de
/// servicio) vía /api/auth/login, así que estos endpoints solo requieren estar logueado, igual
/// que el resto de DocumentosController.
/// </summary>
[ApiController]
[Route("api/[controller]")]
[Authorize]
public class SincronizacionController(IInstanciaDocumentoService instanciaService, IHojaAlistamientoService hojaAlistamientoService,
    ICuentasPorPagarService cuentasPorPagarService, IConfiguracionCuentasPorPagarService configuracionCuentasPorPagarService,
    IConciliacionService conciliacionService, ICatalogoWOService catalogoWOService, ICotizacionService cotizacionService,
    IConfiguracionDocumentosWOService configuracionDocumentosWOService, IFacturasProveedorService facturasProveedorService) : ControllerBase, IActionFilter
{
    /// <summary>
    /// Lo único que puede usar un Sincronizador que NO es el de Jimaco (2026-11-13): aprobaciones de OC
    /// y Hojas de Alistamiento. Cuentas por pagar, CE, terceros y Entregas son solo de Jimaco — si a la
    /// copia de Ferrealiados le quedara uno de esos módulos encendido por error, mezclaría datos de su
    /// World Office con los de Jimaco (p. ej. reemplazaría la foto de cuentas por pagar). Lista blanca:
    /// cualquier endpoint nuevo queda cerrado para otras empresas hasta que se agregue acá a propósito.
    /// </summary>
    private static readonly HashSet<string> PermitidosOtrasEmpresas =
    [
        nameof(ListarPendientesWO), nameof(ConfirmarWO), nameof(ReportarConflictoWO),
        // Búsqueda del CE que Contabilidad escribe al aprobar un paso de la OC: es parte del flujo de
        // aprobación (no de Cuentas por pagar) y la cola ya viene filtrada por empresa.
        nameof(ListarPendientesComprobanteEgreso), nameof(AdjuntarComprobanteEgreso), nameof(ReportarConflictoComprobanteEgreso),
        nameof(ListarPendientesRemision), nameof(MarcarRemisionada),
        nameof(ListarPendientesRefresco), nameof(RefrescarHojaAlistamiento), nameof(CrearHojaAlistamientoSinOc)
    ];

    [NonAction]
    public void OnActionExecuting(ActionExecutingContext context)
    {
        if (EmpresaSincronizador == Empresa.Jimaco) return;
        var accion = (context.ActionDescriptor as ControllerActionDescriptor)?.ActionName;
        if (accion is null || !PermitidosOtrasEmpresas.Contains(accion))
            context.Result = BadRequest(new { mensaje = $"El Sincronizador de {EmpresaSincronizador.Nombre()} no puede usar \"{accion}\": ese módulo es solo de Jimaco. Apagalo en su appsettings." });
    }

    [NonAction]
    public void OnActionExecuted(ActionExecutedContext context) { }

    /// <summary>
    /// Empresa del Sincronizador que llama (2026-11-13): encabezado <c>X-Empresa</c>. Sin encabezado
    /// = Jimaco, así el Sincronizador de Jimaco que ya está instalado sigue funcionando sin cambios.
    /// Cada Sincronizador solo ve y toca lo de SU empresa (su World Office).
    /// </summary>
    private Empresa EmpresaSincronizador => EmpresaExtensions.Parsear(Request.Headers["X-Empresa"].FirstOrDefault());

    [HttpGet("pendientes-wo")]
    public async Task<ActionResult<IReadOnlyList<PendienteEscrituraWODto>>> ListarPendientesWO(CancellationToken ct) =>
        Ok(await instanciaService.ListarPendientesEscrituraWOAsync(EmpresaSincronizador, ct));

    [HttpPost("pendientes-wo/{id:int}/confirmar")]
    public async Task<IActionResult> ConfirmarWO(int id, CancellationToken ct)
    {
        await instanciaService.ConfirmarEscrituraWOAsync(id, ct);
        return Ok();
    }

    [HttpPost("pendientes-wo/{id:int}/conflicto")]
    public async Task<IActionResult> ReportarConflictoWO(int id, ReportarConflictoWODto dto, CancellationToken ct)
    {
        await instanciaService.ReportarConflictoWOAsync(id, dto.Mensaje, ct);
        return Ok();
    }

    // ---- Comprobante de Egreso (2026-09-22) — mismo patrón "pedir y recoger" de arriba. ----

    [HttpGet("pendientes-comprobante-egreso")]
    public async Task<ActionResult<IReadOnlyList<PendienteComprobanteEgresoDto>>> ListarPendientesComprobanteEgreso(CancellationToken ct) =>
        Ok(await instanciaService.ListarPendientesComprobanteEgresoAsync(EmpresaSincronizador, ct));

    [HttpPost("pendientes-comprobante-egreso/{id:int}/encontrado")]
    public async Task<IActionResult> AdjuntarComprobanteEgreso(int id, ComprobanteEgresoEncontradoDto dto, CancellationToken ct)
    {
        await instanciaService.AdjuntarComprobanteEgresoAsync(id, dto, ct);
        return Ok();
    }

    [HttpPost("pendientes-comprobante-egreso/{id:int}/conflicto")]
    public async Task<IActionResult> ReportarConflictoComprobanteEgreso(int id, ReportarConflictoWODto dto, CancellationToken ct)
    {
        await instanciaService.ReportarConflictoComprobanteEgresoAsync(id, dto.Mensaje, ct);
        return Ok();
    }

    // ---- Remisionado (2026-10-09) — mismo patrón "pedir y recoger" de arriba. ----

    [HttpGet("pendientes-remision")]
    public async Task<ActionResult<IReadOnlyList<PendienteRemisionDto>>> ListarPendientesRemision(CancellationToken ct) =>
        Ok(await hojaAlistamientoService.ListarPendientesRemisionAsync(ct, EmpresaSincronizador));

    [HttpPost("pendientes-remision/marcar")]
    public async Task<IActionResult> MarcarRemisionada(MarcarRemisionadaDto dto, CancellationToken ct)
    {
        await hojaAlistamientoService.MarcarRemisionadaAsync(dto, ct, EmpresaSincronizador);
        return Ok();
    }

    // ---- Refrescar Hojas de Alistamiento activas contra WO (2026-10-14) ----

    [HttpGet("hojas-alistamiento/pendientes-refresco")]
    public async Task<ActionResult<IReadOnlyList<PendienteRefrescoDto>>> ListarPendientesRefresco(CancellationToken ct) =>
        Ok(await hojaAlistamientoService.ListarPendientesRefrescoAsync(ct, EmpresaSincronizador));

    [HttpPost("hojas-alistamiento/refrescar")]
    public async Task<IActionResult> RefrescarHojaAlistamiento(DocumentoVinculadoInputDto dto, CancellationToken ct)
    {
        await hojaAlistamientoService.RefrescarDesdeWOAsync(dto, ct, EmpresaSincronizador);
        return Ok();
    }

    // ---- Llegadas por RPJ a las Hojas de Alistamiento (2026-12-15) — solo Jimaco por ahora: a
    // propósito NO está en PermitidosOtrasEmpresas. ----

    [HttpGet("hojas-alistamiento/ocs-ligadas")]
    public async Task<ActionResult<IReadOnlyList<OcLigadaHojaDto>>> ListarOcsLigadasHojaAlistamiento(CancellationToken ct) =>
        Ok(await hojaAlistamientoService.ListarOcsLigadasAsync(ct, EmpresaSincronizador));

    [HttpPost("hojas-alistamiento/llegadas")]
    public async Task<IActionResult> AplicarLlegadasHojaAlistamiento(LlegadasHojaInputDto dto, CancellationToken ct)
    {
        await hojaAlistamientoService.AplicarLlegadasAsync(dto, ct, EmpresaSincronizador);
        return Ok();
    }

    // ---- Hojas de Alistamiento sin OC asociada (2026-10-21) ----

    [HttpPost("hojas-alistamiento/crear-sin-oc")]
    public async Task<IActionResult> CrearHojaAlistamientoSinOc(DocumentoVinculadoInputDto dto, CancellationToken ct)
    {
        await hojaAlistamientoService.CrearSinOcAsync(dto, ct, EmpresaSincronizador);
        return Ok();
    }

    // ---- Cuentas por pagar (2026-11-05) — foto completa de WO, reemplaza la anterior. ----

    [HttpPost("cuentas-por-pagar")]
    public async Task<IActionResult> GuardarCuentasPorPagar(FotoCuentasPorPagarDto dto, CancellationToken ct)
    {
        await cuentasPorPagarService.GuardarFotoAsync(dto, ct);
        return Ok();
    }

    // ---- Creación del CE en WO para pagos a proveedor confirmados (2026-11-06). ----

    // Catálogo de terceros de WO (2026-11-09) — para el beneficiario de un pago extraordinario. El
    // Sincronizador pregunta cuándo fue la última vez y lo manda solo cada pocas horas.
    [HttpGet("terceros/estado")]
    public async Task<ActionResult<DateTime?>> EstadoTerceros(CancellationToken ct) =>
        Ok(await cuentasPorPagarService.ObtenerFechaCorteTercerosAsync(ct));

    [HttpPost("terceros")]
    [RequestSizeLimit(60_000_000)]
    public async Task<IActionResult> GuardarTerceros(IReadOnlyList<TerceroWOInputDto> dto, CancellationToken ct)
    {
        await cuentasPorPagarService.GuardarTercerosAsync(dto, ct);
        return Ok();
    }

    // Prefijo del CE y si se crean o no (2026-11-11) — lo maneja un administrador desde la página.
    [HttpGet("pagos-proveedor/configuracion-ce")]
    public async Task<ActionResult<ConfiguracionCuentasPorPagarDto>> ConfiguracionCE(CancellationToken ct) =>
        Ok(await configuracionCuentasPorPagarService.ObtenerAsync(ct));

    [HttpGet("pagos-proveedor/pendientes-ce")]
    public async Task<ActionResult<IReadOnlyList<PendienteCreacionCEDto>>> ListarPendientesCreacionCE(CancellationToken ct) =>
        Ok(await cuentasPorPagarService.ListarPendientesCreacionCEAsync(ct));

    [HttpPost("pagos-proveedor/{id:int}/ce-creado")]
    public async Task<IActionResult> ConfirmarCECreado(int id, CECreadoDto dto, CancellationToken ct)
    {
        await cuentasPorPagarService.ConfirmarCECreadoAsync(id, dto, ct);
        return Ok();
    }

    [HttpPost("pagos-proveedor/{id:int}/conflicto")]
    public async Task<IActionResult> ReportarConflictoCreacionCE(int id, ReportarConflictoWODto dto, CancellationToken ct)
    {
        await cuentasPorPagarService.ReportarConflictoCreacionCEAsync(id, dto.Mensaje, ct);
        return Ok();
    }

    // ---- Conciliación de facturas de proveedor (2026-11-24) — solo el Sincronizador de Jimaco ----
    // (no está en PermitidosOtrasEmpresas: Ferrealiados tiene su propia conciliación en Cotizaciones).

    /// <summary>XML sacados del correo de facturación (o de --carpeta). La API los interpreta y deduplica por CUFE.</summary>
    [HttpPost("conciliacion/facturas")]
    [RequestSizeLimit(50_000_000)]
    public async Task<ActionResult<RegistroFacturasResultadoDto>> RegistrarFacturasConciliacion(
        [FromBody] IReadOnlyList<FacturaXmlEntradaDto> facturas, CancellationToken ct) =>
        Ok(await conciliacionService.RegistrarFacturasAsync(facturas, ct));

    /// <summary>OC de WO con renglones (lotes de 200). Solo se reescribe lo que cambió.</summary>
    [HttpPost("conciliacion/ordenes")]
    [RequestSizeLimit(50_000_000)]
    public async Task<ActionResult<SincronizacionOrdenesResultadoDto>> SincronizarOrdenesConciliacion(
        [FromBody] IReadOnlyList<OrdenCompraEntradaDto> ordenes, CancellationToken ct) =>
        Ok(await conciliacionService.SincronizarOrdenesAsync(ordenes, ct));

    /// <summary>Encabezados de las FCJ de WO de la ventana (con la OC que cita Contabilidad en Personalizado1).</summary>
    [HttpPost("conciliacion/facturas-compra")]
    [RequestSizeLimit(50_000_000)]
    public async Task<ActionResult<SincronizacionFacturasCompraResultadoDto>> SincronizarFacturasCompraConciliacion(
        [FromBody] SincronizacionFacturasCompraEntradaDto entrada, CancellationToken ct) =>
        Ok(await conciliacionService.SincronizarFacturasCompraAsync(entrada, ct));

    /// <summary>Remisiones de proveedor (RPJ) de WO con renglones, en lotes (facturas automáticas, 2026-12-04).</summary>
    [HttpPost("conciliacion/remisiones-proveedor")]
    [RequestSizeLimit(50_000_000)]
    public async Task<ActionResult<SincronizacionRemisionesResultadoDto>> SincronizarRemisionesProveedor(
        [FromBody] IReadOnlyList<RemisionProveedorEntradaDto> remisiones, CancellationToken ct) =>
        Ok(await facturasProveedorService.SincronizarRemisionesAsync(remisiones, ct));

    /// <summary>FCJ aprobadas por Contabilidad, para que el Sincronizador --documentos las grabe en WO (fase 2).</summary>
    [HttpGet("facturas-proveedor/pendientes")]
    public async Task<ActionResult<PendientesFacturasCompraDto>> ListarFacturasCompraPendientes(CancellationToken ct) =>
        Ok(await facturasProveedorService.ListarPendientesCreacionAsync(ct));

    /// <summary>FCJ de gasto (2026-12-09): qué leer de WO (códigos de las cuentas del selector y NIT de los XML).</summary>
    [HttpGet("facturas-proveedor/gastos/necesidades")]
    public async Task<ActionResult<NecesidadesCatalogoGastoDto>> NecesidadesCatalogoGasto(CancellationToken ct) =>
        Ok(await facturasProveedorService.NecesidadesCatalogoGastoAsync(ct));

    /// <summary>Productos de servicio (con su contabilización) y fichas tributarias de los proveedores.</summary>
    [HttpPost("facturas-proveedor/gastos/catalogo")]
    [RequestSizeLimit(50_000_000)]
    public async Task<ActionResult<CatalogoGastoResultadoDto>> SincronizarCatalogoGasto([FromBody] CatalogoGastoEntradaDto entrada, CancellationToken ct) =>
        Ok(await facturasProveedorService.SincronizarCatalogoGastoAsync(entrada, ct));

    [HttpPost("facturas-proveedor/{creacionId:int}/creada")]
    public async Task<IActionResult> ConfirmarFacturaCompraCreada(int creacionId, FacturaCompraCreadaDto dto, CancellationToken ct)
    {
        await facturasProveedorService.ConfirmarCreadaAsync(creacionId, dto, ct);
        return Ok();
    }

    [HttpPost("facturas-proveedor/{creacionId:int}/error")]
    public async Task<IActionResult> ReportarErrorFacturaCompra(int creacionId, ErrorCreacionFacturaCompraDto dto, CancellationToken ct)
    {
        await facturasProveedorService.ReportarErrorCreacionAsync(creacionId, dto.Mensaje, ct);
        return Ok();
    }

    /// <summary>Después de los lotes: borra las RPJ de la ventana que ya no existen en WO.</summary>
    [HttpPost("conciliacion/remisiones-proveedor/depurar")]
    [RequestSizeLimit(50_000_000)]
    public async Task<ActionResult<DepuracionRemisionesResultadoDto>> DepurarRemisionesProveedor(
        [FromBody] DepuracionRemisionesEntradaDto entrada, CancellationToken ct) =>
        Ok(await facturasProveedorService.DepurarRemisionesAsync(entrada, ct));

    // ---- Catálogo de WO para crear documentos desde el portal (2026-11-25) — modo --documentos ----
    // Solo Jimaco por ahora (no está en PermitidosOtrasEmpresas).

    [HttpGet("documentos-wo/estado-catalogo")]
    public async Task<ActionResult<EstadoCatalogoWODto>> EstadoCatalogoWO(CancellationToken ct) =>
        Ok(await catalogoWOService.ObtenerEstadoAsync(ct));

    /// <summary>Productos de Inventarios que cambiaron (por VersionCol), en lotes.</summary>
    [HttpPost("documentos-wo/productos")]
    [RequestSizeLimit(50_000_000)]
    public async Task<ActionResult<int>> GuardarProductosWO([FromBody] IReadOnlyList<ProductoWOInputDto> productos, CancellationToken ct) =>
        Ok(await catalogoWOService.GuardarProductosAsync(productos, ct));

    /// <summary>Foto completa de Vista_ExistenciasPorBodegas: reemplaza la anterior.</summary>
    [HttpPost("documentos-wo/existencias")]
    [RequestSizeLimit(50_000_000)]
    public async Task<ActionResult<int>> GuardarExistenciasWO([FromBody] IReadOnlyList<ExistenciaWOInputDto> existencias, CancellationToken ct) =>
        Ok(await catalogoWOService.GuardarExistenciasAsync(existencias, ct));

    /// <summary>Bodegas, direcciones de terceros, formas de pago y "Más Datos": foto completa.</summary>
    [HttpPost("documentos-wo/catalogos")]
    [RequestSizeLimit(50_000_000)]
    public async Task<IActionResult> GuardarCatalogosWO([FromBody] CatalogosWOInputDto catalogos, CancellationToken ct)
    {
        await catalogoWOService.GuardarCatalogosAsync(catalogos, ct);
        return Ok();
    }

    // ---- Cotizaciones del portal que hay que crear en WO (2026-11-25) — mismo "pedir y recoger" ----

    // Prefijo y si se crean o no (2026-11-26) — lo maneja un administrador desde la página.
    [HttpGet("documentos-wo/configuracion")]
    public async Task<ActionResult<ConfiguracionDocumentosWODto>> ConfiguracionDocumentosWO(CancellationToken ct) =>
        Ok(await configuracionDocumentosWOService.ObtenerAsync(ct));

    [HttpGet("documentos-wo/cotizaciones-pendientes")]
    public async Task<ActionResult<IReadOnlyList<PendienteCreacionCotizacionDto>>> ListarCotizacionesPendientes(CancellationToken ct) =>
        Ok(await cotizacionService.ListarPendientesCreacionAsync(ct));

    [HttpPost("documentos-wo/cotizaciones/{id:int}/creada")]
    public async Task<IActionResult> ConfirmarCotizacionCreada(int id, CotizacionCreadaDto dto, CancellationToken ct)
    {
        await cotizacionService.ConfirmarCreadaAsync(id, dto, ct);
        return Ok();
    }

    [HttpPost("documentos-wo/cotizaciones/{id:int}/error")]
    public async Task<IActionResult> ReportarErrorCotizacion(int id, ReportarConflictoWODto dto, CancellationToken ct)
    {
        await cotizacionService.ReportarErrorAsync(id, dto.Mensaje, ct);
        return Ok();
    }
}
