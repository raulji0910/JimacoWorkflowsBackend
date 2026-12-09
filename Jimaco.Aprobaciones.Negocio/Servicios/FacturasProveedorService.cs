using Jimaco.Aprobaciones.Modelo;
using Jimaco.Aprobaciones.Modelo.Entidades;
using Jimaco.Aprobaciones.Negocio.Conciliacion;
using Jimaco.Aprobaciones.Negocio.DTOs;
using Jimaco.Aprobaciones.Negocio.FacturasProveedor;
using Jimaco.Aprobaciones.Negocio.Interfaces;
using System.Text.Json;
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
            r.PlazoProveedor = e.PlazoProveedor;
            r.IdDireccionProveedor = e.IdDireccionProveedor;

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
            .Select(r => Map(r, calculo.Creaciones.GetValueOrDefault(r.Xml.FacturaId)))
            .OrderByDescending(f => f.FechaEmision).ThenBy(f => f.NombreProveedor)
            .ToList();

        var sinFactura = calculo.Resultado.RemisionesSinFactura
            .Where(r => r.Remision.Fecha <= hasta)
            .Select(r => new RemisionSinFacturaDto(r.Remision.Numero, r.Remision.Fecha, r.Remision.NitProveedor, r.Remision.NombreProveedor,
                r.Subtotal, r.Iva,
                r.Remision.Renglones.Where(x => x.NumeroOrdenCompra is not null).Select(x => x.NumeroOrdenCompra!.Value).Distinct().Order().ToList(),
                hoy.DayNumber - r.Remision.Fecha.DayNumber,
                calculo.Elaboro.GetValueOrDefault(r.Remision.IdAsientoContable),
                r.Remision.IdAsientoContable))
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
            sinFactura.Count,
            facturas.Count(f => f.Estado is EstadoFacturaAutomatica.PorCrear or EstadoFacturaAutomatica.CreadaEnWO or EstadoFacturaAutomatica.ErrorCreacion),
            facturas.Count(f => f.Estado == EstadoFacturaAutomatica.ErrorCreacion));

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

        var ordenesCompra = await OrdenesDelCruceAsync(resultado.Remisiones, factura.NitEmisor, ct);

        var fcj = resultado.FacturaCompra;
        var fcjDto = fcj is null || !fcj.TieneDatosContables
            ? null
            : new FacturaCompraRegistradaDto(fcj.Numero, fcj.Fecha, fcj.Base, fcj.Iva, fcj.ReteFuente, fcj.ReteIca, fcj.ReteIva,
                fcj.ValorCaja > 0, fcj.ValorCaja + fcj.ValorProveedores);

        return new DetalleFacturaAutomaticaDto(Map(resultado, calculo.Creaciones.GetValueOrDefault(facturaId)), renglonesXml, remisiones, resultado.Propuesta,
            new RetencionesXmlDto(factura.ReteFuente, factura.ReteIca, factura.ReteIva), fcjDto, ordenesCompra);
    }

    /// <summary>Detalle de una RPJ que sigue sin factura (clic en "RPJ sin factura").</summary>
    public async Task<DetalleRemisionSinFacturaDto?> ObtenerDetalleRemisionAsync(int idAsientoContable, int usuarioId, CancellationToken ct = default)
    {
        await ExigirPermisoAsync(usuarioId, ct);
        var calculo = await CalcularAsync(ct);
        var sinFactura = calculo.Resultado.RemisionesSinFactura.FirstOrDefault(r => r.Remision.IdAsientoContable == idAsientoContable);
        if (sinFactura is null) return null;

        var r = sinFactura.Remision;
        var hoy = ConciliacionService.HoyColombia(reloj);
        var elaboro = calculo.Elaboro.GetValueOrDefault(r.IdAsientoContable);
        var resumen = new RemisionSinFacturaDto(r.Numero, r.Fecha, r.NitProveedor, r.NombreProveedor, sinFactura.Subtotal, sinFactura.Iva,
            r.Renglones.Where(x => x.NumeroOrdenCompra is not null).Select(x => x.NumeroOrdenCompra!.Value).Distinct().Order().ToList(),
            hoy.DayNumber - r.Fecha.DayNumber, elaboro, r.IdAsientoContable);
        var detalle = new RemisionDetalleDto(r.Numero, r.Fecha, elaboro, sinFactura.Subtotal, sinFactura.Iva,
            r.Renglones.Select(x => new RenglonRemisionDto(x.Codigo, x.Descripcion, x.Cantidad, x.ValorUnitario, x.Base,
                x.PorcentajeIva, x.CuentaInventario, x.NumeroOrdenCompra, x.CantidadOrdenCompra, x.ValorUnitarioOrdenCompra)).ToList());
        var ordenesCompra = await OrdenesDelCruceAsync([r], r.NitProveedor, ct);
        var segunOc = Math.Round(r.Renglones.Sum(x => x.BaseSegunOc), 0, MidpointRounding.AwayFromZero);
        var cuadraOc = r.Renglones.All(x => x.NumeroOrdenCompra is not null)
                       && Math.Abs(Math.Round(sinFactura.Subtotal, 0, MidpointRounding.AwayFromZero) - segunOc) <= calculo.Configuracion.ToleranciaPesos
                       && r.Renglones.All(x => x.CantidadOrdenCompra is null || x.Cantidad <= x.CantidadOrdenCompra);

        // Facturas del mismo proveedor que llegaron y no se cruzaron con ninguna remisión (±90 días).
        var nit = LectorFacturaElectronica.NormalizarNit(r.NitProveedor);
        var delProveedor = calculo.Resultado.Facturas
            .Where(f => LectorFacturaElectronica.NormalizarNit(f.Xml.Factura.NitEmisor) == nit
                        && f.Estado is EstadoFacturaAutomatica.Diferencia or EstadoFacturaAutomatica.FaltaRemision or EstadoFacturaAutomatica.Manual
                        && Math.Abs(f.Xml.Factura.FechaEmision.DayNumber - r.Fecha.DayNumber) <= 90)
            .OrderBy(f => Math.Abs(f.Xml.Factura.Subtotal - sinFactura.Subtotal))
            .Take(10)
            .Select(f => Map(f, calculo.Creaciones.GetValueOrDefault(f.Xml.FacturaId)))
            .ToList();

        return new DetalleRemisionSinFacturaDto(resumen, detalle, ordenesCompra, segunOc, cuadraOc, delProveedor);
    }

    /// <summary>Las OC de los renglones: su valor en WO (copia de la conciliación) y lo que se recibe de cada una.</summary>
    private async Task<List<OrdenCompraCruceDto>> OrdenesDelCruceAsync(IEnumerable<RemisionProveedor> remisiones, string nitProveedor, CancellationToken ct)
    {
        var renglonesConOc = remisiones.SelectMany(r => r.Renglones).Where(x => x.NumeroOrdenCompra is not null).ToList();
        var numerosOc = renglonesConOc.Select(x => x.NumeroOrdenCompra!.Value).Distinct().ToList();
        var ocs = await db.OrdenesCompraWorldOffice.AsNoTracking()
            .Where(o => !o.Anulada && numerosOc.Contains(o.Numero))
            .ToListAsync(ct);
        var nit = LectorFacturaElectronica.NormalizarNit(nitProveedor);
        return numerosOc.Order().Select(n =>
        {
            var oc = ocs.FirstOrDefault(o => o.Numero == n && LectorFacturaElectronica.NormalizarNit(o.NitProveedor) == nit)
                     ?? ocs.FirstOrDefault(o => o.Numero == n);
            var suyos = renglonesConOc.Where(x => x.NumeroOrdenCompra == n).ToList();
            return new OrdenCompraCruceDto(n, oc?.Fecha, oc?.Emisor, oc?.Subtotal, oc?.Iva,
                suyos.Sum(x => x.Base),
                Math.Round(suyos.Sum(x => x.Cantidad * (x.ValorUnitarioOrdenCompra ?? x.ValorUnitario)), 0, MidpointRounding.AwayFromZero));
        }).ToList();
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
        if (dto.CrearEnWorldOffice is { } crear)
            config.CrearEnWorldOffice = crear;
        if (dto.FechaInicio is { } desde)
        {
            if (desde < new DateOnly(2026, 1, 1) || desde > ConciliacionService.HoyColombia(reloj))
                throw new ArgumentException("La fecha de inicio debe estar entre el 1 de enero de 2026 y hoy.");
            config.FechaInicio = desde;
        }
        config.FechaActualizacion = reloj.GetUtcNow().UtcDateTime;
        config.ActualizadoPor = Truncar(usuario!.Nombre, 200);
        await db.SaveChangesAsync(ct);
        return MapConfiguracion(config);
    }

    // ======================== Fase 2: aprobar y grabar en WO ========================

    /// <summary>
    /// Contabilidad aprueba facturas de la bandeja: se recalcula el cruce, se congela la FCJ (con las
    /// retenciones que fije para las de "Revisar") y queda en cola para el Sincronizador. Solo "Lista" o
    /// "Revisar" confirmada; nunca Diferencia, Falta remisión, Manual ni Registrada.
    /// </summary>
    public async Task<CrearFacturasCompraResultadoDto> AprobarAsync(CrearFacturasCompraDto dto, int usuarioId, CancellationToken ct = default)
    {
        var usuario = await ExigirContabilizarAsync(usuarioId, ct);
        if (dto.Facturas is null || dto.Facturas.Count == 0)
            throw new ArgumentException("Elegí al menos una factura.");
        if (dto.Facturas.Count > 100)
            throw new ArgumentException("Máximo 100 facturas por aprobación.");
        if (string.IsNullOrWhiteSpace(usuario.UsuarioWO) || usuario.IdTerceroWO is null)
            throw new InvalidOperationException("Tu usuario no tiene \"Usuario de WO\" y \"Persona en WO\" configurados (Administración → Usuarios): la FCJ sale con tu nombre como \"Elaborado por\".");

        var calculo = await CalcularAsync(ct);
        if (!calculo.Configuracion.CrearEnWorldOffice)
            throw new InvalidOperationException("La creación de facturas en World Office está apagada (Parámetros).");

        var ahora = reloj.GetUtcNow().UtcDateTime;
        var rechazadas = new List<string>();
        var aprobadas = 0;
        foreach (var item in dto.Facturas.DistinctBy(f => f.FacturaId))
        {
            var r = calculo.Resultado.Facturas.FirstOrDefault(x => x.Xml.FacturaId == item.FacturaId);
            var etiqueta = r is null ? $"Factura #{item.FacturaId}" : $"{r.Xml.Factura.Numero} ({r.Xml.Factura.NombreEmisor})";
            if (r is null)
            {
                rechazadas.Add($"{etiqueta}: no está en la bandeja.");
                continue;
            }
            if (calculo.Creaciones.ContainsKey(item.FacturaId))
            {
                rechazadas.Add($"{etiqueta}: ya fue aprobada.");
                continue;
            }
            if (r.Estado == EstadoFacturaAutomatica.RevisarRetenciones && !item.Revisada)
            {
                rechazadas.Add($"{etiqueta}: está en \"Revisar\"; confirmá que la revisaste.");
                continue;
            }
            if (r.Estado is not (EstadoFacturaAutomatica.Lista or EstadoFacturaAutomatica.RevisarRetenciones) || r.Propuesta is null)
            {
                rechazadas.Add($"{etiqueta}: en estado {r.Estado} no se puede crear.");
                continue;
            }
            if (r.Propuesta.Asiento.Any(l => l.Cuenta.StartsWith('(')))
            {
                rechazadas.Add($"{etiqueta}: hay productos sin cuenta contable en WO; hacela a mano.");
                continue;
            }

            FcjPropuesta propuesta;
            try
            {
                propuesta = MotorFacturasProveedor.AjustarRetenciones(r.Propuesta, item.ReteFuente, item.ReteIca);
            }
            catch (ArgumentException ex)
            {
                rechazadas.Add($"{etiqueta}: {ex.Message}");
                continue;
            }

            var primera = calculo.RemisionesPorAsiento[r.Remisiones[0].IdAsientoContable];
            var ordenes = r.OrdenesCompra;
            var datos = new FcjCongeladaDto(
                item.FacturaId,
                r.Xml.Factura.FechaEmision,
                r.Xml.Factura.Numero.Trim(),
                primera.IdTerceroProveedor,
                primera.NitProveedor,
                primera.IdDireccionProveedor,
                primera.PlazoProveedor,
                ordenes.Count == 0 ? null : string.Join("-", ordenes),
                propuesta.Contado ? 1 : 2,
                usuario.IdTerceroWO!.Value,
                usuario.UsuarioWO!.Trim(),
                r.Remisiones.SelectMany(x => x.Renglones)
                    .Select(x => new RenglonFcjDto(x.IdRenglonWO, 0, x.Cantidad, x.ValorUnitario, x.PorcentajeIva))
                    .ToList(),
                propuesta,
                r.Remisiones);
            // El IdInventario lo valida el writer contra el renglón de la RPJ en WO (no se confía en la copia).
            var idInventario = calculo.RemisionesPorAsiento.Values.SelectMany(x => x.Renglones).ToDictionary(x => x.IdRenglonWO, x => x.IdInventario);
            datos = datos with { Renglones = datos.Renglones.Select(x => x with { IdInventario = idInventario.GetValueOrDefault(x.IdRenglonRpj) }).ToList() };

            db.CreacionesFacturaCompra.Add(new CreacionFacturaCompra
            {
                FacturaProveedorId = item.FacturaId,
                Estado = EstadoCreacionFacturaCompra.PorCrear,
                Prefijo = calculo.Configuracion.PrefijoFacturaCompra,
                DatosJson = JsonSerializer.Serialize(datos, OpcionesJson),
                Total = propuesta.Base + propuesta.Iva,
                NetoAPagar = propuesta.NetoAPagar,
                AprobadoPorUsuarioId = usuarioId,
                AprobadoPor = Truncar(usuario.Nombre, 200),
                FechaAprobacion = ahora,
            });
            aprobadas++;
        }

        await db.SaveChangesAsync(ct);
        return new CrearFacturasCompraResultadoDto(aprobadas, rechazadas);
    }

    /// <summary>Una creación con error se descarta: la factura vuelve a la bandeja para corregirla o hacerla a mano.</summary>
    public async Task DescartarCreacionAsync(int creacionId, int usuarioId, CancellationToken ct = default)
    {
        await ExigirContabilizarAsync(usuarioId, ct);
        var creacion = await db.CreacionesFacturaCompra.FirstOrDefaultAsync(c => c.Id == creacionId, ct)
            ?? throw new KeyNotFoundException("No existe esa aprobación.");
        if (creacion.Estado != EstadoCreacionFacturaCompra.Error)
            throw new InvalidOperationException(creacion.Estado == EstadoCreacionFacturaCompra.Creada
                ? "Ya está grabada en World Office: para deshacerla hay que anularla en WO."
                : "Solo se descarta una factura que World Office no aceptó.");
        creacion.Estado = EstadoCreacionFacturaCompra.Descartada;
        await db.SaveChangesAsync(ct);
    }

    // ======================== FCJ de gasto (2026-12-09) ========================

    /// <summary>Tipos de proveedor de WO (CCC_Retenciones), para mostrar por qué lleva o no retención.</summary>
    private static readonly Dictionary<int, string> TiposProveedorWO = new()
    {
        [1] = "Todos", [2] = "Persona natural responsable del IVA", [3] = "Persona jurídica", [4] = "Gran contribuyente no autorretenedor",
        [5] = "Gran contribuyente autorretenedor", [6] = "Persona natural no responsable del IVA", [7] = "Persona jurídica autorretenedor",
        [8] = "Persona natural autorretenedor", [9] = "Tercero del exterior", [10] = "Sociedad de comercialización internacional",
        [11] = "Entidad sin ánimo de lucro", [13] = "Persona natural responsable del IVA agente retenedor", [14] = "Ley 1429",
        [15] = "Institución del Estado", [16] = "Régimen simple persona jurídica", [17] = "Régimen simple persona natural",
    };

    /// <summary>
    /// Las cuentas del selector del pago extraordinario (TiposGiro activos, sin el anticipo) con su producto de servicio
    /// en WO: el de su mismo código o, para las subcuentas (51953001 PAPELERIA), el de la cuenta de 6 dígitos (519530).
    /// </summary>
    private async Task<List<(TipoGiro Tipo, ProductoGasto? Producto)>> CuentasGastoInternoAsync(CancellationToken ct)
    {
        var tipos = await db.TiposGiro.AsNoTracking().Where(t => t.Activo && !t.EsAnticipo).OrderBy(t => t.Orden).ThenBy(t => t.Nombre).ToListAsync(ct);
        var productos = (await db.ProductosGastoWorldOffice.AsNoTracking().ToListAsync(ct))
            .GroupBy(p => p.Codigo.Trim())
            .ToDictionary(g => g.Key, g =>
            {
                var p = g.OrderBy(x => x.IdInventario).First();
                return new ProductoGasto(p.IdInventario, p.Codigo.Trim(), p.Descripcion, p.Unidad,
                    JsonSerializer.Deserialize<List<CuentaContabilizacionGasto>>(p.CuentasJson, OpcionesJson) ?? []);
            });
        return tipos.Select(t =>
        {
            var codigo = t.CodigoCuenta.Trim();
            var producto = productos.GetValueOrDefault(codigo) ?? (codigo.Length > 6 ? productos.GetValueOrDefault(codigo[..6]) : null);
            return (t, producto);
        }).ToList();
    }

    public async Task<IReadOnlyList<CuentaGastoOpcionDto>> ListarCuentasGastoAsync(int usuarioId, CancellationToken ct = default)
    {
        await ExigirPermisoAsync(usuarioId, ct);
        return (await CuentasGastoInternoAsync(ct))
            .Select(x => new CuentaGastoOpcionDto(x.Tipo.Id, x.Tipo.Nombre, x.Tipo.Grupo, x.Tipo.CodigoCuenta, x.Producto?.Codigo, x.Producto is not null))
            .ToList();
    }

    public async Task<IReadOnlyList<FacturaGastoPrevisualizacionDto>> PrevisualizarGastosAsync(PrevisualizarGastosDto dto, int usuarioId, CancellationToken ct = default)
    {
        await ExigirPermisoAsync(usuarioId, ct);
        if (dto.Facturas is null || dto.Facturas.Count == 0) return [];
        if (dto.Facturas.Count > 100)
            throw new ArgumentException("Máximo 100 facturas a la vez.");
        var (resultados, _) = await CalcularGastosAsync(dto.Facturas, ct);
        return resultados.Select(r => r.Vista).ToList();
    }

    public async Task<CrearFacturasCompraResultadoDto> AprobarGastosAsync(PrevisualizarGastosDto dto, int usuarioId, CancellationToken ct = default)
    {
        var usuario = await ExigirContabilizarAsync(usuarioId, ct);
        if (dto.Facturas is null || dto.Facturas.Count == 0)
            throw new ArgumentException("Elegí al menos una factura.");
        if (dto.Facturas.Count > 100)
            throw new ArgumentException("Máximo 100 facturas por aprobación.");
        if (string.IsNullOrWhiteSpace(usuario.UsuarioWO) || usuario.IdTerceroWO is null)
            throw new InvalidOperationException("Tu usuario no tiene \"Usuario de WO\" y \"Persona en WO\" configurados (Administración → Usuarios): la FCJ sale con tu nombre como \"Elaborado por\".");

        var (resultados, configuracion) = await CalcularGastosAsync(dto.Facturas, ct);
        if (!configuracion.CrearEnWorldOffice)
            throw new InvalidOperationException("La creación de facturas en World Office está apagada (Parámetros).");

        var ahora = reloj.GetUtcNow().UtcDateTime;
        var rechazadas = new List<string>();
        var aprobadas = 0;
        foreach (var r in resultados)
        {
            var v = r.Vista;
            var etiqueta = string.IsNullOrEmpty(v.Numero) ? $"Factura #{v.FacturaId}" : $"{v.Numero} ({v.NombreProveedor})";
            if (v.Error is not null || v.Propuesta is null || r.Proveedor is null)
            {
                rechazadas.Add($"{etiqueta}: {v.Error ?? "falta escoger la cuenta de cada renglón."}");
                continue;
            }
            if (!v.Propuesta.RetencionesSeguras && !r.Seleccion.Revisada)
            {
                rechazadas.Add($"{etiqueta}: tiene avisos para revisar; confirmá que la revisaste.");
                continue;
            }

            FcjPropuesta propuesta;
            try
            {
                propuesta = MotorFacturasProveedor.AjustarRetenciones(v.Propuesta, r.Seleccion.ReteFuente, r.Seleccion.ReteIca);
            }
            catch (ArgumentException ex)
            {
                rechazadas.Add($"{etiqueta}: {ex.Message}");
                continue;
            }

            var datos = new FcjGastoCongeladaDto(
                v.FacturaId, v.FechaEmision, v.Numero.Trim(),
                r.Proveedor.IdTercero, r.Proveedor.Nit, r.Proveedor.IdDireccion, r.Proveedor.Plazo,
                v.FormaPago, usuario.IdTerceroWO!.Value, usuario.UsuarioWO!.Trim(),
                r.Renglones, propuesta);
            db.CreacionesFacturaCompra.Add(new CreacionFacturaCompra
            {
                FacturaProveedorId = v.FacturaId,
                Estado = EstadoCreacionFacturaCompra.PorCrear,
                Prefijo = configuracion.PrefijoFacturaCompra,
                DatosJson = JsonSerializer.Serialize(datos, OpcionesJson),
                Total = propuesta.Base + propuesta.Iva,
                NetoAPagar = propuesta.NetoAPagar,
                AprobadoPorUsuarioId = usuarioId,
                AprobadoPor = Truncar(usuario.Nombre, 200),
                FechaAprobacion = ahora,
                EsGasto = true,
            });
            aprobadas++;
        }

        await db.SaveChangesAsync(ct);
        return new CrearFacturasCompraResultadoDto(aprobadas, rechazadas);
    }

    private sealed record CalculoGasto(FacturaGastoPrevisualizacionDto Vista, FacturaGastoSeleccionDto Seleccion, ProveedorGasto? Proveedor, IReadOnlyList<RenglonGasto> Renglones);

    /// <summary>
    /// La FCJ de gasto de cada factura escogida: solo las "Manual" (proveedor sin remisiones) que no estén aprobadas ni
    /// registradas en WO. La cuenta de cada tasa de IVA: la escogida o, si no, la sugerida por el historial del proveedor.
    /// </summary>
    private async Task<(List<CalculoGasto> Resultados, ConfiguracionFacturasProveedor Configuracion)> CalcularGastosAsync(
        IReadOnlyList<FacturaGastoSeleccionDto> seleccion, CancellationToken ct)
    {
        var calculo = await CalcularAsync(ct);
        var reglas = new ReglasFacturasProveedor(calculo.Configuracion.ToleranciaPesos, calculo.Configuracion.ValorUvt,
            calculo.Configuracion.UmbralReteFuenteUvt, calculo.Configuracion.UmbralReteIcaUvt, calculo.Configuracion.TarifaReteFuente);
        var ids = seleccion.Select(s => s.FacturaId).Distinct().ToList();
        var lineas = (await db.FacturasProveedor.AsNoTracking()
                .Where(f => ids.Contains(f.Id))
                .Select(f => new { f.Id, Renglones = f.Renglones.OrderBy(r => r.Orden).ThenBy(r => r.Id).Select(r => new { r.Descripcion, r.Cantidad, r.Subtotal, r.PorcentajeIva }).ToList() })
                .ToListAsync(ct))
            .ToDictionary(f => f.Id, f => f.Renglones);

        var cuentas = await CuentasGastoInternoAsync(ct);
        var porTipo = cuentas.ToDictionary(c => c.Tipo.Id);

        var resultados = calculo.Resultado.Facturas.Where(r => ids.Contains(r.Xml.FacturaId)).ToDictionary(r => r.Xml.FacturaId);
        var nits = resultados.Values.Select(r => LectorFacturaElectronica.NormalizarNit(r.Xml.Factura.NitEmisor)).Distinct().ToList();
        var terceros = (await db.TercerosProveedorWorldOffice.AsNoTracking().Where(t => nits.Contains(t.Nit)).ToListAsync(ct))
            .GroupBy(t => t.Nit)
            .ToDictionary(g => g.Key, g => g.OrderByDescending(t => t.ProductosRecientes != null).ThenByDescending(t => t.IdTercero).First());
        var desdeHistorial = calculo.Configuracion.FechaInicio.AddDays(-reglas.HistorialDias);
        var historial = (await db.FacturasCompraWorldOffice.AsNoTracking()
                .Where(f => !f.Anulada && f.Fecha >= desdeHistorial)
                .Select(f => new FacturaCompraRegistrada(f.IdAsientoContable, f.Numero, f.Fecha, f.NitProveedor, f.DocumentoExterno,
                    f.FormaPago, f.Base, f.Iva, f.ReteFuente, f.TasaReteFuente, f.CuentaReteFuente, f.ReteIca, f.ReteIva,
                    f.ValorCaja, f.ValorProveedores))
                .ToListAsync(ct))
            .Where(f => nits.Contains(LectorFacturaElectronica.NormalizarNit(f.NitProveedor)))
            .ToLookup(f => LectorFacturaElectronica.NormalizarNit(f.NitProveedor));

        var salida = new List<CalculoGasto>();
        foreach (var s in seleccion.DistinctBy(x => x.FacturaId))
        {
            var formaPago = s.FormaPago == MotorFacturasGasto.FormaPagoContado ? MotorFacturasGasto.FormaPagoContado : MotorFacturasGasto.FormaPagoCredito;
            if (!resultados.TryGetValue(s.FacturaId, out var r))
            {
                salida.Add(new CalculoGasto(new FacturaGastoPrevisualizacionDto(s.FacturaId, "", default, "", "", 0, 0, 0, formaPago, [], null,
                    "No está en la bandeja (anterior a la fecha de inicio del módulo o es una nota crédito).", null), s, null, []));
                continue;
            }
            var f = r.Xml.Factura;
            IReadOnlyList<LineaGastoDto>? lineasDto = null;
            FacturaGastoPrevisualizacionDto Vista(IReadOnlyList<GrupoIvaGastoDto> grupos, FcjPropuesta? propuesta, string? error, string? tipo) =>
                new(s.FacturaId, f.Numero, f.FechaEmision, f.NitEmisor, f.NombreEmisor, f.Subtotal, f.Iva, f.Total, formaPago, grupos, propuesta, error, tipo, lineasDto);

            if (r.Estado != EstadoFacturaAutomatica.Manual)
            {
                var motivo = r.Estado switch
                {
                    EstadoFacturaAutomatica.Registrada => $"ya está registrada en WO (FCJ {r.FacturaCompra?.Numero}).",
                    EstadoFacturaAutomatica.PorCrear or EstadoFacturaAutomatica.CreadaEnWO or EstadoFacturaAutomatica.ErrorCreacion => "ya fue aprobada.",
                    _ => "el proveedor tiene remisiones en WO: va por \"Listas\" / \"Revisar\", no como gasto.",
                };
                salida.Add(new CalculoGasto(Vista([], null, "No se crea como gasto: " + motivo, null), s, null, []));
                continue;
            }

            var nit = LectorFacturaElectronica.NormalizarNit(f.NitEmisor);
            // Las líneas del XML con el IVA que el contador haya cambiado.
            var delXml = lineas.GetValueOrDefault(s.FacturaId) ?? [];
            var lineasXml = delXml.Select(l => new LineaXmlGasto(l.Descripcion, l.Subtotal, l.PorcentajeIva)).ToList();
            var (lineasUsadas, ivaModificado, errorCambios) = MotorFacturasGasto.AplicarCambiosIva(lineasXml,
                s.CambiosIva?.Select(c => (c.Indice, c.PorcentajeIva)).ToList());
            lineasDto = delXml.Select((l, i) => new LineaGastoDto(i, l.Descripcion, l.Cantidad, l.Subtotal, l.PorcentajeIva,
                Math.Round(lineasUsadas[i].PorcentajeIva ?? 0m, 2))).ToList();
            if (errorCambios is not null)
            {
                salida.Add(new CalculoGasto(Vista([], null, errorCambios, null), s, null, []));
                continue;
            }
            var (grupos, errorGrupos) = MotorFacturasGasto.GruposIva(f, lineasUsadas, reglas.ToleranciaPesos, ivaModificado);
            terceros.TryGetValue(nit, out var tercero);
            var tipoProveedor = tercero?.IdPropiedadRetencion is { } prop ? TiposProveedorWO.GetValueOrDefault(prop, $"Tipo {prop}") : null;

            // Sugerencia: el producto que más usa el proveedor en sus FCJ de gasto, si está en la lista (primero la cuenta de igual código).
            int? sugerido = null;
            foreach (var codigo in (tercero?.ProductosRecientes ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var exacta = cuentas.Where(x => x.Producto?.Codigo == codigo)
                    .OrderBy(x => x.Tipo.CodigoCuenta.Trim() == codigo ? 0 : 1)
                    .Select(x => (int?)x.Tipo.Id)
                    .FirstOrDefault();
                if (exacta is not null) { sugerido = exacta; break; }
            }

            var gruposDto = grupos.Select(g =>
            {
                var escogido = s.Renglones?.FirstOrDefault(x => x.PorcentajeIva == g.PorcentajeIva)?.TipoGiroId;
                return new GrupoIvaGastoDto(g.PorcentajeIva, g.Base, g.Iva, g.Descripciones, escogido ?? sugerido, escogido is null && sugerido is not null);
            }).ToList();

            if (errorGrupos is not null)
            {
                salida.Add(new CalculoGasto(Vista(gruposDto, null, errorGrupos, tipoProveedor), s, null, []));
                continue;
            }
            if (tercero is null)
            {
                salida.Add(new CalculoGasto(Vista(gruposDto, null,
                    $"El proveedor (NIT {nit}) no está creado en World Office o el Sincronizador todavía no lo cargó (lo hace cada 10 minutos).", null), s, null, []));
                continue;
            }
            var proveedor = new ProveedorGasto(tercero.IdTercero, tercero.Nit, tercero.Nombre, tercero.IdPropiedadRetencion,
                tercero.AplicaReteIca, tercero.TarifaIca, tercero.Plazo, tercero.IdDireccion);

            if (gruposDto.Any(g => g.TipoGiroId is null))
            {
                salida.Add(new CalculoGasto(Vista(gruposDto, null, null, tipoProveedor), s, proveedor, []));
                continue;
            }
            var elegidos = new List<RenglonGastoElegido>();
            string? errorCuenta = null;
            foreach (var g in gruposDto)
            {
                if (!porTipo.TryGetValue(g.TipoGiroId!.Value, out var c))
                    errorCuenta = "Una de las cuentas escogidas ya no está en la lista.";
                else if (c.Producto is null)
                    errorCuenta = $"La cuenta {c.Tipo.Nombre} no tiene producto de servicio en WO: no se puede grabar (escogé otra o creá el producto en WO).";
                else
                    elegidos.Add(new RenglonGastoElegido(g.PorcentajeIva, c.Producto, NombreSinCodigo(c.Tipo.Nombre)));
            }
            if (errorCuenta is not null)
            {
                salida.Add(new CalculoGasto(Vista(gruposDto, null, errorCuenta, tipoProveedor), s, proveedor, []));
                continue;
            }

            try
            {
                var propuesta = MotorFacturasGasto.Proponer(f, grupos, elegidos, proveedor, formaPago == MotorFacturasGasto.FormaPagoContado,
                    historial[nit].ToList(), reglas, ivaModificado);
                salida.Add(new CalculoGasto(Vista(gruposDto, propuesta.Propuesta, null, tipoProveedor), s, proveedor, propuesta.Renglones));
            }
            catch (InvalidOperationException ex)
            {
                salida.Add(new CalculoGasto(Vista(gruposDto, null, ex.Message, tipoProveedor), s, proveedor, []));
            }
        }
        return (salida, calculo.Configuracion);
    }

    /// <summary>"529566 PEAJES" → "PEAJES" (la nota de la FCJ).</summary>
    private static string NombreSinCodigo(string nombre)
    {
        var partes = nombre.Trim().Split(' ', 2);
        return partes.Length == 2 && partes[0].All(char.IsDigit) ? partes[1].Trim() : nombre.Trim();
    }

    public async Task<NecesidadesCatalogoGastoDto> NecesidadesCatalogoGastoAsync(CancellationToken ct = default)
    {
        var config = await ConfiguracionAsync(ct);
        var codigos = (await db.TiposGiro.AsNoTracking().Where(t => t.Activo && !t.EsAnticipo).Select(t => t.CodigoCuenta).ToListAsync(ct))
            .Select(c => c.Trim())
            .SelectMany(c => c.Length > 6 ? new[] { c, c[..6] } : [c])
            .Distinct()
            .Order()
            .ToList();
        var nits = (await db.FacturasProveedor.AsNoTracking()
                .Where(f => f.FechaEmision >= config.FechaInicio)
                .Select(f => f.NitEmisor)
                .Distinct()
                .ToListAsync(ct))
            .Select(LectorFacturaElectronica.NormalizarNit)
            .Where(n => n.Length > 0)
            .Distinct()
            .Order()
            .ToList();
        return new NecesidadesCatalogoGastoDto(codigos, nits);
    }

    /// <summary>Reemplaza los productos de gasto (si vino alguno) y actualiza/agrega los proveedores.</summary>
    public async Task<CatalogoGastoResultadoDto> SincronizarCatalogoGastoAsync(CatalogoGastoEntradaDto entrada, CancellationToken ct = default)
    {
        var ahora = reloj.GetUtcNow().UtcDateTime;
        if (entrada.Productos.Count > 0)
        {
            db.ProductosGastoWorldOffice.RemoveRange(await db.ProductosGastoWorldOffice.ToListAsync(ct));
            foreach (var p in entrada.Productos.DistinctBy(p => p.IdInventario))
                db.ProductosGastoWorldOffice.Add(new ProductoGastoWorldOffice
                {
                    IdInventario = p.IdInventario,
                    Codigo = Truncar(p.Codigo.Trim(), 30),
                    Descripcion = Truncar(p.Descripcion.Trim(), 300),
                    Unidad = NullSiVacio(p.Unidad, 30),
                    CuentasJson = JsonSerializer.Serialize(p.Cuentas, OpcionesJson),
                    FechaSincronizacion = ahora,
                });
        }

        var idsTerceros = entrada.Terceros.Select(t => t.IdTercero).ToList();
        var existentes = await db.TercerosProveedorWorldOffice.Where(t => idsTerceros.Contains(t.IdTercero)).ToDictionaryAsync(t => t.IdTercero, ct);
        foreach (var t in entrada.Terceros.DistinctBy(t => t.IdTercero))
        {
            if (!existentes.TryGetValue(t.IdTercero, out var x))
            {
                x = new TerceroProveedorWorldOffice { IdTercero = t.IdTercero, Nit = "", Nombre = "" };
                db.TercerosProveedorWorldOffice.Add(x);
            }
            x.Nit = Truncar(LectorFacturaElectronica.NormalizarNit(t.Nit), 20);
            x.Nombre = Truncar(t.Nombre.Trim(), 300);
            x.IdPropiedadRetencion = t.IdPropiedadRetencion;
            x.AplicaReteIca = t.AplicaReteIca;
            x.TarifaIca = t.TarifaIca;
            x.Plazo = t.Plazo;
            x.IdDireccion = t.IdDireccion;
            x.ProductosRecientes = NullSiVacio(string.Join(",", t.ProductosRecientes.Select(c => c.Trim())), 300);
            x.FechaSincronizacion = ahora;
        }
        await db.SaveChangesAsync(ct);
        return new CatalogoGastoResultadoDto(entrada.Productos.Count, entrada.Terceros.Count);
    }

    public async Task<PendientesFacturasCompraDto> ListarPendientesCreacionAsync(CancellationToken ct = default)
    {
        var config = await ConfiguracionAsync(ct);
        var pendientes = await db.CreacionesFacturaCompra.AsNoTracking()
            .Where(c => c.Estado == EstadoCreacionFacturaCompra.PorCrear)
            .OrderBy(c => c.Id)
            .ToListAsync(ct);
        return new PendientesFacturasCompraDto(
            config.CrearEnWorldOffice,
            pendientes.Count,
            config.CrearEnWorldOffice
                ? pendientes.Where(c => !c.EsGasto).Select(c => new PendienteFacturaCompraDto(c.Id, c.Prefijo,
                    JsonSerializer.Deserialize<FcjCongeladaDto>(c.DatosJson, OpcionesJson)!)).ToList()
                : [],
            config.CrearEnWorldOffice
                ? pendientes.Where(c => c.EsGasto).Select(c => new PendienteFacturaGastoDto(c.Id, c.Prefijo,
                    JsonSerializer.Deserialize<FcjGastoCongeladaDto>(c.DatosJson, OpcionesJson)!)).ToList()
                : []);
    }

    public async Task ConfirmarCreadaAsync(int creacionId, FacturaCompraCreadaDto dto, CancellationToken ct = default)
    {
        var creacion = await db.CreacionesFacturaCompra.FirstOrDefaultAsync(c => c.Id == creacionId, ct)
            ?? throw new KeyNotFoundException("No existe esa aprobación.");
        if (!string.Equals(creacion.Prefijo, dto.Prefijo, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"El prefijo grabado ({dto.Prefijo}) no es el aprobado ({creacion.Prefijo}).");
        creacion.Estado = EstadoCreacionFacturaCompra.Creada;
        creacion.NumeroWO = dto.Numero;
        creacion.IdAsientoContableWO = dto.IdAsientoContable;
        creacion.FechaCreacionWO = reloj.GetUtcNow().UtcDateTime;
        creacion.MensajeError = null;
        await db.SaveChangesAsync(ct);
    }

    public async Task ReportarErrorCreacionAsync(int creacionId, string mensaje, CancellationToken ct = default)
    {
        var creacion = await db.CreacionesFacturaCompra.FirstOrDefaultAsync(c => c.Id == creacionId, ct)
            ?? throw new KeyNotFoundException("No existe esa aprobación.");
        if (creacion.Estado == EstadoCreacionFacturaCompra.Creada) return;
        creacion.Estado = EstadoCreacionFacturaCompra.Error;
        creacion.MensajeError = Truncar(string.IsNullOrWhiteSpace(mensaje) ? "World Office no aceptó la factura." : mensaje.Trim(), 1000);
        await db.SaveChangesAsync(ct);
    }

    private async Task<Usuario> ExigirContabilizarAsync(int usuarioId, CancellationToken ct)
    {
        var usuario = await db.Usuarios.AsNoTracking().FirstOrDefaultAsync(u => u.Id == usuarioId && u.Activo, ct);
        var puede = usuario is not null && await db.UsuarioRoles
            .AnyAsync(ur => ur.UsuarioId == usuarioId && ur.Rol.Activo && ur.Rol.PuedeContabilizarFacturasProveedor, ct);
        if (!puede)
            throw new UnauthorizedAccessException("No tenés permiso para aprobar facturas de proveedor (rol \"Contabiliza facturas de proveedor\").");
        return usuario!;
    }

    // ======================== Cálculo ========================

    private sealed record Calculo(
        ResultadoFacturasAutomaticas Resultado,
        ConfiguracionFacturasProveedor Configuracion,
        Dictionary<int, string> Elaboro,
        Dictionary<int, CreacionFacturaCompra> Creaciones,
        Dictionary<int, RemisionProveedorWorldOffice> RemisionesPorAsiento);

    private static readonly EstadoCreacionFacturaCompra[] EstadosActivos =
        [EstadoCreacionFacturaCompra.PorCrear, EstadoCreacionFacturaCompra.Creada, EstadoCreacionFacturaCompra.Error];

    public static readonly JsonSerializerOptions OpcionesJson = new(JsonSerializerDefaults.Web);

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

        // Solo desde la fecha de inicio del módulo (Parámetros): facturas y remisiones anteriores no entran al cruce.
        var remisiones = await db.RemisionesProveedorWorldOffice.AsNoTracking()
            .Include(r => r.Renglones)
            .Where(r => r.Fecha >= config.FechaInicio)
            .ToListAsync(ct);
        var desdeXml = config.FechaInicio;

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

        // Facturas ya aprobadas (fase 2): salen del cruce y sus renglones de RPJ quedan reservados, aunque WO
        // todavía no los muestre facturados (el Sincronizador las graba en el minuto siguiente o tienen error).
        var creaciones = (await db.CreacionesFacturaCompra.AsNoTracking()
                .Where(c => EstadosActivos.Contains(c.Estado))
                .ToListAsync(ct))
            .GroupBy(c => c.FacturaProveedorId)
            .ToDictionary(g => g.Key, g => g.OrderByDescending(c => c.Id).First());
        var congeladas = creaciones.Where(p => !p.Value.EsGasto)
            .ToDictionary(p => p.Key, p => JsonSerializer.Deserialize<FcjCongeladaDto>(p.Value.DatosJson, OpcionesJson)!);
        var reservados = congeladas.Values.SelectMany(d => d.Renglones.Select(r => r.IdRenglonRpj)).ToHashSet();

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
            facturas.Where(f => !creaciones.ContainsKey(f.Id)).Select(f => new FacturaXml(f.Id, new FacturaElectronica(f.Cufe, f.Numero, f.TipoDocumento, f.FechaEmision,
                f.NitEmisor, f.NombreEmisor, f.NitReceptor, f.Subtotal, f.Iva, f.Total, f.ReferenciaOrden, [],
                f.ReteFuente, f.ReteIca, f.ReteIva))),
            remisiones.Select(r => new RemisionProveedor(r.IdAsientoContable, r.Numero, r.Fecha, r.NitProveedor, r.NombreProveedor,
                r.AplicaReteIca, r.TarifaIca, r.Anulada,
                r.Renglones.OrderBy(x => x.IdRenglonWO).Select(x => new RenglonRemision(x.IdRenglonWO, x.Codigo, x.Descripcion,
                    x.Cantidad, x.ValorUnitario, x.PorcentajeIva, x.CuentaInventario, x.CuentaIva, x.NumeroOrdenCompra,
                    reservados.Contains(x.IdRenglonWO) ? x.IdAsientoFacturaCompra ?? -1 : x.IdAsientoFacturaCompra,
                    x.FormaPagoOrdenCompra, x.CantidadOrdenCompra, x.ValorUnitarioOrdenCompra)).ToList())),
            fcjs,
            pagadasConCaja,
            reglas,
            totalesOc);

        // Las aprobadas vuelven a la lista con su estado de creación y la FCJ tal como se aprobó.
        var aprobadas = new List<ResultadoFacturaAutomatica>();
        foreach (var (facturaId, creacion) in creaciones)
        {
            var f = facturas.FirstOrDefault(x => x.Id == facturaId);
            if (f is null) continue; // fuera de la ventana de XML
            var xml = new FacturaXml(f.Id, new FacturaElectronica(f.Cufe, f.Numero, f.TipoDocumento, f.FechaEmision,
                f.NitEmisor, f.NombreEmisor, f.NitReceptor, f.Subtotal, f.Iva, f.Total, f.ReferenciaOrden, [],
                f.ReteFuente, f.ReteIca, f.ReteIva));
            var (estado, detalle) = creacion.Estado switch
            {
                EstadoCreacionFacturaCompra.Creada => (EstadoFacturaAutomatica.CreadaEnWO,
                    $"Grabada en World Office como {creacion.Prefijo} {creacion.NumeroWO:0}."),
                EstadoCreacionFacturaCompra.Error => (EstadoFacturaAutomatica.ErrorCreacion,
                    $"World Office no la aceptó: {creacion.MensajeError}"),
                _ => (EstadoFacturaAutomatica.PorCrear, $"Aprobada por {creacion.AprobadoPor}; el Sincronizador la graba en WO en el próximo minuto."),
            };
            if (creacion.EsGasto)
            {
                var gasto = JsonSerializer.Deserialize<FcjGastoCongeladaDto>(creacion.DatosJson, OpcionesJson)!;
                aprobadas.Add(new ResultadoFacturaAutomatica(xml, estado, [], gasto.Propuesta, "FCJ de gasto. " + detalle,
                    f.Subtotal - gasto.Propuesta.Base, f.Iva - gasto.Propuesta.Iva));
                continue;
            }
            var datos = congeladas[facturaId];
            var subtotal = datos.Remisiones.Sum(MotorFacturasProveedor.Subtotal);
            aprobadas.Add(new ResultadoFacturaAutomatica(xml, estado, datos.Remisiones, datos.Propuesta, detalle,
                f.Subtotal - subtotal, f.Iva - datos.Remisiones.Sum(MotorFacturasProveedor.Iva)));
        }
        resultado = resultado with { Facturas = resultado.Facturas.Concat(aprobadas).ToList() };

        var elaboro = remisiones.Where(r => r.Elaboro is not null).ToDictionary(r => r.IdAsientoContable, r => r.Elaboro!);
        return new Calculo(resultado, config, elaboro, creaciones, remisiones.ToDictionary(r => r.IdAsientoContable));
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

    private static FacturaAutomaticaDto Map(ResultadoFacturaAutomatica r, CreacionFacturaCompra? creacion = null)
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
            p?.CuadraOrdenCompra,
            creacion?.Id,
            creacion?.NumeroWO is null ? null : $"{creacion.Prefijo} {creacion.NumeroWO:0}",
            creacion?.MensajeError,
            creacion?.AprobadoPor,
            creacion?.FechaAprobacion);
    }

    private static ConfiguracionFacturasProveedorDto MapConfiguracion(ConfiguracionFacturasProveedor c)
        => new(c.ToleranciaPesos, c.ValorUvt, c.UmbralReteFuenteUvt, c.UmbralReteIcaUvt, c.TarifaReteFuente,
            c.PrefijoFacturaCompra, c.CrearEnWorldOffice, c.FechaActualizacion, c.ActualizadoPor, c.FechaInicio);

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

    /// <summary>
    /// Ve la bandeja solo quien aprueba (Rol.PuedeContabilizarFacturasProveedor) y el administrador. 2026-12-07: el rol
    /// Conciliador es solo para el menú Conciliación (pedido del usuario: el Asistente de Gerencia no debe verla).
    /// </summary>
    private async Task ExigirPermisoAsync(int usuarioId, CancellationToken ct)
    {
        var tienePermiso = await db.UsuarioRoles
            .Where(ur => ur.UsuarioId == usuarioId && ur.Usuario.Activo)
            .AnyAsync(ur => ur.RolId == AppDbContext.RolAdminId
                            || (ur.Rol.Activo && ur.Rol.PuedeContabilizarFacturasProveedor), ct);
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
