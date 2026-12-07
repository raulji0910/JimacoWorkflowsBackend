using Jimaco.Aprobaciones.Modelo;
using Jimaco.Aprobaciones.Modelo.Entidades;
using Jimaco.Aprobaciones.Negocio.Conciliacion;
using Jimaco.Aprobaciones.Negocio.DTOs;
using Jimaco.Aprobaciones.Negocio.FacturasProveedor;
using Jimaco.Aprobaciones.Negocio.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace Jimaco.Aprobaciones.Negocio.Servicios;

/// <summary>
/// Facturas de proveedor automáticas (2026-12-04), fase 1: el Sincronizador sube las remisiones de
/// proveedor (RPJ) y el asiento de las FCJ; la bandeja cruza cada XML con sus remisiones y propone la
/// FCJ con <see cref="MotorFacturasProveedor"/> (al vuelo, como la conciliación). NO escribe en WO:
/// las facturas que Contabilidad ya grabó se comparan contra la propuesta para validar las reglas.
/// Ver memoria project_jimaco_facturas_proveedor_auto.
/// </summary>
public class FacturasProveedorService(AppDbContext db, TimeProvider reloj) : IFacturasProveedorService
{
    /// <summary>Rango máximo de la bandeja, igual que la conciliación.</summary>
    public const int MaximoDiasConsulta = 366;

    // ======================== Lo que sube el Sincronizador ========================

    public async Task<SincronizacionRemisionesResultadoDto> SincronizarRemisionesAsync(
        IReadOnlyList<RemisionProveedorEntradaDto> remisiones, CancellationToken ct = default)
    {
        var ids = remisiones.Select(r => r.IdAsientoContable).ToList();
        var existentes = await db.RemisionesProveedorWorldOffice
            .Include(r => r.Renglones)
            .Where(r => ids.Contains(r.IdAsientoContable))
            .ToDictionaryAsync(r => r.IdAsientoContable, ct);

        var ahora = reloj.GetUtcNow().UtcDateTime;
        int nuevas = 0, actualizadas = 0;
        foreach (var e in remisiones)
        {
            var esNueva = !existentes.TryGetValue(e.IdAsientoContable, out var r);
            if (esNueva)
            {
                r = new RemisionProveedorWorldOffice { IdAsientoContable = e.IdAsientoContable, NitProveedor = "", NombreProveedor = "" };
                db.RemisionesProveedorWorldOffice.Add(r);
                existentes[e.IdAsientoContable] = r;
            }

            r!.Numero = e.Numero;
            r.Fecha = e.Fecha;
            r.IdTerceroProveedor = e.IdTerceroProveedor;
            r.NitProveedor = Truncar(LectorFacturaElectronica.NormalizarNit(e.NitProveedor), 20);
            r.NombreProveedor = Truncar(e.NombreProveedor.Trim(), 300);
            r.Referencia = NullSiVacio(e.Referencia, 200);
            r.Elaboro = NullSiVacio(e.Elaboro, 300);
            r.Anulada = e.Anulada;
            r.AplicaReteIca = e.AplicaReteIca;
            r.TarifaIca = e.TarifaIca;
            r.IdPropiedadRetencion = e.IdPropiedadRetencion;

            var renglones = e.Renglones.Select(x => new RemisionProveedorWorldOfficeRenglon
            {
                IdRenglonWO = x.IdRenglonWO,
                IdInventario = x.IdInventario,
                Codigo = NullSiVacio(x.Codigo, 100),
                Descripcion = Truncar(x.Descripcion.Trim(), 500),
                Cantidad = x.Cantidad,
                ValorUnitario = Math.Round(x.ValorUnitario, 4),
                PorcentajeIva = Math.Round(x.PorcentajeIva, 2),
                Bodega = NullSiVacio(x.Bodega, 50),
                Unidad = NullSiVacio(x.Unidad, 50),
                CuentaInventario = NullSiVacio(x.CuentaInventario, 20),
                CuentaIva = NullSiVacio(x.CuentaIva, 20),
                NumeroOrdenCompra = x.NumeroOrdenCompra,
                IdAsientoFacturaCompra = x.IdAsientoFacturaCompra,
                NumeroFacturaCompra = x.NumeroFacturaCompra,
                FormaPagoOrdenCompra = x.FormaPagoOrdenCompra,
                CantidadOrdenCompra = x.CantidadOrdenCompra,
                ValorUnitarioOrdenCompra = x.ValorUnitarioOrdenCompra is null ? null : Math.Round(x.ValorUnitarioOrdenCompra.Value, 4),
            }).OrderBy(x => x.IdRenglonWO).ToList();
            var renglonesCambiaron = !MismosRenglones(r.Renglones, renglones);
            if (renglonesCambiaron)
            {
                r.Renglones.Clear();
                foreach (var x in renglones) r.Renglones.Add(x);
            }

            if (esNueva)
            {
                r.FechaSincronizacion = ahora;
                nuevas++;
            }
            else if (renglonesCambiaron || db.Entry(r).State == EntityState.Modified)
            {
                r.FechaSincronizacion = ahora;
                actualizadas++;
            }
        }

        await MarcarSincronizacionAsync(ahora, ct);
        await db.SaveChangesAsync(ct);
        return new SincronizacionRemisionesResultadoDto(nuevas, actualizadas);
    }

    public async Task<DepuracionRemisionesResultadoDto> DepurarRemisionesAsync(DepuracionRemisionesEntradaDto entrada, CancellationToken ct = default)
    {
        var vigentes = entrada.IdsAsientoContable.ToHashSet();
        var enVentana = await db.RemisionesProveedorWorldOffice
            .Where(r => r.Fecha >= entrada.Desde)
            .Select(r => new { r.Id, r.IdAsientoContable })
            .ToListAsync(ct);
        var borrar = enVentana.Where(r => !vigentes.Contains(r.IdAsientoContable)).Select(r => r.Id).ToList();
        if (borrar.Count > 0)
            await db.RemisionesProveedorWorldOffice.Where(r => borrar.Contains(r.Id)).ExecuteDeleteAsync(ct);
        return new DepuracionRemisionesResultadoDto(borrar.Count);
    }

    // ======================== Pantalla ========================

    public async Task<BandejaFacturasProveedorDto> ObtenerBandejaAsync(DateOnly desde, DateOnly hasta, int usuarioId, CancellationToken ct = default)
    {
        await ExigirPermisoAsync(usuarioId, ct);
        var calculo = await CalcularAsync(ct);
        var hoy = ConciliacionService.HoyColombia(reloj);

        var facturas = calculo.Resultado.Facturas
            .Where(r => r.Xml.Factura.FechaEmision >= desde && r.Xml.Factura.FechaEmision <= hasta)
            .Select(Map)
            .OrderByDescending(f => f.FechaEmision).ThenBy(f => f.NombreProveedor)
            .ToList();

        var sinFactura = calculo.Resultado.RemisionesSinFactura
            .Where(r => r.Remision.Fecha <= hasta)
            .Select(r => new RemisionSinFacturaDto(r.Remision.Numero, r.Remision.Fecha, r.Remision.NitProveedor, r.Remision.NombreProveedor,
                r.Subtotal, r.Iva,
                r.Remision.Renglones.Where(x => x.NumeroOrdenCompra is not null).Select(x => x.NumeroOrdenCompra!.Value).Distinct().Order().ToList(),
                hoy.DayNumber - r.Remision.Fecha.DayNumber,
                calculo.Elaboro.GetValueOrDefault(r.Remision.IdAsientoContable)))
            .OrderBy(r => r.Fecha).ThenBy(r => r.Numero)
            .ToList();

        var resumen = new ResumenFacturasAutomaticasDto(
            facturas.Count(f => f.Estado == EstadoFacturaAutomatica.Lista),
            facturas.Count(f => f.Estado == EstadoFacturaAutomatica.RevisarRetenciones),
            facturas.Count(f => f.Estado == EstadoFacturaAutomatica.Diferencia),
            facturas.Count(f => f.Estado == EstadoFacturaAutomatica.FaltaRemision),
            facturas.Count(f => f.Estado == EstadoFacturaAutomatica.Manual),
            facturas.Count(f => f.Estado == EstadoFacturaAutomatica.Registrada),
            facturas.Count(f => f.Comparacion == ResultadoComparacion.Coincide),
            facturas.Count(f => f.Comparacion == ResultadoComparacion.Difiere),
            sinFactura.Count);

        var ultima = await db.SincronizacionConciliacion.AsNoTracking()
            .Where(s => s.Id == 1).Select(s => s.UltimaSincronizacionRemisiones).FirstOrDefaultAsync(ct);

        return new BandejaFacturasProveedorDto(desde, hasta, resumen, facturas, sinFactura, ultima, MapConfiguracion(calculo.Configuracion));
    }

    public async Task<DetalleFacturaAutomaticaDto?> ObtenerDetalleAsync(int facturaId, int usuarioId, CancellationToken ct = default)
    {
        await ExigirPermisoAsync(usuarioId, ct);
        var factura = await db.FacturasProveedor.AsNoTracking()
            .Include(f => f.Renglones)
            .FirstOrDefaultAsync(f => f.Id == facturaId, ct);
        if (factura is null) return null;

        var calculo = await CalcularAsync(ct);
        var resultado = calculo.Resultado.Facturas.FirstOrDefault(r => r.Xml.FacturaId == facturaId);
        if (resultado is null) return null; // nota crédito / débito o fuera de la ventana de remisiones

        var renglonesXml = factura.Renglones.OrderBy(r => r.Orden)
            .Select(r => new RenglonComparacionDto(null, r.Descripcion, r.Cantidad,
                r.Cantidad == 0 ? r.Subtotal : Math.Round(r.Subtotal / r.Cantidad, 2), r.Subtotal, r.PorcentajeIva))
            .ToList();

        var remisiones = resultado.Remisiones
            .Select(r => new RemisionDetalleDto(r.Numero, r.Fecha, calculo.Elaboro.GetValueOrDefault(r.IdAsientoContable),
                MotorFacturasProveedor.Subtotal(r), MotorFacturasProveedor.Iva(r),
                r.Renglones.Select(x => new RenglonRemisionDto(x.Codigo, x.Descripcion, x.Cantidad, x.ValorUnitario, x.Base,
                    x.PorcentajeIva, x.CuentaInventario, x.NumeroOrdenCompra, x.CantidadOrdenCompra, x.ValorUnitarioOrdenCompra)).ToList()))
            .ToList();

        // Las OC del cruce: valor en WO (copia de la conciliación) y lo que esta factura recibe de cada una.
        var renglonesConOc = resultado.Remisiones.SelectMany(r => r.Renglones).Where(x => x.NumeroOrdenCompra is not null).ToList();
        var numerosOc = renglonesConOc.Select(x => x.NumeroOrdenCompra!.Value).Distinct().ToList();
        var ocs = await db.OrdenesCompraWorldOffice.AsNoTracking()
            .Where(o => !o.Anulada && numerosOc.Contains(o.Numero))
            .ToListAsync(ct);
        var ordenesCompra = numerosOc.Order().Select(n =>
        {
            var oc = ocs.FirstOrDefault(o => o.Numero == n && LectorFacturaElectronica.NormalizarNit(o.NitProveedor) == LectorFacturaElectronica.NormalizarNit(factura.NitEmisor))
                     ?? ocs.FirstOrDefault(o => o.Numero == n);
            var suyos = renglonesConOc.Where(x => x.NumeroOrdenCompra == n).ToList();
            return new OrdenCompraCruceDto(n, oc?.Fecha, oc?.Emisor, oc?.Subtotal, oc?.Iva,
                suyos.Sum(x => x.Base),
                Math.Round(suyos.Sum(x => x.Cantidad * (x.ValorUnitarioOrdenCompra ?? x.ValorUnitario)), 0, MidpointRounding.AwayFromZero));
        }).ToList();

        var fcj = resultado.FacturaCompra;
        var fcjDto = fcj is null || !fcj.TieneDatosContables
            ? null
            : new FacturaCompraRegistradaDto(fcj.Numero, fcj.Fecha, fcj.Base, fcj.Iva, fcj.ReteFuente, fcj.ReteIca, fcj.ReteIva,
                fcj.ValorCaja > 0, fcj.ValorCaja + fcj.ValorProveedores);

        return new DetalleFacturaAutomaticaDto(Map(resultado), renglonesXml, remisiones, resultado.Propuesta,
            new RetencionesXmlDto(factura.ReteFuente, factura.ReteIca, factura.ReteIva), fcjDto, ordenesCompra);
    }

    public async Task<ConfiguracionFacturasProveedorDto> ObtenerConfiguracionAsync(int usuarioId, CancellationToken ct = default)
    {
        await ExigirPermisoAsync(usuarioId, ct);
        return MapConfiguracion(await ConfiguracionAsync(ct));
    }

    public async Task<ConfiguracionFacturasProveedorDto> ActualizarConfiguracionAsync(
        ActualizarConfiguracionFacturasProveedorDto dto, int usuarioId, CancellationToken ct = default)
    {
        var usuario = await db.Usuarios.AsNoTracking().FirstOrDefaultAsync(u => u.Id == usuarioId && u.Activo, ct);
        var esAdmin = usuario is not null && await db.UsuarioRoles
            .AnyAsync(ur => ur.UsuarioId == usuarioId && ur.RolId == AppDbContext.RolAdminId, ct);
        if (!esAdmin)
            throw new UnauthorizedAccessException("Solo el administrador cambia los parámetros de las facturas automáticas.");

        if (dto.ToleranciaPesos < 0 || dto.ToleranciaPesos > 100_000)
            throw new ArgumentException("La tolerancia debe estar entre $0 y $100.000.");
        if (dto.ValorUvt < 10_000 || dto.ValorUvt > 500_000)
            throw new ArgumentException("El valor de la UVT no parece correcto.");
        if (dto.UmbralReteFuenteUvt < 0 || dto.UmbralReteFuenteUvt > 1000 || dto.UmbralReteIcaUvt < 0 || dto.UmbralReteIcaUvt > 1000)
            throw new ArgumentException("Los umbrales en UVT deben estar entre 0 y 1.000.");
        if (dto.TarifaReteFuente < 0 || dto.TarifaReteFuente > 20)
            throw new ArgumentException("La tarifa de retención en la fuente debe estar entre 0 % y 20 %.");
        if (string.IsNullOrWhiteSpace(dto.PrefijoFacturaCompra) || dto.PrefijoFacturaCompra.Trim().Length > 20)
            throw new ArgumentException("Falta el prefijo de la factura de compra en WO.");

        var config = await db.ConfiguracionFacturasProveedor.FirstOrDefaultAsync(c => c.Id == 1, ct);
        if (config is null)
        {
            config = new ConfiguracionFacturasProveedor { Id = 1 };
            db.ConfiguracionFacturasProveedor.Add(config);
        }
        config.ToleranciaPesos = dto.ToleranciaPesos;
        config.ValorUvt = dto.ValorUvt;
        config.UmbralReteFuenteUvt = dto.UmbralReteFuenteUvt;
        config.UmbralReteIcaUvt = dto.UmbralReteIcaUvt;
        config.TarifaReteFuente = dto.TarifaReteFuente;
        config.PrefijoFacturaCompra = dto.PrefijoFacturaCompra.Trim().ToUpperInvariant();
        config.FechaActualizacion = reloj.GetUtcNow().UtcDateTime;
        config.ActualizadoPor = Truncar(usuario!.Nombre, 200);
        await db.SaveChangesAsync(ct);
        return MapConfiguracion(config);
    }

    // ======================== Cálculo ========================

    private sealed record Calculo(
        ResultadoFacturasAutomaticas Resultado,
        ConfiguracionFacturasProveedor Configuracion,
        Dictionary<int, string> Elaboro);

    /// <summary>
    /// Todo el cruce, con todas las remisiones sincronizadas (la ventana del Sincronizador) y los XML
    /// desde un poco antes de la remisión más vieja: una factura de hace dos meses puede cubrir una RPJ
    /// de hoy y viceversa, así que el rango de la pantalla solo filtra lo que se muestra.
    /// </summary>
    private async Task<Calculo> CalcularAsync(CancellationToken ct)
    {
        var config = await ConfiguracionAsync(ct);
        var reglas = new ReglasFacturasProveedor(config.ToleranciaPesos, config.ValorUvt, config.UmbralReteFuenteUvt,
            config.UmbralReteIcaUvt, config.TarifaReteFuente);

        var remisiones = await db.RemisionesProveedorWorldOffice.AsNoTracking()
            .Include(r => r.Renglones)
            .ToListAsync(ct);
        var primera = remisiones.Count == 0 ? ConciliacionService.HoyColombia(reloj) : remisiones.Min(r => r.Fecha);
        var desdeXml = primera.AddDays(-reglas.DiasDespues);

        var facturas = await db.FacturasProveedor.AsNoTracking()
            .Where(f => f.FechaEmision >= desdeXml)
            .Select(f => new
            {
                f.Id, f.Cufe, f.Numero, f.TipoDocumento, f.FechaEmision, f.NitEmisor, f.NombreEmisor, f.NitReceptor,
                f.Subtotal, f.Iva, f.Total, f.ReferenciaOrden, f.ReteFuente, f.ReteIca, f.ReteIva,
            })
            .ToListAsync(ct);

        var desdeFcj = desdeXml.AddDays(-reglas.HistorialDias);
        var fcjs = await db.FacturasCompraWorldOffice.AsNoTracking()
            .Where(f => !f.Anulada && f.Fecha >= desdeFcj)
            .Select(f => new FacturaCompraRegistrada(f.IdAsientoContable, f.Numero, f.Fecha, f.NitProveedor, f.DocumentoExterno,
                f.FormaPago, f.Base, f.Iva, f.ReteFuente, f.TasaReteFuente, f.CuentaReteFuente, f.ReteIca, f.ReteIva,
                f.ValorCaja, f.ValorProveedores))
            .ToListAsync(ct);

        var pagadasConCaja = await OrdenesPagadasConCajaAsync(ct);
        // Valor con IVA de las OC (para el respaldo "OC de contado pequeña = caja" mientras no se exija giro).
        var numerosOc = remisiones.SelectMany(r => r.Renglones).Where(x => x.NumeroOrdenCompra is not null)
            .Select(x => x.NumeroOrdenCompra!.Value).Distinct().ToList();
        var totalesOc = (await db.OrdenesCompraWorldOffice.AsNoTracking()
                .Where(o => !o.Anulada && numerosOc.Contains(o.Numero))
                .Select(o => new { o.Numero, Total = o.Subtotal + o.Iva })
                .ToListAsync(ct))
            .GroupBy(o => o.Numero)
            .ToDictionary(g => g.Key, g => g.Max(o => o.Total));

        var resultado = MotorFacturasProveedor.Procesar(
            facturas.Select(f => new FacturaXml(f.Id, new FacturaElectronica(f.Cufe, f.Numero, f.TipoDocumento, f.FechaEmision,
                f.NitEmisor, f.NombreEmisor, f.NitReceptor, f.Subtotal, f.Iva, f.Total, f.ReferenciaOrden, [],
                f.ReteFuente, f.ReteIca, f.ReteIva))),
            remisiones.Select(r => new RemisionProveedor(r.IdAsientoContable, r.Numero, r.Fecha, r.NitProveedor, r.NombreProveedor,
                r.AplicaReteIca, r.TarifaIca, r.Anulada,
                r.Renglones.OrderBy(x => x.IdRenglonWO).Select(x => new RenglonRemision(x.IdRenglonWO, x.Codigo, x.Descripcion,
                    x.Cantidad, x.ValorUnitario, x.PorcentajeIva, x.CuentaInventario, x.CuentaIva, x.NumeroOrdenCompra,
                    x.IdAsientoFacturaCompra, x.FormaPagoOrdenCompra, x.CantidadOrdenCompra, x.ValorUnitarioOrdenCompra)).ToList())),
            fcjs,
            pagadasConCaja,
            reglas,
            totalesOc);

        var elaboro = remisiones.Where(r => r.Elaboro is not null).ToDictionary(r => r.IdAsientoContable, r => r.Elaboro!);
        return new Calculo(resultado, config, elaboro);
    }

    /// <summary>OC de Jimaco pagadas con un giro de caja menor (no anulado): su FCJ va de contado a CAJA GENERAL.</summary>
    private async Task<IReadOnlySet<int>> OrdenesPagadasConCajaAsync(CancellationToken ct)
    {
        var referencias = await db.GirosCaja.AsNoTracking()
            .Where(g => g.Estado != EstadoGiroCaja.Anulado)
            .SelectMany(g => g.OrdenesCompra)
            .Where(o => o.InstanciaDocumento.Empresa == Empresa.Jimaco)
            .Select(o => o.InstanciaDocumento.NumeroReferencia)
            .ToListAsync(ct);
        return referencias
            .Select(r => int.TryParse(new string((r ?? "").Where(char.IsDigit).ToArray()), out var n) ? n : 0)
            .Where(n => n > 0)
            .ToHashSet();
    }

    private async Task<ConfiguracionFacturasProveedor> ConfiguracionAsync(CancellationToken ct)
        => await db.ConfiguracionFacturasProveedor.AsNoTracking().FirstOrDefaultAsync(c => c.Id == 1, ct)
           ?? new ConfiguracionFacturasProveedor { Id = 1 };

    private static FacturaAutomaticaDto Map(ResultadoFacturaAutomatica r)
    {
        var f = r.Xml.Factura;
        var p = r.Propuesta;
        return new FacturaAutomaticaDto(r.Xml.FacturaId, f.Numero, f.FechaEmision, f.NitEmisor, f.NombreEmisor, f.Subtotal, f.Iva, f.Total,
            r.Estado,
            r.Remisiones.Select(x => x.Numero).ToList(),
            r.OrdenesCompra,
            r.DiferenciaSubtotal, r.DiferenciaIva,
            p?.ReteFuente, p?.ReteIca, p?.NetoAPagar, p?.Contado,
            r.Detalle,
            p?.Avisos ?? [],
            r.FacturaCompra?.Numero,
            r.Comparacion?.Resultado,
            r.Comparacion?.Diferencias ?? [],
            p?.RetencionesSeguras,
            p?.ValorSegunOrdenCompra,
            p?.DiferenciaOrdenCompra,
            p?.CuadraOrdenCompra);
    }

    private static ConfiguracionFacturasProveedorDto MapConfiguracion(ConfiguracionFacturasProveedor c)
        => new(c.ToleranciaPesos, c.ValorUvt, c.UmbralReteFuenteUvt, c.UmbralReteIcaUvt, c.TarifaReteFuente,
            c.PrefijoFacturaCompra, c.CrearEnWorldOffice, c.FechaActualizacion, c.ActualizadoPor);

    private async Task MarcarSincronizacionAsync(DateTime ahora, CancellationToken ct)
    {
        var marca = await db.SincronizacionConciliacion.FirstOrDefaultAsync(s => s.Id == 1, ct);
        if (marca is null)
            db.SincronizacionConciliacion.Add(new SincronizacionConciliacion
            {
                Id = 1, UltimaSincronizacionRemisiones = ahora, VersionLecturaXml = ConciliacionService.VersionLecturaXml,
            });
        else
            marca.UltimaSincronizacionRemisiones = ahora;
    }

    /// <summary>Mismo permiso que la conciliación (Contabilidad): en la fase 1 la bandeja solo se consulta.</summary>
    private async Task ExigirPermisoAsync(int usuarioId, CancellationToken ct)
    {
        var tienePermiso = await db.UsuarioRoles
            .Where(ur => ur.UsuarioId == usuarioId && ur.Usuario.Activo)
            .AnyAsync(ur => ur.Rol.Activo && ur.Rol.PuedeVerConciliacion, ct);
        if (!tienePermiso)
            throw new UnauthorizedAccessException("No tenés permiso para ver las facturas de proveedor.");
    }

    private static bool MismosRenglones(ICollection<RemisionProveedorWorldOfficeRenglon> actuales, List<RemisionProveedorWorldOfficeRenglon> nuevos)
    {
        if (actuales.Count != nuevos.Count) return false;
        return actuales.OrderBy(r => r.IdRenglonWO).Zip(nuevos).All(p =>
            p.First.IdRenglonWO == p.Second.IdRenglonWO &&
            p.First.IdInventario == p.Second.IdInventario &&
            p.First.Codigo == p.Second.Codigo &&
            p.First.Descripcion == p.Second.Descripcion &&
            p.First.Cantidad == p.Second.Cantidad &&
            p.First.ValorUnitario == p.Second.ValorUnitario &&
            p.First.PorcentajeIva == p.Second.PorcentajeIva &&
            p.First.Bodega == p.Second.Bodega &&
            p.First.Unidad == p.Second.Unidad &&
            p.First.CuentaInventario == p.Second.CuentaInventario &&
            p.First.CuentaIva == p.Second.CuentaIva &&
            p.First.NumeroOrdenCompra == p.Second.NumeroOrdenCompra &&
            p.First.IdAsientoFacturaCompra == p.Second.IdAsientoFacturaCompra &&
            p.First.NumeroFacturaCompra == p.Second.NumeroFacturaCompra &&
            p.First.FormaPagoOrdenCompra == p.Second.FormaPagoOrdenCompra &&
            p.First.CantidadOrdenCompra == p.Second.CantidadOrdenCompra &&
            p.First.ValorUnitarioOrdenCompra == p.Second.ValorUnitarioOrdenCompra);
    }

    private static string? NullSiVacio(string? texto, int maximo)
        => string.IsNullOrWhiteSpace(texto) ? null : Truncar(texto.Trim(), maximo);

    private static string Truncar(string valor, int maximo) => valor.Length <= maximo ? valor : valor[..maximo];
}
