using Jimaco.Aprobaciones.Modelo;
using Jimaco.Aprobaciones.Modelo.Entidades;
using Jimaco.Aprobaciones.Negocio.DTOs;
using Jimaco.Aprobaciones.Negocio.Interfaces;
using Jimaco.Aprobaciones.Negocio.Servicios;
using Microsoft.EntityFrameworkCore;
using Moq;
using Xunit;

namespace Jimaco.Aprobaciones.TestUnitarios;

/// <summary>Cajas menores de efectivo (2026-11-27).</summary>
public class CajaServiceTests
{
    private const int Admin = 901, Girador = 902, Otro = 903, GiradorFerrealiados = 904;
    private const int CajaJimaco = 1, CajaFerrealiados = 2;

    private sealed class Reloj : TimeProvider
    {
        public DateTimeOffset Ahora { get; set; } = new(2026, 11, 27, 15, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Ahora;
    }

    private sealed class Contexto(AppDbContext db, Reloj reloj, Mock<INotificacionService> avisos)
    {
        public AppDbContext Db { get; } = db;
        public Reloj Reloj { get; } = reloj;
        public Mock<INotificacionService> Avisos { get; } = avisos;
        public Mock<IAlmacenamientoArchivos> Archivos { get; } = CrearAlmacenamiento();
        public CajaService Servicio => new(Db, Reloj, Avisos.Object, Archivos.Object);

        private static Mock<IAlmacenamientoArchivos> CrearAlmacenamiento()
        {
            var mock = new Mock<IAlmacenamientoArchivos>();
            mock.Setup(a => a.GuardarAsync(It.IsAny<string>(), It.IsAny<Stream>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((string nombre, Stream _, CancellationToken _) => "cajas/" + nombre);
            mock.Setup(a => a.AbrirAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(() => new MemoryStream([1, 2, 3]));
            return mock;
        }
    }

    private static Contexto Crear()
    {
        var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        db.Database.EnsureCreated(); // siembra las dos cajas (HasData)
        foreach (var (id, nombre) in new[] { (Admin, "Gerente General"), (Girador, "Asistente Gerencia"), (Otro, "Vendedora"), (GiradorFerrealiados, "Asistente Ferrealiados") })
            db.Usuarios.Add(new Usuario { Id = id, Nombre = nombre, Email = $"u{id}@x.com", PasswordHash = "x" });
        db.Roles.AddRange(
            new Rol { Id = 901, Nombre = "Administrador de caja", PuedeAdministrarCajaJimaco = true, PuedeAdministrarCajaFerrealiados = true },
            new Rol { Id = 902, Nombre = "Girador", PuedeGirarCajaJimaco = true },
            new Rol { Id = 903, Nombre = "Vendedora" },
            new Rol { Id = 904, Nombre = "Girador Ferrealiados", PuedeGirarCajaFerrealiados = true });
        db.UsuarioRoles.AddRange(
            new UsuarioRol { UsuarioId = Admin, RolId = 901 }, new UsuarioRol { UsuarioId = Girador, RolId = 902 },
            new UsuarioRol { UsuarioId = Otro, RolId = 903 }, new UsuarioRol { UsuarioId = GiradorFerrealiados, RolId = 904 });
        db.ConceptosCaja.AddRange(new ConceptoCaja { Id = 1, CajaId = CajaJimaco, Nombre = "TRANSPORTE" }, new ConceptoCaja { Id = 2, CajaId = CajaFerrealiados, Nombre = "PAGO OC" });
        db.BeneficiariosCaja.Add(new BeneficiarioCaja { Id = 1, Nombre = "PEDRO LOGISTICA", Cedula = "1010", CreadoPorUsuarioId = Admin });
        // "Exigir giro" encendido una hora antes del reloj de las pruebas en las dos cajas.
        foreach (var caja in db.Cajas) caja.ExigirGiroDesde = new DateTime(2026, 11, 27, 14, 0, 0);
        db.SaveChanges();
        return new Contexto(db, new Reloj(), new Mock<INotificacionService>());
    }

    /// <summary>
    /// Flujo "OC Contado hasta $300.000" cuyo paso 2 lo atiende el rol que gira la caja de la empresa, y una
    /// OC que llegó ahí a la hora <paramref name="llegada"/> (por defecto, después de encender "Exigir giro").
    /// </summary>
    private static (PasoFlujo PasoAsistente, InstanciaDocumento Oc) CrearOc(AppDbContext db, decimal valor, Empresa empresa = Empresa.Jimaco,
        string numero = "20100", DateTime? llegada = null, decimal? valorMaximo = 300_000, int? rolPaso = null)
    {
        var tipo = db.TiposDocumento.FirstOrDefault(t => t.Empresa == empresa && t.PrefijoWorldOffice == "OC")
                   ?? db.TiposDocumento.Add(new TipoDocumento { Nombre = $"Orden de Compra {empresa}", PrefijoWorldOffice = "OC", Empresa = empresa }).Entity;
        var flujo = new DefinicionFlujo { Nombre = "OC Contado hasta $300.000", TipoDocumento = tipo, Activo = true, FormaDePagoRequerida = "Contado", ValorMaximo = valorMaximo };
        var comercial = new PasoFlujo { Nombre = "Aprobacion comercial", Orden = 1, DefinicionFlujo = flujo };
        var asistente = new PasoFlujo { Nombre = "Entrega Asistente Gerencia", Orden = 2, DefinicionFlujo = flujo };
        var transporte = new PasoFlujo { Nombre = "Recogida Transporte", Orden = 3, DefinicionFlujo = flujo };
        asistente.PasoFlujoRoles.Add(new PasoFlujoRol { RolId = rolPaso ?? (empresa == Empresa.Ferrealiados ? 904 : 902) });
        flujo.Pasos = [comercial, asistente, transporte];
        var oc = new InstanciaDocumento
        {
            TipoDocumento = tipo, DefinicionFlujo = flujo, PasoActual = asistente, Empresa = empresa,
            NumeroReferencia = numero, Proveedor = "FERRETERIA X", Valor = valor, CreadoPorUsuarioId = Admin
        };
        db.InstanciasDocumento.Add(oc);
        db.SaveChanges();
        db.HistorialAcciones.Add(new HistorialAccion { InstanciaDocumentoId = oc.Id, PasoFlujoId = comercial.Id, UsuarioId = Admin,
            Accion = TipoAccion.Aprobado, Fecha = llegada ?? new DateTime(2026, 11, 27, 14, 30, 0) });
        db.SaveChanges();
        return (asistente, oc);
    }

    private static async Task Recargar(Contexto c, decimal valor, int caja = CajaJimaco) =>
        await c.Servicio.RegistrarRecargaAsync(caja, new RegistrarRecargaDto(valor, "Fondo inicial"), Admin);

    // ---------------- Permisos ----------------

    [Fact]
    public async Task CadaUsuarioVeSoloLasCajasDondeTieneRol()
    {
        var c = Crear();

        Assert.Equal(2, (await c.Servicio.ListarAsync(Admin)).Count);
        var delGirador = Assert.Single(await c.Servicio.ListarAsync(Girador));
        Assert.Equal(Empresa.Jimaco, delGirador.Empresa);
        Assert.False(delGirador.EsAdministrador);
        Assert.True(delGirador.EsGirador);
        Assert.Empty(await c.Servicio.ListarAsync(Otro));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => c.Servicio.ObtenerAsync(CajaFerrealiados, Girador));
    }

    [Fact]
    public async Task ElGiradorCreaConceptosPeroNoRecargaNiLosCambiaNiCambiaElTope()
    {
        var c = Crear();

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => c.Servicio.RegistrarRecargaAsync(CajaJimaco, new(100_000, null), Girador));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => c.Servicio.ActualizarAsync(CajaJimaco, new(3_000_000, 0), Girador));

        // Crear sí (lo necesita al girar); renombrar o desactivar no.
        var nuevo = await c.Servicio.CrearConceptoAsync(CajaJimaco, new("papelería  oficina"), Girador);
        Assert.Equal("PAPELERÍA OFICINA", nuevo.Nombre);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => c.Servicio.ActualizarConceptoAsync(CajaJimaco, nuevo.Id, new("OTRO", false), Girador));
        // Solo en la caja de su empresa.
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => c.Servicio.CrearConceptoAsync(CajaFerrealiados, new("ASEO"), Girador));
    }

    // ---------------- Saldo ----------------

    [Fact]
    public async Task Recarga_SubeElSaldoYMuestraCuantoFaltaParaElTope()
    {
        var c = Crear();

        await Recargar(c, 1_500_000);

        var caja = await c.Servicio.ObtenerAsync(CajaJimaco, Girador);
        Assert.Equal(1_500_000, caja.SaldoActual);
        Assert.Equal(500_000, caja.FaltaParaTope);
    }

    [Fact]
    public async Task NoSePuedeGirarMasDelEfectivoQueHay()
    {
        var c = Crear();
        await Recargar(c, 100_000);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            c.Servicio.CrearGiroAsync(CajaJimaco, new CrearGiroCajaDto(1, 1, 150_000, null, null), Girador));

        Assert.Contains("No hay suficiente efectivo", ex.Message);
        Assert.Equal(100_000, (await c.Servicio.ObtenerAsync(CajaJimaco, Admin)).SaldoActual);
    }

    [Fact]
    public async Task CicloCompleto_GiroLegalizacionConVuelta()
    {
        var c = Crear();
        await Recargar(c, 1_000_000);

        var giro = await c.Servicio.CrearGiroAsync(CajaJimaco, new CrearGiroCajaDto(1, 1, 200_000, "Domicilios", null), Girador);
        Assert.Equal(1, giro.Numero);
        Assert.Equal(EstadoGiroCaja.Abierto, giro.Estado);
        var caja = await c.Servicio.ObtenerAsync(CajaJimaco, Admin);
        Assert.Equal(800_000, caja.SaldoActual);
        Assert.Equal(1, caja.GirosAbiertos);
        Assert.Equal(200_000, caja.ValorGirosAbiertos);

        // Legalización cuadrada (2026-12-03): utilizado + vueltas = girado, en el mismo paso.
        giro = await c.Servicio.LegalizarGiroAsync(CajaJimaco, giro.Id, new(170_000, "Facturas", 30_000), Girador);
        Assert.Equal(EstadoGiroCaja.Cerrado, giro.Estado);
        Assert.Equal(170_000, giro.ValorLegalizado);
        Assert.Equal(30_000, giro.ValorVueltasRecibidas);
        Assert.Equal(0, giro.VueltaPendiente);
        Assert.Contains(giro.Movimientos, m => m.Tipo == TipoMovimientoCaja.Vuelta && m.Valor == 30_000);

        caja = await c.Servicio.ObtenerAsync(CajaJimaco, Admin);
        Assert.Equal(830_000, caja.SaldoActual);
        Assert.Equal(0, caja.GirosAbiertos);
        Assert.Equal(0, caja.ValorVueltasPendientes);
        var historial = await c.Servicio.HistorialAsync(CajaJimaco, new FiltroHistorialCajaDto(), Admin);
        Assert.Equal(3, historial.Total); // recarga, giro, vuelta
        Assert.Equal(830_000, historial.Movimientos[0].SaldoDespues);
    }

    [Theory]
    [InlineData(120_000, 0, "no puede ser mayor que lo girado")]     // utilizó más de lo girado
    [InlineData(80_000, null, "Escribe las vueltas")]               // no dijo las vueltas
    [InlineData(80_000, 10_000, "No cuadra")]                       // faltan 10.000
    [InlineData(80_000, 30_000, "Sobran 10.000")]                   // sobran 10.000
    [InlineData(-1, 0, "no es válido")]
    public async Task Legalizacion_QueNoCuadra_NoDejaLegalizarNiMueveLaCaja(int utilizado, int? vueltas, string mensaje)
    {
        var c = Crear();
        await Recargar(c, 500_000);
        var giro = await c.Servicio.CrearGiroAsync(CajaJimaco, new CrearGiroCajaDto(1, 1, 100_000, null, null), Girador);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            c.Servicio.LegalizarGiroAsync(CajaJimaco, giro.Id, new(utilizado, null, vueltas), Girador));

        Assert.Contains(mensaje, ex.Message);
        giro = await c.Servicio.ObtenerGiroAsync(CajaJimaco, giro.Id, Girador);
        Assert.Equal(EstadoGiroCaja.Abierto, giro.Estado);
        Assert.Null(giro.ValorLegalizado);
        Assert.Equal(400_000, (await c.Servicio.ObtenerAsync(CajaJimaco, Admin)).SaldoActual);
    }

    [Fact]
    public async Task Legalizacion_SinVueltas_CierraSinMovimientoDeVuelta()
    {
        var c = Crear();
        await Recargar(c, 500_000);
        var giro = await c.Servicio.CrearGiroAsync(CajaJimaco, new CrearGiroCajaDto(1, 1, 100_000, null, null), Girador);

        giro = await c.Servicio.LegalizarGiroAsync(CajaJimaco, giro.Id, new(100_000, null, 0), Girador);

        Assert.Equal(EstadoGiroCaja.Cerrado, giro.Estado);
        Assert.Single(giro.Movimientos); // solo el giro
        Assert.Equal(400_000, (await c.Servicio.ObtenerAsync(CajaJimaco, Admin)).SaldoActual);
        // Ya legalizado: no se legaliza dos veces.
        await Assert.ThrowsAsync<InvalidOperationException>(() => c.Servicio.LegalizarGiroAsync(CajaJimaco, giro.Id, new(100_000, null, 0), Girador));
    }

    [Fact]
    public async Task GiroConOc_LaVueltaPendienteSeSigueRecibiendoEnPartes()
    {
        var c = Crear();
        await Recargar(c, 1_000_000);
        var (_, oc) = CrearOc(c.Db, 170_000);
        var giro = await c.Servicio.CrearGiroAsync(CajaJimaco, new CrearGiroCajaDto(1, 1, 200_000, null, [oc.Id]), Girador);
        Assert.Equal(30_000, giro.VueltaPendiente);

        giro = await c.Servicio.RecibirVueltaAsync(CajaJimaco, giro.Id, new(10_000, null), Girador);
        Assert.Equal(EstadoGiroCaja.VueltaPendiente, giro.Estado);
        await Assert.ThrowsAsync<InvalidOperationException>(() => c.Servicio.RecibirVueltaAsync(CajaJimaco, giro.Id, new(25_000, null), Girador));
        giro = await c.Servicio.RecibirVueltaAsync(CajaJimaco, giro.Id, new(20_000, null), Girador);

        Assert.Equal(EstadoGiroCaja.Cerrado, giro.Estado);
        Assert.Equal(830_000, (await c.Servicio.ObtenerAsync(CajaJimaco, Admin)).SaldoActual);
    }

    // ---------------- Giro de OC: lo pagado de verdad (2026-12-03) ----------------

    [Fact]
    public async Task GiroConOc_CobraronMas_SeLegalizaConLoPagadoYLaNotaYQuedaCerrado()
    {
        // El caso real del giro #7: OC por 86.369 + 187.000, giro de 300.000, devolvieron 24.500 (cobraron 2.131 más).
        var c = Crear();
        await Recargar(c, 1_000_000);
        var (_, oc1) = CrearOc(c.Db, 86_369, numero: "20347");
        var (_, oc2) = CrearOc(c.Db, 187_000, numero: "20350");
        var giro = await c.Servicio.CrearGiroAsync(CajaJimaco, new CrearGiroCajaDto(1, 1, 300_000, null, [oc1.Id, oc2.Id]), Girador);
        giro = await c.Servicio.RecibirVueltaAsync(CajaJimaco, giro.Id, new(24_500, null), Girador);
        Assert.Equal(2_131, giro.VueltaPendiente);

        var pagos = new[] { new PagoOrdenCompraGiroDto(oc1.Id, 88_500), new PagoOrdenCompraGiroDto(oc2.Id, 187_000) };
        // Con diferencia y sin nota no deja.
        var sinNota = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            c.Servicio.LegalizarGiroAsync(CajaJimaco, giro.Id, new(0, " ", 0, pagos), Girador));
        Assert.Contains("OC 20347", sinNota.Message);

        giro = await c.Servicio.LegalizarGiroAsync(CajaJimaco, giro.Id, new(0, "El proveedor cobró el flete", 0, pagos), Girador);

        Assert.Equal(EstadoGiroCaja.Cerrado, giro.Estado);
        Assert.Equal(275_500, giro.ValorLegalizado);
        Assert.Equal(0, giro.VueltaPendiente);
        Assert.Equal("Pago de OC 20347, OC 20350. El proveedor cobró el flete", giro.NotaLegalizacion);
        Assert.Equal(88_500, giro.OrdenesCompra.Single(o => o.NumeroReferencia == "20347").ValorPagado);
        Assert.Equal(86_369, giro.OrdenesCompra.Single(o => o.NumeroReferencia == "20347").Valor);
        Assert.Equal(187_000, giro.OrdenesCompra.Single(o => o.NumeroReferencia == "20350").ValorPagado);
        Assert.Equal(724_500, (await c.Servicio.ObtenerAsync(CajaJimaco, Admin)).SaldoActual);
        Assert.Null(c.Db.GirosCajaOrdenesCompra.Single(o => o.InstanciaDocumentoId == oc2.Id).ValorPagado);
    }

    [Fact]
    public async Task GiroConOc_CobraronMenos_LasVueltasDeMasEntranAlLegalizar_ElAdministradorTambienPuede()
    {
        var c = Crear();
        await Recargar(c, 1_000_000);
        var (_, oc) = CrearOc(c.Db, 170_000);
        var giro = await c.Servicio.CrearGiroAsync(CajaJimaco, new CrearGiroCajaDto(1, 1, 200_000, null, [oc.Id]), Girador);

        giro = await c.Servicio.LegalizarGiroAsync(CajaJimaco, giro.Id,
            new(0, "Descuento del proveedor", 40_000, [new PagoOrdenCompraGiroDto(oc.Id, 160_000)]), Admin);

        Assert.Equal(EstadoGiroCaja.Cerrado, giro.Estado);
        Assert.Equal(160_000, giro.ValorLegalizado);
        Assert.Equal(40_000, giro.ValorVueltasRecibidas);
        Assert.Equal(840_000, (await c.Servicio.ObtenerAsync(CajaJimaco, Admin)).SaldoActual);
    }

    [Fact]
    public async Task GiroConOc_ValeNoUsado_PagadoCero_DevuelveTodoConMotivo()
    {
        // 2026-12-07: se giraron 300.000 para dos OC (170.000 + 80.000); la de 80.000 no se compró (el vale no se usó).
        var c = Crear();
        await Recargar(c, 1_000_000);
        var (_, oc1) = CrearOc(c.Db, 170_000);
        var (_, oc2) = CrearOc(c.Db, 80_000);
        var giro = await c.Servicio.CrearGiroAsync(CajaJimaco, new CrearGiroCajaDto(1, 1, 300_000, null, [oc1.Id, oc2.Id]), Girador);
        var pagos = new[] { new PagoOrdenCompraGiroDto(oc1.Id, 170_000), new PagoOrdenCompraGiroDto(oc2.Id, 0) };

        // Sin motivo no deja (0 es distinto del valor de la OC); negativo nunca.
        await Assert.ThrowsAsync<InvalidOperationException>(() => c.Servicio.LegalizarGiroAsync(CajaJimaco, giro.Id, new(0, null, 130_000, pagos), Girador));
        await Assert.ThrowsAsync<InvalidOperationException>(() => c.Servicio.LegalizarGiroAsync(CajaJimaco, giro.Id,
            new(0, "x", 130_000, [new PagoOrdenCompraGiroDto(oc1.Id, 170_000), new PagoOrdenCompraGiroDto(oc2.Id, -1)]), Girador));

        giro = await c.Servicio.LegalizarGiroAsync(CajaJimaco, giro.Id, new(0, "El proveedor no tenía la mercancía", 130_000, pagos), Girador);

        Assert.Equal(EstadoGiroCaja.Cerrado, giro.Estado);
        Assert.Equal(170_000, giro.ValorLegalizado);
        Assert.Equal(130_000, giro.ValorVueltasRecibidas);
        Assert.Equal(0, giro.OrdenesCompra.Single(o => o.InstanciaDocumentoId == oc2.Id).ValorPagado);
        Assert.Equal(830_000, (await c.Servicio.ObtenerAsync(CajaJimaco, Admin)).SaldoActual);

        // Todas en cero: se devuelve todo lo girado.
        var (_, oc3) = CrearOc(c.Db, 50_000);
        var otro = await c.Servicio.CrearGiroAsync(CajaJimaco, new CrearGiroCajaDto(1, 1, 60_000, null, [oc3.Id]), Girador);
        otro = await c.Servicio.LegalizarGiroAsync(CajaJimaco, otro.Id, new(0, "No se usó", 60_000, [new PagoOrdenCompraGiroDto(oc3.Id, 0)]), Girador);
        Assert.Equal((EstadoGiroCaja.Cerrado, 0m), (otro.Estado, otro.ValorLegalizado));
    }

    // ---------------- OC liberada: la plata no se usó y se paga en otro giro (2026-12-18) ----------------

    [Fact]
    public async Task OcConPagadoCero_QuedaLibre_YSePagaEnOtroGiro()
    {
        var c = Crear();
        await Recargar(c, 1_000_000);
        var (_, oc1) = CrearOc(c.Db, 170_000, numero: "20101");
        var (_, oc2) = CrearOc(c.Db, 80_000, numero: "20102");
        var giro = await c.Servicio.CrearGiroAsync(CajaJimaco, new CrearGiroCajaDto(1, 1, 300_000, null, [oc1.Id, oc2.Id]), Girador);
        Assert.Empty(await c.Servicio.OrdenesCompraPendientesAsync(CajaJimaco, Girador));

        giro = await c.Servicio.LegalizarGiroAsync(CajaJimaco, giro.Id, new(0, "El proveedor no tenía la mercancía", 130_000,
            [new PagoOrdenCompraGiroDto(oc1.Id, 170_000), new PagoOrdenCompraGiroDto(oc2.Id, 0)]), Girador);

        var liberada = giro.OrdenesCompra.Single(o => o.InstanciaDocumentoId == oc2.Id);
        Assert.True(liberada.Liberada);
        Assert.Equal("Asistente Gerencia", liberada.LiberadaPor);
        Assert.Equal("El proveedor no tenía la mercancía", liberada.MotivoLiberacion);
        Assert.False(giro.OrdenesCompra.Single(o => o.InstanciaDocumentoId == oc1.Id).Liberada);
        // Vuelve a esperar giro (la otra no) y se avisa a los administradores.
        Assert.Equal([oc2.Id], (await c.Servicio.OrdenesCompraPendientesAsync(CajaJimaco, Girador)).Select(o => o.InstanciaDocumentoId));
        Assert.Contains(c.Avisos.Invocations, i => i.Arguments.OfType<string>().Any(a => a.Contains("queda libre para otro giro")));

        var nuevo = await c.Servicio.CrearGiroAsync(CajaJimaco, new CrearGiroCajaDto(1, 1, 80_000, null, [oc2.Id]), Girador);
        Assert.Equal(EstadoGiroCaja.Cerrado, nuevo.Estado);
        Assert.Empty(await c.Servicio.OrdenesCompraPendientesAsync(CajaJimaco, Girador));
        var viejo = await c.Servicio.ObtenerGiroAsync(CajaJimaco, giro.Id, Admin);
        Assert.Equal(nuevo.Numero, viejo.OrdenesCompra.Single(o => o.InstanciaDocumentoId == oc2.Id).PagadaEnGiroNumero);
        // Con el giro nuevo ya no se puede volver a girar.
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            c.Servicio.CrearGiroAsync(CajaJimaco, new CrearGiroCajaDto(1, 1, 80_000, null, [oc2.Id]), Girador));
    }

    [Fact]
    public async Task GiroCerradoExacto_ElAdministradorMarcaLaOcComoNoUsada()
    {
        var c = Crear();
        await Recargar(c, 1_000_000);
        var (_, oc1) = CrearOc(c.Db, 170_000, numero: "20101");
        var (_, oc2) = CrearOc(c.Db, 30_000, numero: "20102");
        // Girado por el valor exacto: se cierra solo, nunca pasa por "Legalizar con lo pagado".
        var giro = await c.Servicio.CrearGiroAsync(CajaJimaco, new CrearGiroCajaDto(1, 1, 200_000, null, [oc1.Id, oc2.Id]), Girador);
        Assert.Equal(EstadoGiroCaja.Cerrado, giro.Estado);
        Assert.Equal(800_000, (await c.Servicio.ObtenerAsync(CajaJimaco, Admin)).SaldoActual);

        // Solo el administrador (el girador no ve el botón ni puede).
        Assert.All(giro.OrdenesCompra, o => Assert.False(o.PuedeMarcarNoUsada));
        Assert.All((await c.Servicio.ObtenerGiroAsync(CajaJimaco, giro.Id, Admin)).OrdenesCompra, o => Assert.True(o.PuedeMarcarNoUsada));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            c.Servicio.MarcarOcNoUsadaAsync(CajaJimaco, giro.Id, oc2.Id, new AnularDto("No se compró"), Girador));
        // Motivo obligatorio.
        await Assert.ThrowsAnyAsync<Exception>(() => c.Servicio.MarcarOcNoUsadaAsync(CajaJimaco, giro.Id, oc2.Id, new AnularDto(" "), Admin));

        giro = await c.Servicio.MarcarOcNoUsadaAsync(CajaJimaco, giro.Id, oc2.Id, new AnularDto("No se compró, devolvió la plata"), Admin);

        Assert.Equal(EstadoGiroCaja.Cerrado, giro.Estado);
        Assert.Equal(170_000, giro.ValorLegalizado);
        Assert.Equal(30_000, giro.ValorVueltasRecibidas);
        var o2 = giro.OrdenesCompra.Single(o => o.InstanciaDocumentoId == oc2.Id);
        Assert.True(o2.Liberada);
        Assert.Equal(0, o2.ValorPagado);
        Assert.False(o2.PuedeMarcarNoUsada);
        Assert.Equal("Gerente General", o2.LiberadaPor);
        Assert.Contains(giro.Movimientos, m => m.Tipo == TipoMovimientoCaja.Vuelta && m.Valor == 30_000 && m.Nota!.Contains("OC 20102 no se usó"));
        Assert.Equal(830_000, (await c.Servicio.ObtenerAsync(CajaJimaco, Admin)).SaldoActual);
        Assert.Equal([oc2.Id], (await c.Servicio.OrdenesCompraPendientesAsync(CajaJimaco, Girador)).Select(o => o.InstanciaDocumentoId));
        // Dos veces no.
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            c.Servicio.MarcarOcNoUsadaAsync(CajaJimaco, giro.Id, oc2.Id, new AnularDto("otra vez"), Admin));

        // Se paga en otro giro; anular el giro viejo después no toca el nuevo y deja la caja cuadrada.
        await c.Servicio.CrearGiroAsync(CajaJimaco, new CrearGiroCajaDto(1, 1, 30_000, null, [oc2.Id]), Girador);
        Assert.Equal(800_000, (await c.Servicio.ObtenerAsync(CajaJimaco, Admin)).SaldoActual);
        await c.Servicio.AnularGiroAsync(CajaJimaco, giro.Id, new AnularDto("Prueba"), Admin);
        Assert.Equal(970_000, (await c.Servicio.ObtenerAsync(CajaJimaco, Admin)).SaldoActual);
        Assert.Equal([oc1.Id], (await c.Servicio.OrdenesCompraPendientesAsync(CajaJimaco, Girador)).Select(o => o.InstanciaDocumentoId));
    }

    [Fact]
    public async Task MarcarNoUsada_NoAplicaConVueltaPendienteNiConOcAprobada()
    {
        var c = Crear();
        await Recargar(c, 1_000_000);
        var (_, oc) = CrearOc(c.Db, 170_000);
        var giro = await c.Servicio.CrearGiroAsync(CajaJimaco, new CrearGiroCajaDto(1, 1, 200_000, null, [oc.Id]), Girador);
        Assert.Equal(EstadoGiroCaja.VueltaPendiente, giro.Estado);
        var e = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            c.Servicio.MarcarOcNoUsadaAsync(CajaJimaco, giro.Id, oc.Id, new AnularDto("x"), Admin));
        Assert.Contains("Legalizar con lo pagado", e.Message);

        var (paso, oc2) = CrearOc(c.Db, 50_000, numero: "20200");
        var g2 = await c.Servicio.CrearGiroAsync(CajaJimaco, new CrearGiroCajaDto(1, 1, 50_000, null, [oc2.Id]), Girador);
        // La OC ya salió del paso de la asistente (se aprobó con este giro).
        var entidad = c.Db.InstanciasDocumento.Single(i => i.Id == oc2.Id);
        entidad.PasoActualId = c.Db.PasosFlujo.Single(p => p.DefinicionFlujoId == paso.DefinicionFlujoId && p.Orden == 3).Id;
        c.Db.SaveChanges();
        Assert.False((await c.Servicio.ObtenerGiroAsync(CajaJimaco, g2.Id, Admin)).OrdenesCompra.Single().PuedeMarcarNoUsada);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            c.Servicio.MarcarOcNoUsadaAsync(CajaJimaco, g2.Id, oc2.Id, new AnularDto("x"), Admin));
    }

    [Fact]
    public async Task GiroConOc_SinDiferencia_NoPideNota_YSiNoCuadraNoDeja()
    {
        var c = Crear();
        await Recargar(c, 1_000_000);
        var (_, oc) = CrearOc(c.Db, 170_000);
        var giro = await c.Servicio.CrearGiroAsync(CajaJimaco, new CrearGiroCajaDto(1, 1, 200_000, null, [oc.Id]), Girador);
        var igual = new[] { new PagoOrdenCompraGiroDto(oc.Id, 170_000) };

        var noCuadra = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            c.Servicio.LegalizarGiroAsync(CajaJimaco, giro.Id, new(0, null, 20_000, igual), Girador));
        Assert.Contains("Faltan 10.000", noCuadra.Message);
        // Sin los pagos de las OC no deja.
        await Assert.ThrowsAsync<InvalidOperationException>(() => c.Servicio.LegalizarGiroAsync(CajaJimaco, giro.Id, new(170_000, null, 30_000), Girador));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            c.Servicio.LegalizarGiroAsync(CajaJimaco, giro.Id, new(0, null, 30_000, [new PagoOrdenCompraGiroDto(oc.Id + 99, 170_000)]), Girador));

        giro = await c.Servicio.LegalizarGiroAsync(CajaJimaco, giro.Id, new(0, null, 30_000, igual), Girador);
        Assert.Equal(EstadoGiroCaja.Cerrado, giro.Estado);
        Assert.Equal(170_000, giro.OrdenesCompra.Single().ValorPagado);
        // Ya cerrado: no se vuelve a legalizar.
        await Assert.ThrowsAsync<InvalidOperationException>(() => c.Servicio.LegalizarGiroAsync(CajaJimaco, giro.Id, new(0, null, 0, igual), Girador));
    }

    [Fact]
    public async Task GiroConOc_OcConCentavos_PagarElValorAlPesoNoEsDiferencia()
    {
        // Producción: la OC 20350 vale 186.999,19 en WO. Pagar 187.000 no pide motivo.
        var c = Crear();
        await Recargar(c, 1_000_000);
        var (_, oc1) = CrearOc(c.Db, 86_369.62m, numero: "20347");
        var (_, oc2) = CrearOc(c.Db, 186_999.19m, numero: "20350");
        var giro = await c.Servicio.CrearGiroAsync(CajaJimaco, new CrearGiroCajaDto(1, 1, 300_000, null, [oc1.Id, oc2.Id]), Girador);
        giro = await c.Servicio.RecibirVueltaAsync(CajaJimaco, giro.Id, new(24_500, null), Girador);

        var alPeso = new[] { new PagoOrdenCompraGiroDto(oc1.Id, 86_370), new PagoOrdenCompraGiroDto(oc2.Id, 186_999) };
        // Al peso sin diferencia real: no pide nota, pero tiene que cuadrar (aquí faltan 2.131).
        var noCuadra = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            c.Servicio.LegalizarGiroAsync(CajaJimaco, giro.Id, new(0, null, 0, alPeso), Girador));
        Assert.Contains("Faltan 2.131", noCuadra.Message);
        // Lo pagado con centavos no se acepta.
        await Assert.ThrowsAsync<InvalidOperationException>(() => c.Servicio.LegalizarGiroAsync(CajaJimaco, giro.Id,
            new(0, "x", 0, [new PagoOrdenCompraGiroDto(oc1.Id, 86_369.62m), new PagoOrdenCompraGiroDto(oc2.Id, 186_999.19m)]), Girador));
        // Cobraron 2.131 más en la primera: con motivo cierra.
        giro = await c.Servicio.LegalizarGiroAsync(CajaJimaco, giro.Id,
            new(0, "Cobraron flete", 0, [new PagoOrdenCompraGiroDto(oc1.Id, 88_501), new PagoOrdenCompraGiroDto(oc2.Id, 186_999)]), Girador);
        Assert.Equal(EstadoGiroCaja.Cerrado, giro.Estado);
        Assert.Equal(275_500, giro.ValorLegalizado);
    }

    [Fact]
    public async Task GiroConOc_VueltaConCentavos_SeRecibeAlPesoYCierra()
    {
        // Producción, giro #6: OC 217.999,55 con giro de 250.000 → debe 32.000,45.
        var c = Crear();
        await Recargar(c, 1_000_000);
        var (_, oc) = CrearOc(c.Db, 217_999.55m, numero: "20321");
        var giro = await c.Servicio.CrearGiroAsync(CajaJimaco, new CrearGiroCajaDto(1, 1, 250_000, null, [oc.Id]), Girador);
        Assert.Equal(32_000.45m, giro.VueltaPendiente);
        await Assert.ThrowsAsync<InvalidOperationException>(() => c.Servicio.RecibirVueltaAsync(CajaJimaco, giro.Id, new(32_001, null), Girador));
        giro = await c.Servicio.RecibirVueltaAsync(CajaJimaco, giro.Id, new(32_000, null), Girador);
        Assert.Equal(EstadoGiroCaja.Cerrado, giro.Estado);
    }

    [Fact]
    public async Task GiroConOc_OcConCentavosQueAlPesoCubreElGiro_QuedaCerrado()
    {
        var c = Crear();
        await Recargar(c, 1_000_000);
        var (_, oc) = CrearOc(c.Db, 299_999.60m);
        var giro = await c.Servicio.CrearGiroAsync(CajaJimaco, new CrearGiroCajaDto(1, 1, 300_000, null, [oc.Id]), Girador);
        Assert.Equal(EstadoGiroCaja.Cerrado, giro.Estado);
    }

    [Fact]
    public async Task GiroConOc_OcConCentavos_RedondeoSinNota()
    {
        var c = Crear();
        await Recargar(c, 1_000_000);
        var (_, oc) = CrearOc(c.Db, 217_999.55m, numero: "20321");
        var giro = await c.Servicio.CrearGiroAsync(CajaJimaco, new CrearGiroCajaDto(1, 1, 250_000, null, [oc.Id]), Girador);
        giro = await c.Servicio.LegalizarGiroAsync(CajaJimaco, giro.Id, new(0, null, 32_000, [new PagoOrdenCompraGiroDto(oc.Id, 218_000)]), Girador);
        Assert.Equal(EstadoGiroCaja.Cerrado, giro.Estado);
        Assert.Equal(218_000, giro.ValorLegalizado);
        Assert.Equal("Pago de OC 20321", giro.NotaLegalizacion);
    }

    [Fact]
    public async Task AnularGiroLegalizadoConVueltas_ReversaTodoYDejaElSaldoComoAntes()
    {
        // 2026-12-03: el giro #12 de Jimaco se legalizó con valores mal; el administrador lo anula para registrarlo bien.
        var c = Crear();
        await Recargar(c, 500_000);
        var giro = await c.Servicio.CrearGiroAsync(CajaJimaco, new CrearGiroCajaDto(1, 1, 100_000, null, []), Girador);
        giro = await c.Servicio.LegalizarGiroAsync(CajaJimaco, giro.Id, new(70_000, null, 30_000), Girador);
        Assert.Equal(EstadoGiroCaja.Cerrado, giro.Estado);
        Assert.Equal(430_000, (await c.Servicio.ObtenerAsync(CajaJimaco, Admin)).SaldoActual);

        // Con motivo.
        await Assert.ThrowsAsync<InvalidOperationException>(() => c.Servicio.AnularGiroAsync(CajaJimaco, giro.Id, new(" "), Admin));

        giro = await c.Servicio.AnularGiroAsync(CajaJimaco, giro.Id, new("Valor utilizado mal ingresado"), Admin);
        Assert.Equal(EstadoGiroCaja.Anulado, giro.Estado);
        Assert.All(giro.Movimientos, m => Assert.True(m.Anulado));
        Assert.Equal(500_000, (await c.Servicio.ObtenerAsync(CajaJimaco, Admin)).SaldoActual);
    }

    [Fact]
    public async Task AnularGiroDeOcCerrado_SeLiberaLaOc()
    {
        var c = Crear();
        await Recargar(c, 1_000_000);
        var (_, oc) = CrearOc(c.Db, 164_393);
        var giro = await c.Servicio.CrearGiroAsync(CajaJimaco, new CrearGiroCajaDto(1, 1, 164_393, null, [oc.Id]), Girador);
        Assert.Equal(EstadoGiroCaja.Cerrado, giro.Estado);
        Assert.Empty(await c.Servicio.OrdenesCompraPendientesAsync(CajaJimaco, Girador));

        await c.Servicio.AnularGiroAsync(CajaJimaco, giro.Id, new("Valor mal ingresado"), Admin);
        Assert.Single(await c.Servicio.OrdenesCompraPendientesAsync(CajaJimaco, Girador));
        Assert.Equal(1_000_000, (await c.Servicio.ObtenerAsync(CajaJimaco, Admin)).SaldoActual);
        // (OC ya aprobada → no se anula: GiroConOcYaAprobada_NoSePuedeAnular.)
    }

    [Fact]
    public async Task Girador_AnulaSusGirosDentroDelPlazo_YAvisaAlAdministrador()
    {
        var c = Crear();
        await Recargar(c, 500_000);
        var giro = await c.Servicio.CrearGiroAsync(CajaJimaco, new CrearGiroCajaDto(1, 1, 100_000, null, []), Girador);
        giro = await c.Servicio.LegalizarGiroAsync(CajaJimaco, giro.Id, new(100_000, null, 0), Girador);
        Assert.True((await c.Servicio.ObtenerGiroAsync(CajaJimaco, giro.Id, Girador)).PuedeAnular);
        Assert.Equal(24, (await c.Servicio.ObtenerAsync(CajaJimaco, Admin)).HorasCorreccionGirador);

        giro = await c.Servicio.AnularGiroAsync(CajaJimaco, giro.Id, new("Valor mal digitado"), Girador);

        Assert.Equal(EstadoGiroCaja.Anulado, giro.Estado);
        Assert.False(giro.PuedeAnular);
        c.Avisos.Verify(a => a.NotificarHtmlAsync(null, Admin, It.Is<string>(s => s.Contains("anuló el giro #" + giro.Numero)), It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Once);
        c.Avisos.Verify(a => a.NotificarHtmlAsync(null, Girador, It.Is<string>(s => s.Contains("anuló el giro")), It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Girador_NoAnulaFueraDelPlazo_NiConPlazoCero_ElAdministradorSiempre()
    {
        var c = Crear();
        await Recargar(c, 500_000);
        var giro = await c.Servicio.CrearGiroAsync(CajaJimaco, new CrearGiroCajaDto(1, 1, 100_000, null, []), Girador);
        c.Reloj.Ahora = c.Reloj.Ahora.AddHours(25);
        Assert.False((await c.Servicio.ObtenerGiroAsync(CajaJimaco, giro.Id, Girador)).PuedeAnular);
        var fuera = await Assert.ThrowsAsync<UnauthorizedAccessException>(() => c.Servicio.AnularGiroAsync(CajaJimaco, giro.Id, new("tarde"), Girador));
        Assert.Contains("24 horas", fuera.Message);

        // El administrador sube el plazo a 48 h: vuelve a poder.
        await c.Servicio.ActualizarAsync(CajaJimaco, new ActualizarCajaDto(2_000_000, 0, HorasCorreccionGirador: 48), Admin);
        Assert.True((await c.Servicio.ObtenerGiroAsync(CajaJimaco, giro.Id, Girador)).PuedeAnular);
        // Con 0, solo el administrador.
        await c.Servicio.ActualizarAsync(CajaJimaco, new ActualizarCajaDto(2_000_000, 0, HorasCorreccionGirador: 0), Admin);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => c.Servicio.AnularGiroAsync(CajaJimaco, giro.Id, new("x"), Girador));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            c.Servicio.ActualizarAsync(CajaJimaco, new ActualizarCajaDto(2_000_000, 0, HorasCorreccionGirador: 1000), Admin));
        Assert.True((await c.Servicio.ObtenerGiroAsync(CajaJimaco, giro.Id, Admin)).PuedeAnular);
        giro = await c.Servicio.AnularGiroAsync(CajaJimaco, giro.Id, new("Lo anula el administrador"), Admin);
        Assert.Equal(EstadoGiroCaja.Anulado, giro.Estado);
    }

    [Fact]
    public async Task GiroConOc_OtrosGastos_CuadranLaLegalizacionConMotivo()
    {
        // 2026-12-04, giro #16 de producción: OC por 205.000 pagadas, 214.000 de vueltas y faltan 1.000 que se usaron en otra cosa.
        var c = Crear();
        await Recargar(c, 1_000_000);
        var (_, oc) = CrearOc(c.Db, 205_000);
        var giro = await c.Servicio.CrearGiroAsync(CajaJimaco, new CrearGiroCajaDto(1, 1, 420_000, null, [oc.Id]), Girador);
        var transporte = await c.Servicio.CrearConceptoAsync(CajaJimaco, new GuardarConceptoCajaDto("PARQUEADERO E2E"), Admin);
        var cafeteria = await c.Servicio.CrearConceptoAsync(CajaJimaco, new GuardarConceptoCajaDto("CAFETERIA E2E"), Admin);
        var pagos = new[] { new PagoOrdenCompraGiroDto(oc.Id, 205_000) };

        // Sin el gasto no cuadra (faltan 1.000).
        await Assert.ThrowsAsync<InvalidOperationException>(() => c.Servicio.LegalizarGiroAsync(CajaJimaco, giro.Id, new(0, "x", 214_000, pagos), Girador));
        // Con gasto pero sin nota, no.
        var otros = new[] { new OtroGastoGiroDto(transporte.Id, 600), new OtroGastoGiroDto(cafeteria.Id, 400) };
        var sinNota = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            c.Servicio.LegalizarGiroAsync(CajaJimaco, giro.Id, new(0, null, 214_000, pagos, otros), Girador));
        Assert.Contains("nota", sinNota.Message);
        // El concepto de pago de OC no sirve como gasto adicional.
        var conceptoOc = (await c.Servicio.ListarConceptosAsync(CajaJimaco, Admin)).Single(k => k.EsPagoOrdenCompra);
        await Assert.ThrowsAsync<InvalidOperationException>(() => c.Servicio.LegalizarGiroAsync(CajaJimaco, giro.Id,
            new(0, "x", 214_000, pagos, [new OtroGastoGiroDto(conceptoOc.Id, 1_000)]), Girador));

        giro = await c.Servicio.LegalizarGiroAsync(CajaJimaco, giro.Id, new(0, "Parqueadero y tinto", 214_000, pagos, otros), Girador);

        Assert.Equal(EstadoGiroCaja.Cerrado, giro.Estado);
        Assert.Equal(206_000, giro.ValorLegalizado);
        Assert.Equal(2, giro.OtrosGastos!.Count);
        Assert.Equal(1_000, giro.OtrosGastos.Sum(o => o.Valor));
        Assert.Contains(giro.OtrosGastos, o => o.Concepto == "PARQUEADERO E2E" && o.Valor == 600);
        Assert.Equal(794_000, (await c.Servicio.ObtenerAsync(CajaJimaco, Admin)).SaldoActual);
    }

    private static ArchivoGiroCajaDto Archivo(string nombre, string tipo = "image/jpeg", int bytes = 10) =>
        new(nombre, tipo, new MemoryStream(new byte[bytes]));

    [Fact]
    public async Task Adjuntos_VariosALaVez_EnElGiroYEnLaLegalizacion()
    {
        var c = Crear();
        await Recargar(c, 500_000);
        var giro = await c.Servicio.CrearGiroAsync(CajaJimaco, new CrearGiroCajaDto(1, 1, 100_000, null, null), Girador);

        giro = await c.Servicio.AgregarAdjuntosAsync(CajaJimaco, giro.Id, EtapaAdjuntoGiroCaja.Soporte,
            [Archivo("vale.jpg"), Archivo("cedula.png", "image/png")], Girador);
        Assert.Equal(2, giro.Adjuntos.Count);
        Assert.True(giro.TieneSoporte);

        // Los de la legalización solo cuando ya está legalizado.
        await Assert.ThrowsAsync<InvalidOperationException>(() => c.Servicio.AgregarAdjuntosAsync(CajaJimaco, giro.Id,
            EtapaAdjuntoGiroCaja.Legalizacion, [Archivo("factura.pdf", "application/pdf")], Girador));
        await c.Servicio.LegalizarGiroAsync(CajaJimaco, giro.Id, new(90_000, null, 10_000), Girador);
        giro = await c.Servicio.AgregarAdjuntosAsync(CajaJimaco, giro.Id, EtapaAdjuntoGiroCaja.Legalizacion,
            [Archivo("factura.pdf", "application/pdf"), Archivo("recibo.jpg"),
             Archivo("cuenta.xlsx", "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet")], Girador);

        Assert.Equal(5, giro.Adjuntos.Count);
        Assert.Equal(3, giro.Adjuntos.Count(a => a.Etapa == EtapaAdjuntoGiroCaja.Legalizacion));
        Assert.All(giro.Adjuntos, a => Assert.Equal("Asistente Gerencia", a.SubidoPor));

        var (contenido, nombre, tipo) = await c.Servicio.AbrirAdjuntoAsync(CajaJimaco, giro.Id, giro.Adjuntos[2].Id, Girador);
        Assert.Equal("factura.pdf", nombre);
        Assert.Equal("application/pdf", tipo);
        Assert.Equal(3, contenido.Length);

        // La lista muestra cuántos archivos tiene.
        var lista = await c.Servicio.ListarGirosAsync(CajaJimaco, new FiltroGirosCajaDto(), Girador);
        Assert.Equal(5, lista.Giros.Single().CantidadAdjuntos);
    }

    [Fact]
    public async Task Adjuntos_SiUnoNoSirve_NoSeGuardaNinguno()
    {
        var c = Crear();
        await Recargar(c, 500_000);
        var giro = await c.Servicio.CrearGiroAsync(CajaJimaco, new CrearGiroCajaDto(1, 1, 100_000, null, null), Girador);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => c.Servicio.AgregarAdjuntosAsync(CajaJimaco, giro.Id,
            EtapaAdjuntoGiroCaja.Soporte, [Archivo("bien.jpg"), Archivo("virus.exe", "application/x-msdownload")], Girador));
        Assert.Contains("virus.exe", ex.Message);
        await Assert.ThrowsAsync<InvalidOperationException>(() => c.Servicio.AgregarAdjuntosAsync(CajaJimaco, giro.Id,
            EtapaAdjuntoGiroCaja.Soporte, [Archivo("vacio.jpg", bytes: 0)], Girador));
        await Assert.ThrowsAsync<InvalidOperationException>(() => c.Servicio.AgregarAdjuntosAsync(CajaJimaco, giro.Id,
            EtapaAdjuntoGiroCaja.Soporte, Enumerable.Range(1, 11).Select(i => Archivo($"f{i}.jpg")).ToList(), Girador));

        Assert.Empty((await c.Servicio.ObtenerGiroAsync(CajaJimaco, giro.Id, Girador)).Adjuntos);
        c.Archivos.Verify(a => a.GuardarAsync(It.IsAny<string>(), It.IsAny<Stream>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Adjuntos_SoloElAdministradorLosQuita_YElSoporteViejoSigueAbriendo()
    {
        var c = Crear();
        await Recargar(c, 500_000);
        var giro = await c.Servicio.CrearGiroAsync(CajaJimaco, new CrearGiroCajaDto(1, 1, 100_000, null, null), Girador);
        // La pantalla anterior subía un solo archivo por /soporte: queda como un adjunto más.
        giro = await c.Servicio.SubirSoporteAsync(CajaJimaco, giro.Id, "foto.jpg", "image/jpeg", new MemoryStream([9, 9]), Girador);
        giro = await c.Servicio.AgregarAdjuntosAsync(CajaJimaco, giro.Id, EtapaAdjuntoGiroCaja.Soporte, [Archivo("otra.jpg")], Girador);
        Assert.Equal("foto.jpg", (await c.Servicio.AbrirSoporteAsync(CajaJimaco, giro.Id, Girador)).NombreArchivo);

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => c.Servicio.EliminarAdjuntoAsync(CajaJimaco, giro.Id, giro.Adjuntos[0].Id, Girador));
        giro = await c.Servicio.EliminarAdjuntoAsync(CajaJimaco, giro.Id, giro.Adjuntos[0].Id, Admin);
        Assert.Equal("otra.jpg", Assert.Single(giro.Adjuntos).NombreArchivo);
    }

    [Fact]
    public async Task Giros_SeBuscanConLosMismosFiltrosQueElHistorial()
    {
        var c = Crear();
        await Recargar(c, 2_000_000);
        c.Db.ConceptosCaja.Add(new ConceptoCaja { Id = 3, CajaId = CajaJimaco, Nombre = "PAPELERIA" });
        c.Db.BeneficiariosCaja.Add(new BeneficiarioCaja { Id = 2, Nombre = "ANA MENSAJERA", Cedula = "2020", CreadoPorUsuarioId = Admin });
        c.Db.SaveChanges();
        var g1 = await c.Servicio.CrearGiroAsync(CajaJimaco, new CrearGiroCajaDto(1, 1, 100_000, "Domicilio norte", null), Girador);
        var g2 = await c.Servicio.CrearGiroAsync(CajaJimaco, new CrearGiroCajaDto(2, 3, 50_000, null, null), Girador);
        c.Reloj.Ahora = c.Reloj.Ahora.AddDays(2);
        var g3 = await c.Servicio.CrearGiroAsync(CajaJimaco, new CrearGiroCajaDto(2, 1, 30_000, null, null), Girador);
        await c.Servicio.LegalizarGiroAsync(CajaJimaco, g3.Id, new(30_000, "Taxi aeropuerto", 0), Girador);

        async Task<int[]> Numeros(FiltroGirosCajaDto f) =>
            (await c.Servicio.ListarGirosAsync(CajaJimaco, f, Girador)).Giros.Select(g => g.Numero).ToArray();

        Assert.Equal(new[] { 3, 2, 1 }, await Numeros(new()));
        Assert.Equal(new[] { 2, 1 }, await Numeros(new(SoloPendientes: true)));
        Assert.Equal(new[] { 3, 2 }, await Numeros(new(Texto: "ana")));               // persona
        Assert.Equal(new[] { 2 }, await Numeros(new(Texto: "2020 papeleria")));      // cédula + concepto
        Assert.Equal(new[] { 1 }, await Numeros(new(Texto: "norte")));               // nota del giro
        Assert.Equal(new[] { 3 }, await Numeros(new(Texto: "aeropuerto")));          // nota de la legalización
        Assert.Equal(new[] { 2 }, await Numeros(new(Texto: "#2")));                  // número de giro
        Assert.Equal(new[] { 2 }, await Numeros(new(ConceptoId: 3)));
        Assert.Equal(new[] { 3 }, await Numeros(new(Estado: EstadoGiroCaja.Cerrado)));
        Assert.Equal(new[] { 3 }, await Numeros(new(Desde: c.Reloj.Ahora.UtcDateTime.AddHours(-1))));
        Assert.Equal(new[] { 2, 1 }, await Numeros(new(Hasta: c.Reloj.Ahora.UtcDateTime.AddHours(-1))));

        var pagina = await c.Servicio.ListarGirosAsync(CajaJimaco, new(TamanoPagina: 2, Pagina: 2), Girador);
        Assert.Equal(3, pagina.Total);
        Assert.Equal(180_000, pagina.TotalEntregado);
        Assert.Equal(1, pagina.Giros.Single().Numero);

        // El historial también encuentra por concepto y por número de giro.
        var historial = await c.Servicio.HistorialAsync(CajaJimaco, new FiltroHistorialCajaDto(Texto: "papeleria"), Girador);
        Assert.Equal(2, Assert.Single(historial.Movimientos).GiroNumero);
        historial = await c.Servicio.HistorialAsync(CajaJimaco, new FiltroHistorialCajaDto(Texto: "#1"), Girador);
        Assert.Equal(1, Assert.Single(historial.Movimientos).GiroNumero);
    }

    [Fact]
    public async Task Arqueo_SinDiferenciaNoAjusta_ConDiferenciaExigeMotivoYAjusta()
    {
        var c = Crear();
        await Recargar(c, 500_000);

        var cuadrado = await c.Servicio.RegistrarArqueoAsync(CajaJimaco, new(500_000, null), Admin);
        Assert.Null(cuadrado.Ajuste);

        await Assert.ThrowsAsync<InvalidOperationException>(() => c.Servicio.RegistrarArqueoAsync(CajaJimaco, new(480_000, null), Admin));
        var ajustado = await c.Servicio.RegistrarArqueoAsync(CajaJimaco, new(480_000, "Faltante en el conteo"), Admin);

        Assert.Equal(-20_000, ajustado.Diferencia);
        Assert.Equal(TipoMovimientoCaja.Ajuste, ajustado.Ajuste!.Tipo);
        Assert.Equal(480_000, (await c.Servicio.ObtenerAsync(CajaJimaco, Admin)).SaldoActual);
    }

    [Fact]
    public async Task AnularRecarga_DevuelveElSaldoYQuedaEnElHistorial()
    {
        var c = Crear();
        var recarga = await c.Servicio.RegistrarRecargaAsync(CajaJimaco, new(300_000, null), Admin);

        await Assert.ThrowsAsync<InvalidOperationException>(() => c.Servicio.AnularMovimientoAsync(CajaJimaco, recarga.Id, new(""), Admin));
        var anulada = await c.Servicio.AnularMovimientoAsync(CajaJimaco, recarga.Id, new("Valor equivocado"), Admin);

        Assert.True(anulada.Anulado);
        Assert.Equal(0, (await c.Servicio.ObtenerAsync(CajaJimaco, Admin)).SaldoActual);
        Assert.Equal(1, (await c.Servicio.HistorialAsync(CajaJimaco, new FiltroHistorialCajaDto(), Admin)).Total);
    }

    [Fact]
    public async Task AnularGiroAbierto_LaPlataVuelveALaCaja()
    {
        var c = Crear();
        await Recargar(c, 300_000);
        // Lo giró el administrador: el girador no lo puede anular (solo los suyos, dentro del plazo).
        var giro = await c.Servicio.CrearGiroAsync(CajaJimaco, new CrearGiroCajaDto(1, 1, 100_000, null, null), Admin);

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => c.Servicio.AnularGiroAsync(CajaJimaco, giro.Id, new("error"), Girador));
        giro = await c.Servicio.AnularGiroAsync(CajaJimaco, giro.Id, new("Se giró a la persona equivocada"), Admin);

        Assert.Equal(EstadoGiroCaja.Anulado, giro.Estado);
        Assert.Equal(300_000, (await c.Servicio.ObtenerAsync(CajaJimaco, Admin)).SaldoActual);
    }

    [Fact]
    public async Task SaldoBajo_AvisaUnaSolaVezAlCruzarElMinimo()
    {
        var c = Crear();
        await Recargar(c, 500_000);
        await c.Servicio.ActualizarAsync(CajaJimaco, new ActualizarCajaDto(2_000_000, 300_000), Admin);

        await c.Servicio.CrearGiroAsync(CajaJimaco, new CrearGiroCajaDto(1, 1, 250_000, null, null), Girador); // queda 250.000
        await c.Servicio.CrearGiroAsync(CajaJimaco, new CrearGiroCajaDto(1, 1, 50_000, null, null), Girador);  // queda 200.000

        // Solo el administrador (Admin), una sola vez.
        c.Avisos.Verify(a => a.NotificarHtmlAsync(null, Admin, It.Is<string>(s => s.Contains("hay que recargar")), It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Once);
        c.Avisos.Verify(a => a.NotificarHtmlAsync(null, Girador, It.Is<string>(s => s.Contains("hay que recargar")), It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Never);
        Assert.True((await c.Servicio.ObtenerAsync(CajaJimaco, Admin)).SaldoBajo);
    }

    // ---------------- OC de contado ----------------

    [Fact]
    public async Task GiroConOc_SeLegalizaSoloYAvisaLaVueltaPendiente()
    {
        var c = Crear();
        await Recargar(c, 1_000_000);
        var (_, oc1) = CrearOc(c.Db, 300_000, numero: "20101");
        var (_, oc2) = CrearOc(c.Db, 150_000, numero: "20102");
        Assert.Equal(2, (await c.Servicio.OrdenesCompraPendientesAsync(CajaJimaco, Girador)).Count);

        var giro = await c.Servicio.CrearGiroAsync(CajaJimaco, new CrearGiroCajaDto(1, 1, 500_000, null, [oc1.Id, oc2.Id]), Girador);

        Assert.Equal(EstadoGiroCaja.VueltaPendiente, giro.Estado);
        Assert.Equal(450_000, giro.ValorLegalizado);
        Assert.Equal(50_000, giro.VueltaPendiente);
        Assert.Equal(2, giro.OrdenesCompra.Count);
        Assert.Empty(await c.Servicio.OrdenesCompraPendientesAsync(CajaJimaco, Girador));
        c.Avisos.Verify(a => a.NotificarHtmlAsync(null, Admin, It.Is<string>(s => s.Contains("esperando 50.000 de vuelta")), It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Once);
        c.Avisos.Verify(a => a.NotificarHtmlAsync(null, Girador, It.Is<string>(s => s.Contains("esperando 50.000 de vuelta")), It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task GiroConOc_QuedaConElConceptoFijoDePagoDeOc_YEseConceptoNoSeUsaSinOc()
    {
        var c = Crear();
        await Recargar(c, 1_000_000);
        var (_, oc) = CrearOc(c.Db, 120_000, numero: "20201");

        // Aunque llegue otro concepto, con OC queda "PAGO ORDEN DE COMPRA" (se crea solo si la caja no lo tiene).
        var giro = await c.Servicio.CrearGiroAsync(CajaJimaco, new CrearGiroCajaDto(1, 1, 120_000, null, [oc.Id]), Girador);
        Assert.Equal(CajaService.NombreConceptoPagoOrdenCompra, giro.Concepto.Nombre);
        Assert.True(giro.Concepto.EsPagoOrdenCompra);

        // Sin OC no se puede girar con ese concepto, ni se puede desactivar.
        var sinOc = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            c.Servicio.CrearGiroAsync(CajaJimaco, new CrearGiroCajaDto(1, giro.Concepto.Id, 50_000, null, null), Girador));
        Assert.Contains("marca la OC", sinOc.Message);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            c.Servicio.ActualizarConceptoAsync(CajaJimaco, giro.Concepto.Id, new(giro.Concepto.Nombre, false), Admin));

        // Un segundo giro con OC reutiliza el mismo concepto.
        var (_, oc2) = CrearOc(c.Db, 80_000, numero: "20202");
        var otro = await c.Servicio.CrearGiroAsync(CajaJimaco, new CrearGiroCajaDto(1, null, 80_000, null, [oc2.Id]), Girador);
        Assert.Equal(giro.Concepto.Id, otro.Concepto.Id);
    }

    [Fact]
    public async Task GiroConOc_ElGiroTieneQueCubrirLasOcYSerDeLaMismaEmpresa()
    {
        var c = Crear();
        await Recargar(c, 1_000_000);
        await Recargar(c, 1_000_000, CajaFerrealiados);
        var (_, ocJimaco) = CrearOc(c.Db, 300_000);
        var (_, ocFerrealiados) = CrearOc(c.Db, 100_000, Empresa.Ferrealiados, "1503");

        var menor = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            c.Servicio.CrearGiroAsync(CajaJimaco, new CrearGiroCajaDto(1, 1, 250_000, null, [ocJimaco.Id]), Girador));
        Assert.Contains("tiene que cubrir las OC", menor.Message);

        var otraEmpresa = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            c.Servicio.CrearGiroAsync(CajaJimaco, new CrearGiroCajaDto(1, 1, 200_000, null, [ocFerrealiados.Id]), Girador));
        Assert.Contains("Ferrealiados", otraEmpresa.Message);

        var exacto = await c.Servicio.CrearGiroAsync(CajaFerrealiados, new CrearGiroCajaDto(1, 2, 100_000, null, [ocFerrealiados.Id]), GiradorFerrealiados);
        Assert.Equal(EstadoGiroCaja.Cerrado, exacto.Estado);

        // Una OC no se paga dos veces.
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            c.Servicio.CrearGiroAsync(CajaFerrealiados, new CrearGiroCajaDto(1, 2, 100_000, null, [ocFerrealiados.Id]), GiradorFerrealiados));
    }

    [Fact]
    public async Task AprobarElPasoDelAsistente_ExigeElGiroDeCaja()
    {
        var c = Crear();
        await Recargar(c, 1_000_000);
        var (_, oc) = CrearOc(c.Db, 200_000);
        var instancias = new InstanciaDocumentoService(c.Db, Mock.Of<IAlmacenamientoArchivos>(), Mock.Of<INotificacionService>(), c.Reloj);

        var sinGiro = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            instancias.EjecutarAccionAsync(oc.Id, Girador, new EjecutarAccionDto(TipoAccion.Aprobado, null)));
        Assert.Contains("caja menor", sinGiro.Message);

        await c.Servicio.CrearGiroAsync(CajaJimaco, new CrearGiroCajaDto(1, 1, 200_000, null, [oc.Id]), Girador);
        var aprobada = await instancias.EjecutarAccionAsync(oc.Id, Girador, new EjecutarAccionDto(TipoAccion.Aprobado, null));

        Assert.Equal("Recogida Transporte", aprobada.PasoActualNombre);
    }

    [Fact]
    public async Task GiroConOcYaAprobada_NoSePuedeAnular()
    {
        var c = Crear();
        await Recargar(c, 1_000_000);
        var (_, oc) = CrearOc(c.Db, 200_000);
        var giro = await c.Servicio.CrearGiroAsync(CajaJimaco, new CrearGiroCajaDto(1, 1, 200_000, null, [oc.Id]), Girador);
        var instancias = new InstanciaDocumentoService(c.Db, Mock.Of<IAlmacenamientoArchivos>(), Mock.Of<INotificacionService>(), c.Reloj);
        await instancias.EjecutarAccionAsync(oc.Id, Girador, new EjecutarAccionDto(TipoAccion.Aprobado, null));

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => c.Servicio.AnularGiroAsync(CajaJimaco, giro.Id, new("error"), Admin));
        Assert.Contains("ya se aprobó", ex.Message);
    }

    [Fact]
    public async Task TodoLoQueEstaEnElPasoDeQuienGira_ExigeGiro_SinImportarCuandoLlegoNiElValor()
    {
        var c = Crear();
        var (_, vieja) = CrearOc(c.Db, 200_000, numero: "20090", llegada: new DateTime(2026, 9, 1));
        var (_, grande) = CrearOc(c.Db, 450_000, numero: "20091", valorMaximo: null);
        var (_, otroRol) = CrearOc(c.Db, 100_000, numero: "20092", rolPaso: 903);
        var instancias = new InstanciaDocumentoService(c.Db, Mock.Of<IAlmacenamientoArchivos>(), Mock.Of<INotificacionService>(), c.Reloj);

        Assert.True((await instancias.ObtenerAsync(vieja.Id)).PasoActualRequiereGiroCaja);
        Assert.True((await instancias.ObtenerAsync(grande.Id)).PasoActualRequiereGiroCaja);
        Assert.False((await instancias.ObtenerAsync(otroRol.Id)).PasoActualRequiereGiroCaja); // paso que no atiende quien gira
        var pendientes = await c.Servicio.OrdenesCompraPendientesAsync(CajaJimaco, Girador);
        Assert.Equal(new[] { vieja.Id, grande.Id }.Order(), pendientes.Select(o => o.InstanciaDocumentoId).Order());
        var caja = await c.Servicio.ObtenerAsync(CajaJimaco, Admin);
        Assert.Equal(2, caja.OrdenesEsperandoGiro);
        Assert.Equal(650_000, caja.ValorOrdenesEsperandoGiro);

        var sinGiro = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            instancias.EjecutarAccionAsync(vieja.Id, Girador, new EjecutarAccionDto(TipoAccion.Aprobado, null)));
        Assert.Contains("caja menor", sinGiro.Message);
    }

    [Fact]
    public async Task CajaApagada_NoExigeGiro_YEncenderGuardaLaHoraUnaVez()
    {
        var c = Crear();
        var (_, oc) = CrearOc(c.Db, 100_000);
        var instancias = new InstanciaDocumentoService(c.Db, Mock.Of<IAlmacenamientoArchivos>(), Mock.Of<INotificacionService>(), c.Reloj);

        await c.Servicio.ActualizarAsync(CajaJimaco, new ActualizarCajaDto(2_000_000, 0, ExigirGiro: false), Admin);
        Assert.False((await instancias.ObtenerAsync(oc.Id)).PasoActualRequiereGiroCaja);
        Assert.Empty(await c.Servicio.OrdenesCompraPendientesAsync(CajaJimaco, Girador));

        c.Reloj.Ahora = new DateTimeOffset(2026, 11, 28, 9, 0, 0, TimeSpan.Zero);
        var encendida = await c.Servicio.ActualizarAsync(CajaJimaco, new ActualizarCajaDto(2_000_000, 0, ExigirGiro: true), Admin);
        Assert.Equal(new DateTime(2026, 11, 28, 9, 0, 0), encendida.ExigirGiroDesde);
        c.Reloj.Ahora = new DateTimeOffset(2026, 11, 28, 10, 0, 0, TimeSpan.Zero);
        var otraVez = await c.Servicio.ActualizarAsync(CajaJimaco, new ActualizarCajaDto(2_500_000, 0, ExigirGiro: true), Admin);
        Assert.Equal(new DateTime(2026, 11, 28, 9, 0, 0), otraVez.ExigirGiroDesde);
        Assert.True((await instancias.ObtenerAsync(oc.Id)).PasoActualRequiereGiroCaja);
    }

    [Fact]
    public async Task OcGrande_AprobadaPorGerencia_SaltaElPasoDeEfectivo_RedirigidaLlegaYExigeGiro()
    {
        var c = Crear();
        await Recargar(c, 1_000_000);
        var tipo = c.Db.TiposDocumento.Add(new TipoDocumento { Nombre = "Orden de Compra", PrefijoWorldOffice = "OC", Empresa = Empresa.Jimaco }).Entity;
        var flujo = new DefinicionFlujo { Nombre = "OC Contado mayor a $300.000", TipoDocumento = tipo, Activo = true, FormaDePagoRequerida = "Contado", ValorMinimo = 300_001 };
        var gerencia = new PasoFlujo { Nombre = "Gerencia General", Orden = 1, DefinicionFlujo = flujo };
        var efectivo = new PasoFlujo { Nombre = "Entrega Asistente Gerencia (pago contado)", Orden = 2, DefinicionFlujo = flujo };
        var transporte = new PasoFlujo { Nombre = "Recogida Transporte", Orden = 3, DefinicionFlujo = flujo };
        gerencia.PasoFlujoRoles.Add(new PasoFlujoRol { RolId = 901 });
        efectivo.PasoFlujoRoles.Add(new PasoFlujoRol { RolId = 902 });
        flujo.Pasos = [gerencia, efectivo, transporte];
        c.Db.DefinicionesFlujo.Add(flujo);
        c.Db.SaveChanges();
        gerencia.PasoRedirigirAPagoContado = efectivo;
        var porTransferencia = new InstanciaDocumento { TipoDocumento = tipo, DefinicionFlujo = flujo, PasoActual = gerencia, NumeroReferencia = "20300", Proveedor = "X", Valor = 450_000, CreadoPorUsuarioId = Admin };
        var enEfectivo = new InstanciaDocumento { TipoDocumento = tipo, DefinicionFlujo = flujo, PasoActual = gerencia, NumeroReferencia = "20301", Proveedor = "Y", Valor = 450_000, CreadoPorUsuarioId = Admin };
        c.Db.InstanciasDocumento.AddRange(porTransferencia, enEfectivo);
        c.Db.SaveChanges();
        var instancias = new InstanciaDocumentoService(c.Db, Mock.Of<IAlmacenamientoArchivos>(), Mock.Of<INotificacionService>(), c.Reloj);

        var aprobada = await instancias.EjecutarAccionAsync(porTransferencia.Id, Admin, new EjecutarAccionDto(TipoAccion.Aprobado, null));
        Assert.Equal("Recogida Transporte", aprobada.PasoActualNombre);

        var redirigida = await instancias.EjecutarAccionAsync(enEfectivo.Id, Admin, new EjecutarAccionDto(TipoAccion.RedirigidoAContado, "no hay plata en el banco"));
        Assert.Equal("Entrega Asistente Gerencia (pago contado)", redirigida.PasoActualNombre);
        Assert.True(redirigida.PasoActualRequiereGiroCaja);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            instancias.EjecutarAccionAsync(enEfectivo.Id, Girador, new EjecutarAccionDto(TipoAccion.Aprobado, null)));
        await c.Servicio.CrearGiroAsync(CajaJimaco, new CrearGiroCajaDto(1, 1, 450_000, null, [enEfectivo.Id]), Girador);
        Assert.Equal("Recogida Transporte", (await instancias.EjecutarAccionAsync(enEfectivo.Id, Girador, new EjecutarAccionDto(TipoAccion.Aprobado, null))).PasoActualNombre);
    }

    // ---------------- Personas, conceptos, recordatorios ----------------

    [Theory]
    [InlineData("3229444753", "+57 3229444753")]
    [InlineData("+57 322 944 4753", "+57 3229444753")]
    [InlineData("573229444753", "+57 3229444753")]
    [InlineData("+1 3055551234", "+1 3055551234")]
    [InlineData("  ", null)]
    public void Telefono_QuedaConIndicativoYSoloNumeros(string entrada, string? esperado) =>
        Assert.Equal(esperado, CajaService.NormalizarTelefono(entrada));

    [Theory]
    [InlineData("322-ABC-4753")]
    [InlineData("+57")]
    [InlineData("+5777 3229444753")]
    [InlineData("12345")]
    public void Telefono_Invalido_EsError(string entrada) =>
        Assert.Throws<InvalidOperationException>(() => CajaService.NormalizarTelefono(entrada));

    [Fact]
    public async Task Beneficiario_CorreoMalEscrito_EsError()
    {
        var c = Crear();
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            c.Servicio.CrearBeneficiarioAsync(new("Raul Prueba", "80220672", "3229444753", "raul@correo", true), Admin));
        Assert.Contains("correo", ex.Message);
        var ok = await c.Servicio.CrearBeneficiarioAsync(new("Raul Prueba", "80220672", "3229444753", "Raul@Correo.com", true), Admin);
        Assert.Equal("+57 3229444753", ok.Telefono);
        Assert.Equal("raul@correo.com", ok.Correo);
    }

    [Fact]
    public async Task Beneficiario_CedulaUnicaYBusquedaPorNombreOCedula()
    {
        var c = Crear();

        var creado = await c.Servicio.CrearBeneficiarioAsync(new GuardarBeneficiarioCajaDto(" juan  pérez ", "1.020.304", "300 123 4567", "Juan@X.com", true), Girador);
        Assert.Equal("JUAN PÉREZ", creado.Nombre);
        Assert.Equal("1020304", creado.Cedula);
        Assert.Equal("juan@x.com", creado.Correo);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            c.Servicio.CrearBeneficiarioAsync(new GuardarBeneficiarioCajaDto("Otro", "1020304", null, null, null), Girador));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            c.Servicio.CrearBeneficiarioAsync(new GuardarBeneficiarioCajaDto("Sin cédula", "", null, null, null), Girador));
        Assert.Single(await c.Servicio.BuscarBeneficiariosAsync("pérez", Girador));
        Assert.Single(await c.Servicio.BuscarBeneficiariosAsync("10203", Girador));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => c.Servicio.BuscarBeneficiariosAsync(null, Otro));
    }

    [Fact]
    public async Task Concepto_NoSeRepiteEnLaMismaCaja()
    {
        var c = Crear();

        await c.Servicio.CrearConceptoAsync(CajaJimaco, new("papelería"), Admin);
        await Assert.ThrowsAsync<InvalidOperationException>(() => c.Servicio.CrearConceptoAsync(CajaJimaco, new("PAPELERÍA"), Admin));
        await c.Servicio.CrearConceptoAsync(CajaFerrealiados, new("papelería"), Admin);
    }

    [Fact]
    public async Task Recordatorio_CadaVeinticuatroHorasUnCorreoPorCaja()
    {
        var c = Crear();
        await Recargar(c, 1_000_000);
        await c.Servicio.CrearGiroAsync(CajaJimaco, new CrearGiroCajaDto(1, 1, 100_000, null, null), Girador);
        await c.Servicio.CrearGiroAsync(CajaJimaco, new CrearGiroCajaDto(1, 1, 50_000, null, null), Girador);

        c.Reloj.Ahora = c.Reloj.Ahora.AddHours(23);
        Assert.Equal(0, await c.Servicio.EnviarRecordatoriosAsync());

        c.Reloj.Ahora = c.Reloj.Ahora.AddHours(2);
        Assert.Equal(2, await c.Servicio.EnviarRecordatoriosAsync());
        c.Avisos.Verify(a => a.NotificarHtmlAsync(null, Girador, It.Is<string>(s => s.Contains("2 giro(s) pendiente(s)")), It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Once);

        c.Reloj.Ahora = c.Reloj.Ahora.AddHours(5);
        Assert.Equal(0, await c.Servicio.EnviarRecordatoriosAsync()); // no repite antes de 24 h
        c.Reloj.Ahora = c.Reloj.Ahora.AddHours(20);
        Assert.Equal(2, await c.Servicio.EnviarRecordatoriosAsync());
    }

    [Fact]
    public void PdfDelGiro_SeGenera()
    {
        QuestPDF.Settings.License = QuestPDF.Infrastructure.LicenseType.Community;
        var giro = new GiroCajaDto(1, 1, Empresa.Jimaco, 7, EstadoGiroCaja.VueltaPendiente, new DateTime(2026, 11, 27, 15, 0, 0),
            new BeneficiarioCajaDto(1, "PEDRO LOGISTICA", "1010", null, null, true, true), new ConceptoCajaDto(1, "PAGO OC", true),
            500_000, "Pago proveedor", "Asistente", 450_000, DateTime.UtcNow, "Asistente", null, 0, 50_000, false, null, null, null, null,
            [new OrdenCompraGiroDto(10, "20101", "FERRETERIA X", 450_000, "Entrega Asistente Gerencia", 450_000)], [], []);

        var pdf = GiroCajaPdfGenerador.Generar(giro);

        Assert.True(pdf.Length > 1000);
        Assert.Equal("%PDF", System.Text.Encoding.ASCII.GetString(pdf, 0, 4));
    }
}
