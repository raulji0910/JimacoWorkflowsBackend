using System.Linq.Expressions;
using Jimaco.Aprobaciones.Modelo;
using Jimaco.Aprobaciones.Modelo.Entidades;
using Microsoft.EntityFrameworkCore;

namespace Jimaco.Aprobaciones.Negocio.Utilidades;

/// <summary>
/// Cuándo una OC exige giro de la caja menor para aprobarse (2026-12-01, definición del usuario): el paso de
/// quien gira la caja (rol con "Gira la caja" de la empresa de la OC — hoy "Paga OC de contado (caja menor)")
/// ES el paso de pagar en efectivo. Con la caja de esa empresa encendida ("Exigir giro",
/// <see cref="Caja.ExigirGiroDesde"/>), TODO lo que esté en ese paso exige giro, sin importar el valor, la
/// fecha ni cómo llegó. Las OC pagadas por transferencia ya no llegan a ese paso: al aprobar normal se salta
/// el paso al que solo se llega por "Redirigir a pago de contado" (ver InstanciaDocumentoService, Aprobado).
/// </summary>
public static class ReglaGiroCaja
{
    public const string FormaPagoContado = "Contado";

    /// <summary>Pasos atendidos por un rol (activo) que gira la caja de la empresa.</summary>
    public static Expression<Func<PasoFlujo, bool>> PasoDeGiro(Empresa empresa) => empresa == Empresa.Ferrealiados
        ? p => p.PasoFlujoRoles.Any(pr => pr.Rol.Activo && pr.Rol.PuedeGirarCajaFerrealiados)
        : p => p.PasoFlujoRoles.Any(pr => pr.Rol.Activo && pr.Rol.PuedeGirarCajaJimaco);

    /// <summary>OC de la empresa paradas en el paso de quien gira la caja (sin filtrar si ya tienen giro).</summary>
    public static IQueryable<InstanciaDocumento> OrdenesEnPasoDeGiro(AppDbContext db, Empresa empresa)
    {
        var pasos = db.PasosFlujo.Where(PasoDeGiro(empresa)).Select(p => p.Id);
        return db.InstanciasDocumento.AsNoTracking()
            .Where(i => i.Empresa == empresa && i.Estado == EstadoInstanciaDocumento.EnProceso
                        && i.PasoActualId != null && pasos.Contains(i.PasoActualId.Value));
    }

    /// <summary>
    /// Pagos de OC con giro VIGENTE: giro no anulado y la OC no liberada (lo pagado no quedó en 0 porque la plata
    /// no se usó; 2026-12-18). Una OC liberada vuelve a esperar giro y se puede pagar en otro.
    /// </summary>
    public static IQueryable<GiroCajaOrdenCompra> PagosVigentes(AppDbContext db) =>
        db.GirosCajaOrdenesCompra.Where(o => o.GiroCaja.Estado != EstadoGiroCaja.Anulado && (o.ValorPagado == null || o.ValorPagado != 0));

    /// <summary>¿Aprobar esta OC en <paramref name="pasoId"/> exige giro de caja? (no mira si ya lo tiene).</summary>
    public static async Task<bool> ExigeGiroAsync(AppDbContext db, InstanciaDocumento instancia, int? pasoId, CancellationToken ct)
    {
        if (pasoId is null) return false;
        var encendida = await db.Cajas.AsNoTracking().AnyAsync(c => c.Empresa == instancia.Empresa && c.ExigirGiroDesde != null, ct);
        return encendida && await db.PasosFlujo.AsNoTracking().Where(p => p.Id == pasoId).Where(PasoDeGiro(instancia.Empresa)).AnyAsync(ct);
    }
}
