using System.Linq.Expressions;
using Jimaco.Aprobaciones.Modelo;
using Jimaco.Aprobaciones.Modelo.Entidades;
using Microsoft.EntityFrameworkCore;

namespace Jimaco.Aprobaciones.Negocio.Utilidades;

/// <summary>
/// Cuándo una OC exige giro de la caja menor para aprobarse (2026-12-01, diseño aprobado por el usuario):
/// <list type="bullet">
/// <item>está en el paso que atiende un rol con permiso "Gira la caja" de la empresa de la OC (hoy "Paga OC
/// de contado (caja menor)") — no se elige el paso a mano: el que entrega en el flujo es el que gira;</item>
/// <item>y es efectivo de verdad: o el flujo es de CONTADO con valor máximo (OC de hasta $300.000), o la OC
/// llegó a ese paso porque alguien la REDIRIGIÓ a pago en efectivo (OC grande que Gerencia decide pagar en
/// efectivo — "todo lo que la asistente paga en efectivo sale de la caja"). Las OC grandes pagadas por
/// transferencia que igual pasan por ese paso (aprobación normal de Gerencia) NO exigen giro;</item>
/// <item>la caja de esa empresa tiene encendido "Exigir giro" (<see cref="Caja.ExigirGiroDesde"/>) y la
/// OC llegó a ese paso DESPUÉS de encenderlo — las que ya estaban esperando se aprueban como antes
/// (en prod eran 221 OC por más de $20 millones con una caja de $2.000.000).</item>
/// </list>
/// Llegada al paso = la última acción del historial (la que la movió ahí).
/// </summary>
public static class ReglaGiroCaja
{
    public const string FormaPagoContado = "Contado";

    /// <summary>Pasos atendidos por un rol (activo) que gira la caja de la empresa.</summary>
    public static Expression<Func<PasoFlujo, bool>> PasoDeGiro(Empresa empresa) => empresa == Empresa.Ferrealiados
        ? p => p.PasoFlujoRoles.Any(pr => pr.Rol.Activo && pr.Rol.PuedeGirarCajaFerrealiados)
        : p => p.PasoFlujoRoles.Any(pr => pr.Rol.Activo && pr.Rol.PuedeGirarCajaJimaco);

    /// <summary>
    /// OC de la empresa paradas en un paso de giro, que llegaron ahí desde <paramref name="desde"/> (llegada =
    /// la última acción del historial, que es la que la movió a ese paso). Sin filtrar si ya tienen giro.
    /// </summary>
    public static IQueryable<InstanciaDocumento> OrdenesEnPasoDeGiro(AppDbContext db, Empresa empresa, DateTime desde)
    {
        var pasos = db.PasosFlujo.Where(PasoDeGiro(empresa)).Select(p => p.Id);
        return db.InstanciasDocumento.AsNoTracking()
            .Where(i => i.Empresa == empresa && i.Estado == EstadoInstanciaDocumento.EnProceso
                        && i.PasoActualId != null && pasos.Contains(i.PasoActualId.Value))
            .Where(i => db.HistorialAcciones.Where(h => h.InstanciaDocumentoId == i.Id).Max(h => (DateTime?)h.Fecha) >= desde)
            .Where(i => (i.DefinicionFlujo.FormaDePagoRequerida == FormaPagoContado && i.DefinicionFlujo.ValorMaximo != null)
                        || db.HistorialAcciones.Where(h => h.InstanciaDocumentoId == i.Id)
                               .OrderByDescending(h => h.Fecha).ThenByDescending(h => h.Id)
                               .Select(h => h.Accion).FirstOrDefault() == TipoAccion.RedirigidoAContado);
    }

    /// <summary>¿Aprobar esta OC en <paramref name="pasoId"/> exige giro de caja? (no mira si ya lo tiene).</summary>
    public static async Task<bool> ExigeGiroAsync(AppDbContext db, InstanciaDocumento instancia, int? pasoId, CancellationToken ct)
    {
        if (pasoId is null) return false;
        var desde = await db.Cajas.AsNoTracking().Where(c => c.Empresa == instancia.Empresa)
            .Select(c => c.ExigirGiroDesde).FirstOrDefaultAsync(ct);
        if (desde is null) return false;
        if (!await db.PasosFlujo.AsNoTracking().Where(p => p.Id == pasoId).Where(PasoDeGiro(instancia.Empresa)).AnyAsync(ct))
            return false;
        var ultima = await db.HistorialAcciones.AsNoTracking().Where(h => h.InstanciaDocumentoId == instancia.Id)
            .OrderByDescending(h => h.Fecha).ThenByDescending(h => h.Id)
            .Select(h => new { h.Fecha, h.Accion }).FirstOrDefaultAsync(ct);
        if (ultima is not null && ultima.Fecha < desde)
            return false;
        var flujoDeCaja = await db.DefinicionesFlujo.AsNoTracking()
            .AnyAsync(f => f.Id == instancia.DefinicionFlujoId && f.FormaDePagoRequerida == FormaPagoContado && f.ValorMaximo != null, ct);
        return flujoDeCaja || ultima?.Accion == TipoAccion.RedirigidoAContado;
    }
}
