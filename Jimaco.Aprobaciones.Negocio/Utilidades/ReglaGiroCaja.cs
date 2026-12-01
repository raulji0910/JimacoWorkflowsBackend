using System.Linq.Expressions;
using Jimaco.Aprobaciones.Modelo;
using Jimaco.Aprobaciones.Modelo.Entidades;
using Microsoft.EntityFrameworkCore;

namespace Jimaco.Aprobaciones.Negocio.Utilidades;

/// <summary>
/// Cuándo una OC exige giro de la caja menor para aprobarse (2026-12-01, diseño aprobado por el usuario):
/// <list type="bullet">
/// <item>el flujo es de CONTADO con valor máximo (las OC de hasta $300.000 — las de más van por giro
/// bancario y nunca salen de la caja);</item>
/// <item>el paso lo atiende un rol con permiso "Gira la caja" de la empresa de la OC (hoy "Paga OC de
/// contado (caja menor)") — no se elige el paso a mano: el que entrega en el flujo es el que gira;</item>
/// <item>la caja de esa empresa tiene encendido "Exigir giro" (<see cref="Caja.ExigirGiroDesde"/>) y la
/// OC llegó a ese paso DESPUÉS de encenderlo — las que ya estaban esperando se aprueban como antes
/// (en prod eran 221 OC por más de $20 millones con una caja de $2.000.000).</item>
/// </list>
/// </summary>
public static class ReglaGiroCaja
{
    public const string FormaPagoContado = "Contado";

    /// <summary>Pasos de flujos de contado con tope atendidos por un rol que gira la caja de la empresa.</summary>
    public static Expression<Func<PasoFlujo, bool>> PasoDeGiro(Empresa empresa) => empresa == Empresa.Ferrealiados
        ? p => p.DefinicionFlujo.FormaDePagoRequerida == FormaPagoContado && p.DefinicionFlujo.ValorMaximo != null
               && p.PasoFlujoRoles.Any(pr => pr.Rol.Activo && pr.Rol.PuedeGirarCajaFerrealiados)
        : p => p.DefinicionFlujo.FormaDePagoRequerida == FormaPagoContado && p.DefinicionFlujo.ValorMaximo != null
               && p.PasoFlujoRoles.Any(pr => pr.Rol.Activo && pr.Rol.PuedeGirarCajaJimaco);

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
            .Where(i => db.HistorialAcciones.Where(h => h.InstanciaDocumentoId == i.Id).Max(h => (DateTime?)h.Fecha) >= desde);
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
        var llegada = await db.HistorialAcciones.AsNoTracking().Where(h => h.InstanciaDocumentoId == instancia.Id)
            .MaxAsync(h => (DateTime?)h.Fecha, ct);
        return llegada is null || llegada >= desde;
    }
}
