using System.Security.Claims;
using Jimaco.Aprobaciones.Negocio.DTOs;
using Jimaco.Aprobaciones.Negocio.Interfaces;
using Jimaco.Aprobaciones.Negocio.Servicios;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Jimaco.Aprobaciones.Api.Controllers;

/// <summary>
/// Facturas de proveedor automáticas (2026-12-04), fase 1: bandeja XML ↔ RPJ ↔ OC con la FCJ propuesta,
/// sin escribir en WO. Permisos en el servicio (PuedeVerConciliacion; configuración solo el administrador).
/// </summary>
[ApiController]
[Route("api/facturas-proveedor")]
[Authorize]
public class FacturasProveedorController(IFacturasProveedorService servicio, TimeProvider reloj) : ControllerBase
{
    private int UsuarioActualId => int.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);

    [HttpGet]
    public async Task<ActionResult<BandejaFacturasProveedorDto>> Bandeja([FromQuery] DateOnly? desde, [FromQuery] DateOnly? hasta, CancellationToken ct)
    {
        var hastaReal = hasta ?? ConciliacionService.HoyColombia(reloj);
        var desdeReal = desde ?? hastaReal.AddDays(-30);
        if (desdeReal > hastaReal)
            return BadRequest(new { mensaje = "La fecha 'desde' no puede ser posterior a 'hasta'." });
        if (hastaReal.DayNumber - desdeReal.DayNumber > FacturasProveedorService.MaximoDiasConsulta)
            return BadRequest(new { mensaje = "El rango máximo es de un año." });
        return Ok(await servicio.ObtenerBandejaAsync(desdeReal, hastaReal, UsuarioActualId, ct));
    }

    [HttpGet("{facturaId:int}")]
    public async Task<ActionResult<DetalleFacturaAutomaticaDto>> Detalle(int facturaId, CancellationToken ct)
    {
        var detalle = await servicio.ObtenerDetalleAsync(facturaId, UsuarioActualId, ct);
        return detalle is null ? NotFound(new { mensaje = "Factura no encontrada." }) : Ok(detalle);
    }

    /// <summary>Detalle de una RPJ sin factura (OC ↔ remisión, y facturas del proveedor sin cruzar).</summary>
    [HttpGet("remisiones/{idAsientoContable:int}")]
    public async Task<ActionResult<DetalleRemisionSinFacturaDto>> DetalleRemision(int idAsientoContable, CancellationToken ct)
    {
        var detalle = await servicio.ObtenerDetalleRemisionAsync(idAsientoContable, UsuarioActualId, ct);
        return detalle is null ? NotFound(new { mensaje = "La remisión ya no está pendiente." }) : Ok(detalle);
    }

    /// <summary>Fase 2: Contabilidad aprueba y el Sincronizador graba la FCJ en WO.</summary>
    [HttpPost("aprobar")]
    public async Task<ActionResult<CrearFacturasCompraResultadoDto>> Aprobar(CrearFacturasCompraDto dto, CancellationToken ct)
    {
        try
        {
            return Ok(await servicio.AprobarAsync(dto, UsuarioActualId, ct));
        }
        catch (ArgumentException ex)
        {
            return BadRequest(new { mensaje = ex.Message });
        }
    }

    [HttpPost("creaciones/{creacionId:int}/descartar")]
    public async Task<IActionResult> Descartar(int creacionId, CancellationToken ct)
    {
        await servicio.DescartarCreacionAsync(creacionId, UsuarioActualId, ct);
        return NoContent();
    }

    [HttpGet("configuracion")]
    public async Task<ActionResult<ConfiguracionFacturasProveedorDto>> Configuracion(CancellationToken ct)
        => Ok(await servicio.ObtenerConfiguracionAsync(UsuarioActualId, ct));

    [HttpPut("configuracion")]
    public async Task<ActionResult<ConfiguracionFacturasProveedorDto>> ActualizarConfiguracion(
        ActualizarConfiguracionFacturasProveedorDto dto, CancellationToken ct)
    {
        try
        {
            return Ok(await servicio.ActualizarConfiguracionAsync(dto, UsuarioActualId, ct));
        }
        catch (ArgumentException ex)
        {
            return BadRequest(new { mensaje = ex.Message });
        }
    }
}
