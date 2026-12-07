using Jimaco.Aprobaciones.Modelo;
using Jimaco.Aprobaciones.Modelo.Entidades;
using Jimaco.Aprobaciones.Negocio.DTOs;
using Jimaco.Aprobaciones.Negocio.FacturasProveedor;
using Jimaco.Aprobaciones.Negocio.Servicios;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Jimaco.Aprobaciones.TestUnitarios;

/// <summary>Facturas de proveedor automáticas, fase 2 (2026-12-07): aprobar → cola del Sincronizador → creada / error.</summary>
public class FacturasProveedorServiceTests
{
    private const int Camilo = 1;
    private const int Ana = 2; // ve la bandeja (conciliación) pero no aprueba
    private const string Nit = "890900652";
    private static readonly DateOnly Hoy = new(2026, 12, 7);

    private sealed class TiempoFijo : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2026, 12, 7, 15, 0, 0, TimeSpan.Zero);
    }

    private static (AppDbContext Db, FacturasProveedorService Servicio) Crear(bool encendida = true)
    {
        var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        db.Roles.AddRange(
            new Rol { Id = 900, Nombre = "Contabilidad", Activo = true, PuedeVerConciliacion = true, PuedeContabilizarFacturasProveedor = true },
            new Rol { Id = 901, Nombre = "Conciliador", Activo = true, PuedeVerConciliacion = true });
        db.Usuarios.AddRange(
            new Usuario { Id = Camilo, Nombre = "Camilo", Email = "c@x.com", PasswordHash = "x", UsuarioWO = "CAMILO", IdTerceroWO = 9700 },
            new Usuario { Id = Ana, Nombre = "Ana", Email = "a@x.com", PasswordHash = "x" });
        db.UsuarioRoles.AddRange(new UsuarioRol { UsuarioId = Camilo, RolId = 900 }, new UsuarioRol { UsuarioId = Ana, RolId = 901 });
        db.ConfiguracionFacturasProveedor.Add(new ConfiguracionFacturasProveedor { Id = 1, CrearEnWorldOffice = encendida });

        // Dos RPJ pendientes del proveedor: una de 100.000 (cuadra con FE1) y una de 1.000.000 (FE2, retención a revisar).
        db.RemisionesProveedorWorldOffice.AddRange(Rpj(4001, 100_000m, 77001), Rpj(4002, 1_000_000m, 77002));
        db.FacturasProveedor.AddRange(Xml(10, "FE1", 100_000m), Xml(11, "FE2", 1_000_000m));
        db.SaveChanges();
        db.ChangeTracker.Clear();
        return (db, new FacturasProveedorService(db, new TiempoFijo()));
    }

    private static RemisionProveedorWorldOffice Rpj(int numero, decimal valor, int renglon) => new()
    {
        IdAsientoContable = numero + 50000, Numero = numero, Fecha = Hoy.AddDays(-2), IdTerceroProveedor = 10855,
        NitProveedor = Nit, NombreProveedor = "FERRETERIA X", PlazoProveedor = 30, IdDireccionProveedor = 2269,
        Renglones =
        [
            new RemisionProveedorWorldOfficeRenglon
            {
                IdRenglonWO = renglon, IdInventario = 35170, Codigo = "P1", Descripcion = "TORNILLO", Cantidad = 1m, ValorUnitario = valor,
                PorcentajeIva = 19m, CuentaInventario = "14350203", CuentaIva = "24080201", NumeroOrdenCompra = 20339,
                FormaPagoOrdenCompra = 2, CantidadOrdenCompra = 1m, ValorUnitarioOrdenCompra = valor,
            }
        ]
    };

    private static FacturaProveedor Xml(int id, string numero, decimal subtotal) => new()
    {
        Id = id, Cufe = $"cufe-{numero}", Numero = numero, TipoDocumento = "01", FechaEmision = Hoy, NitEmisor = Nit,
        NombreEmisor = "FERRETERIA X", NitReceptor = "900632353", Subtotal = subtotal, Iva = subtotal * 0.19m, Total = subtotal * 1.19m,
        XmlGzip = [0], FechaRegistro = DateTime.UtcNow,
    };

    private static async Task<FacturaAutomaticaDto> EnBandeja(FacturasProveedorService s, int facturaId)
        => (await s.ObtenerBandejaAsync(Hoy.AddDays(-30), Hoy, Camilo)).Facturas.Single(f => f.FacturaId == facturaId);

    [Fact]
    public async Task AprobarUnaLista_QuedaEnColaCongeladaYReservaSuRemision()
    {
        var (db, s) = Crear();
        Assert.Equal(EstadoFacturaAutomatica.Lista, (await EnBandeja(s, 10)).Estado);

        var r = await s.AprobarAsync(new CrearFacturasCompraDto([new AprobacionFacturaProveedorDto(10)]), Camilo);

        Assert.Equal(1, r.Aprobadas);
        Assert.Empty(r.Rechazadas);
        var f = await EnBandeja(s, 10);
        Assert.Equal(EstadoFacturaAutomatica.PorCrear, f.Estado);
        Assert.Equal("Camilo", f.AprobadoPor);
        var bandeja = await s.ObtenerBandejaAsync(Hoy.AddDays(-30), Hoy, Camilo);
        Assert.DoesNotContain(bandeja.RemisionesSinFactura, x => x.Numero == 4001);

        var cola = await s.ListarPendientesCreacionAsync();
        var p = Assert.Single(cola.Pendientes);
        Assert.Equal("FCJ-2", p.Prefijo);
        Assert.Equal("FE1", p.Datos.NumeroFactura);
        Assert.Equal(10855, p.Datos.IdTerceroProveedor);
        Assert.Equal(9700, p.Datos.IdTerceroElabora);
        Assert.Equal("CAMILO", p.Datos.UsuarioWO);
        Assert.Equal(30, p.Datos.PlazoProveedor);
        Assert.Equal("20339", p.Datos.OrdenesCompra);
        Assert.Equal(2, p.Datos.FormaPago);
        var renglon = Assert.Single(p.Datos.Renglones);
        Assert.Equal((77001, 35170), (renglon.IdRenglonRpj, renglon.IdInventario));
        Assert.Contains(p.Datos.Propuesta.Asiento, l => l.Tipo == TipoLineaAsiento.Proveedores && l.Credito == 119_000m);
        Assert.Contains(p.Datos.Propuesta.Asiento, l => l.Tipo == TipoLineaAsiento.Iva && l.BaseRetencion == 100_000m && l.Porcentaje == 0.19m);
        _ = db;
    }

    [Fact]
    public async Task SoloConPermisoDeAprobar_VeLaBandeja()
    {
        // 2026-12-07: el rol "Contabilidad Facturas Proveedor" de QA solo tenía "Contabiliza facturas de proveedor".
        var (db, s) = Crear();
        db.Roles.Add(new Rol { Id = 902, Nombre = "Solo aprueba", Activo = true, PuedeContabilizarFacturasProveedor = true });
        db.Usuarios.Add(new Usuario { Id = 3, Nombre = "Contabilidad", Email = "k@x.com", PasswordHash = "x" });
        db.UsuarioRoles.Add(new UsuarioRol { UsuarioId = 3, RolId = 902 });
        db.SaveChanges();

        var bandeja = await s.ObtenerBandejaAsync(Hoy.AddDays(-30), Hoy, 3);
        Assert.NotEmpty(bandeja.Facturas);
    }

    [Fact]
    public async Task QuienApruebaPuedeCargarZipDian_YLoRepetidoNoSeDuplica()
    {
        var (db, _) = Crear();
        db.Roles.Add(new Rol { Id = 903, Nombre = "Solo aprueba", Activo = true, PuedeContabilizarFacturasProveedor = true });
        db.Usuarios.Add(new Usuario { Id = 4, Nombre = "Contabilidad", Email = "z@x.com", PasswordHash = "x" });
        db.UsuarioRoles.Add(new UsuarioRol { UsuarioId = 4, RolId = 903 });
        db.SaveChanges();
        var conciliacion = new ConciliacionService(db, new TiempoFijo());
        Stream Xml() => new MemoryStream(System.Text.Encoding.UTF8.GetBytes(LectorFacturaElectronicaTests.Invoice(numero: "FEZ9", descuentoGlobal: null)));

        var primera = await conciliacion.CargarArchivosAsync([new ArchivoCargado("fez9.xml", Xml())], 4);
        var segunda = await conciliacion.CargarArchivosAsync([new ArchivoCargado("fez9.xml", Xml())], 4);

        Assert.Equal(1, primera.Nuevas);
        Assert.Equal((0, 1), (segunda.Nuevas, segunda.Duplicadas));
        Assert.Equal(1, db.FacturasProveedor.Count(f => f.Numero == "FEZ9"));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => conciliacion.CargarArchivosAsync([], 99));
    }

    [Fact]
    public async Task SoloEntraLoDesdeLaFechaDeInicio()
    {
        // 2026-12-07: el módulo solo toma noviembre y diciembre (FechaInicio = 1 de noviembre por defecto).
        var (db, s) = Crear();
        var vieja = Rpj(3900, 250_000m, 76000);
        vieja.Fecha = new DateOnly(2026, 10, 20);
        db.RemisionesProveedorWorldOffice.Add(vieja);
        var xmlViejo = Xml(12, "FE-OCT", 250_000m);
        xmlViejo.FechaEmision = new DateOnly(2026, 10, 21);
        db.FacturasProveedor.Add(xmlViejo);
        db.SaveChanges();

        var bandeja = await s.ObtenerBandejaAsync(new DateOnly(2026, 9, 1), Hoy, Camilo);
        Assert.DoesNotContain(bandeja.Facturas, f => f.Numero == "FE-OCT");
        Assert.DoesNotContain(bandeja.RemisionesSinFactura, r => r.Numero == 3900);
        Assert.Contains(bandeja.Facturas, f => f.Numero == "FE1");

        // Moviendo la fecha de inicio a octubre, entran.
        db.ConfiguracionFacturasProveedor.Single().FechaInicio = new DateOnly(2026, 10, 1);
        db.SaveChanges();
        bandeja = await s.ObtenerBandejaAsync(new DateOnly(2026, 9, 1), Hoy, Camilo);
        Assert.Contains(bandeja.Facturas, f => f.Numero == "FE-OCT" && f.Estado == EstadoFacturaAutomatica.Lista);
    }

    [Fact]
    public async Task ElAdministradorVeLaBandejaYSusParametrosSinOtrosPermisos()
    {
        // 2026-12-07 producción: el admin no tenía Conciliación ni Contabiliza y no podía entrar a los parámetros.
        var (db, s) = Crear();
        db.Usuarios.Add(new Usuario { Id = 5, Nombre = "Administrador", Email = "admin@x.com", PasswordHash = "x" });
        db.UsuarioRoles.Add(new UsuarioRol { UsuarioId = 5, RolId = AppDbContext.RolAdminId });
        if (!db.Roles.Any(r => r.Id == AppDbContext.RolAdminId))
            db.Roles.Add(new Rol { Id = AppDbContext.RolAdminId, Nombre = "Admin", Activo = true });
        db.SaveChanges();

        Assert.NotNull(await s.ObtenerBandejaAsync(Hoy.AddDays(-30), Hoy, 5));
        Assert.Equal(1000m, (await s.ObtenerConfiguracionAsync(5)).ToleranciaPesos);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => s.AprobarAsync(new CrearFacturasCompraDto([new AprobacionFacturaProveedorDto(10)]), 5));
    }

    [Fact]
    public async Task ElConciliadorNoVeLaBandeja()
    {
        // 2026-12-07: el rol Conciliador es solo para Conciliación (Ana tiene solo ese rol).
        var (_, s) = Crear();
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => s.ObtenerBandejaAsync(Hoy.AddDays(-30), Hoy, Ana));
    }

    [Fact]
    public async Task SinPermisoOApagado_NoSeAprueba()
    {
        var (_, s) = Crear();
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => s.AprobarAsync(new CrearFacturasCompraDto([new AprobacionFacturaProveedorDto(10)]), Ana));

        var (_, apagado) = Crear(encendida: false);
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => apagado.AprobarAsync(new CrearFacturasCompraDto([new AprobacionFacturaProveedorDto(10)]), Camilo));
        Assert.Contains("apagada", ex.Message);
        Assert.Equal(0, (await apagado.ListarPendientesCreacionAsync()).EnCola);
    }

    [Fact]
    public async Task UsuarioSinUsuarioWO_NoPuedeAprobar()
    {
        var (db, s) = Crear();
        var camilo = db.Usuarios.Single(u => u.Id == Camilo);
        camilo.IdTerceroWO = null;
        db.SaveChanges();
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => s.AprobarAsync(new CrearFacturasCompraDto([new AprobacionFacturaProveedorDto(10)]), Camilo));
        Assert.Contains("Persona en WO", ex.Message);
    }

    [Fact]
    public async Task RevisarSinConfirmar_SeRechaza_YConfirmadaConRetencionFijada_SeAprueba()
    {
        var (_, s) = Crear();
        // FE2: 1.000.000 sin historial del proveedor → retención calculada al 2,5 % pero "Revisar".
        Assert.Equal(EstadoFacturaAutomatica.RevisarRetenciones, (await EnBandeja(s, 11)).Estado);

        var sinConfirmar = await s.AprobarAsync(new CrearFacturasCompraDto([new AprobacionFacturaProveedorDto(11)]), Camilo);
        Assert.Equal(0, sinConfirmar.Aprobadas);
        Assert.Contains("Revisar", Assert.Single(sinConfirmar.Rechazadas));

        var confirmada = await s.AprobarAsync(new CrearFacturasCompraDto([new AprobacionFacturaProveedorDto(11, Revisada: true, ReteFuente: 0m)]), Camilo);
        Assert.Equal(1, confirmada.Aprobadas);
        var p = Assert.Single((await s.ListarPendientesCreacionAsync()).Pendientes).Datos.Propuesta;
        Assert.Equal(0m, p.ReteFuente);
        Assert.Equal(1_190_000m, p.NetoAPagar);
        Assert.DoesNotContain(p.Asiento, l => l.Tipo == TipoLineaAsiento.ReteFuente);
        Assert.Equal(p.Asiento.Sum(l => l.Debito), p.Asiento.Sum(l => l.Credito));
    }

    [Fact]
    public async Task DobleAprobacion_SeRechazaLaSegunda()
    {
        var (_, s) = Crear();
        await s.AprobarAsync(new CrearFacturasCompraDto([new AprobacionFacturaProveedorDto(10)]), Camilo);
        var otra = await s.AprobarAsync(new CrearFacturasCompraDto([new AprobacionFacturaProveedorDto(10)]), Camilo);
        Assert.Equal(0, otra.Aprobadas);
        Assert.Contains("ya fue aprobada", Assert.Single(otra.Rechazadas));
        Assert.Single((await s.ListarPendientesCreacionAsync()).Pendientes);
    }

    [Fact]
    public async Task Creada_SeVeConSuNumero_YConError_SeDescartaYVuelveALaBandeja()
    {
        var (_, s) = Crear();
        await s.AprobarAsync(new CrearFacturasCompraDto([new AprobacionFacturaProveedorDto(10), new AprobacionFacturaProveedorDto(11, Revisada: true)]), Camilo);
        var cola = (await s.ListarPendientesCreacionAsync()).Pendientes;
        var fe1 = cola.Single(c => c.Datos.NumeroFactura == "FE1").CreacionId;
        var fe2 = cola.Single(c => c.Datos.NumeroFactura == "FE2").CreacionId;

        await s.ConfirmarCreadaAsync(fe1, new FacturaCompraCreadaDto("FCJ-2", 1m, 130550));
        await s.ReportarErrorCreacionAsync(fe2, "La RPJ 4002 ya fue facturada en World Office.");

        var creada = await EnBandeja(s, 10);
        Assert.Equal(EstadoFacturaAutomatica.CreadaEnWO, creada.Estado);
        Assert.Equal("FCJ-2 1", creada.DocumentoWO);
        var conError = await EnBandeja(s, 11);
        Assert.Equal(EstadoFacturaAutomatica.ErrorCreacion, conError.Estado);
        Assert.Contains("ya fue facturada", conError.MensajeError);
        Assert.Empty((await s.ListarPendientesCreacionAsync()).Pendientes);

        await Assert.ThrowsAsync<InvalidOperationException>(() => s.DescartarCreacionAsync(fe1, Camilo)); // la creada no se descarta
        await s.DescartarCreacionAsync(fe2, Camilo);
        Assert.Equal(EstadoFacturaAutomatica.RevisarRetenciones, (await EnBandeja(s, 11)).Estado);
    }

    [Fact]
    public void AjustarRetenciones_RehaceLasLineasYElNeto()
    {
        var p = new FcjPropuesta(1_000_000m, 190_000m, 25_000m, 0.025m, "23654001", "x", 0m, 0m, "y", false, "220501", 1_165_000m, false, [],
        [
            new LineaAsiento("14350203", "Inventario", 1_000_000m, 0m, TipoLineaAsiento.Inventario),
            new LineaAsiento("24080201", "IVA", 190_000m, 0m, TipoLineaAsiento.Iva, 1_000_000m, 0.19m),
            new LineaAsiento("23654001", "Rete", 0m, 25_000m, TipoLineaAsiento.ReteFuente, 1_000_000m, 0.025m),
            new LineaAsiento("220501", "Proveedores", 0m, 1_165_000m, TipoLineaAsiento.Proveedores),
        ], "COMPRA REMISIONADA FE2");

        var a = MotorFacturasProveedor.AjustarRetenciones(p, 40_000m, 11_040m);

        Assert.Equal(1_138_960m, a.NetoAPagar);
        Assert.Contains(a.Asiento, l => l.Tipo == TipoLineaAsiento.ReteFuente && l.Credito == 40_000m && l.Porcentaje == 0.04m);
        Assert.Contains(a.Asiento, l => l.Tipo == TipoLineaAsiento.ReteIca && l.Credito == 11_040m && l.Porcentaje == 0.01104m);
        Assert.Equal(a.Asiento.Sum(l => l.Debito), a.Asiento.Sum(l => l.Credito));
        Assert.Throws<ArgumentException>(() => MotorFacturasProveedor.AjustarRetenciones(p, -1m, null));
    }
}
