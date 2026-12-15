using Jimaco.Aprobaciones.Modelo;
using Jimaco.Aprobaciones.Modelo.Entidades;
using Jimaco.Aprobaciones.Negocio.Alistamiento;
using Jimaco.Aprobaciones.Negocio.DTOs;
using Jimaco.Aprobaciones.Negocio.Interfaces;
using Jimaco.Aprobaciones.Negocio.Servicios;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Moq;
using Xunit;

namespace Jimaco.Aprobaciones.TestUnitarios;

/// <summary>
/// 2026-12-15: lo recibido de cada ítem de la Hoja sale de las RPJ que cruzan las OC de la COT, y
/// Logística solo marca lo que sale de inventario. Casos tomados de la Hoja 16215 real (OC 19530,
/// 19608 y 20139 "16215-16623").
/// </summary>
public class LlegadasRpjHojaTests
{
    private static readonly DateTime F = new(2026, 11, 1);

    private static RenglonOcLlegada Oc(string oc, int dia, int id, string cots, string codigo, decimal cantidad, params (string Rpj, decimal Cantidad)[] rpj) =>
        new(oc, F.AddDays(dia), id, RepartoLlegadasCotizacion.CotizacionesDeOc(cots), codigo, codigo, cantidad, false,
            rpj.Select(x => new RecepcionRpj(x.Rpj, F.AddDays(dia + 1), x.Cantidad)).ToList());

    private static Dictionary<string, IReadOnlyDictionary<string, decimal>> Pedidos(params (string Cot, string Codigo, decimal Cantidad)[] p) =>
        p.GroupBy(x => x.Cot).ToDictionary(g => g.Key, g => (IReadOnlyDictionary<string, decimal>)g.ToDictionary(x => x.Codigo, x => x.Cantidad));

    [Fact]
    public void Hoja16215_CompraParcial_OcCompartida_YCodigoFuera()
    {
        var pedidos = Pedidos(
            ("16215", "PJ-13026", 12), ("16215", "PJ-12130", 10), ("16215", "PJ-28472", 12),
            ("16623", "PJ-28472", 9));
        var ocs = new[]
        {
            Oc("19530", 0, 1, "16215", "PJ-13026", 8, ("3628", 8)),
            Oc("19608", 5, 2, "16215", "PJ-4009", 5, ("3696", 5)),
            Oc("20139", 40, 3, "16215-16623", "PJ-28472", 12, ("4340", 12)),
            Oc("20139", 40, 4, "16215-16623", "PJ-28472", 9, ("4340", 9)),
        };

        var r = RepartoLlegadasCotizacion.Repartir(ocs, pedidos, ["16215", "16623"]);

        var h = r["16215"].Codigos.ToDictionary(c => c.Codigo);
        Assert.Equal((8m, 8m), (h["PJ-13026"].Comprada, h["PJ-13026"].Recibida));   // 4 deben salir de inventario
        Assert.Equal((0m, 0m), (h["PJ-12130"].Comprada, h["PJ-12130"].Recibida));   // no se compró: inventario
        Assert.Equal((12m, 12m), (h["PJ-28472"].Comprada, h["PJ-28472"].Recibida)); // primero la COT que va primero en la OC
        var fuera = Assert.Single(r["16215"].FueraDeCotizacion);
        Assert.Equal(("PJ-4009", "19608", 5m), (fuera.Codigo, fuera.NumeroOrdenCompra, fuera.Recibida));

        var otra = Assert.Single(r["16623"].Codigos);
        Assert.Equal((9m, 9m), (otra.Comprada, otra.Recibida));
    }

    [Fact]
    public void OcCompartida_NoAlcanza_ALaSegundaLeFalta_YLaQueYaSeCubrioNoVuelveATomar()
    {
        var pedidos = Pedidos(("100", "A", 10), ("200", "A", 10));
        var ocs = new[]
        {
            Oc("1", 0, 1, "200", "A", 4, ("R1", 4)),          // antes, solo para la 200
            Oc("2", 3, 2, "100-200", "A", 12, ("R2", 12)),    // compartida: 10 a la 100, 2 a la 200
        };

        var r = RepartoLlegadasCotizacion.Repartir(ocs, pedidos, ["100", "200"]);

        Assert.Equal(10m, r["100"].Codigos.Single().Recibida);
        var a200 = r["200"].Codigos.Single();
        Assert.Equal(6m, a200.Recibida);
        Assert.Equal(["R1", "R2"], a200.Detalle.Select(d => d.NumeroRemisionProveedor));
    }

    [Fact]
    public void FletesYServicios_NoSeReportanComoFueraDeLaCotizacion()
    {
        var pedidos = Pedidos(("100", "A", 1));
        var flete = new RenglonOcLlegada("5", F, 1, ["100"], "PJ-7049", "FLETE", 1, true, []);
        var r = RepartoLlegadasCotizacion.Repartir([flete], pedidos, ["100"]);
        Assert.Empty(r["100"].FueraDeCotizacion);
    }

    [Theory]
    [InlineData("16215-16623", new[] { "16215", "16623" })]
    [InlineData("COT 016215", new[] { "16215" })]
    [InlineData("", new string[0])]
    public void CotizacionesDeOc_LeeLosNumerosEnOrden(string externo, string[] esperado) =>
        Assert.Equal(esperado, RepartoLlegadasCotizacion.CotizacionesDeOc(externo));

    [Fact]
    public void OcCompartida_SoloRepartaEntreLasHojasLigadas_EnElOrdenDeLaOc()
    {
        Assert.Equal(["16215", "16623", "17000"],
            RepartoLlegadasCotizacion.OrdenarCotizacionesLigadas("16215-16623", ["16623", "17000", "16215"]));
        // "1487" aparece en el externo pero no hay Hoja ligada con ese número: no recibe nada.
        Assert.Equal(["16762"], RepartoLlegadasCotizacion.OrdenarCotizacionesLigadas("16762 OC 1487", ["16762"]));
    }

    // ---- Servicio: aplicar a la Hoja ----

    private readonly AppDbContext db = new(new DbContextOptionsBuilder<AppDbContext>()
        .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);

    private HojaAlistamientoService Servicio() =>
        new(db, Mock.Of<IConfiguration>(), TimeProvider.System, Mock.Of<INotificacionService>());

    private async Task<(int UsuarioId, int HojaId)> SembrarAsync(decimal marcadoAntes)
    {
        var rol = new Rol { Nombre = "Logística", Activo = true, PuedeGestionarAlistamiento = true };
        var usuario = new Usuario { Nombre = "Logística", Email = "log@jimaco.local", PasswordHash = "x" };
        db.AddRange(rol, usuario);
        await db.SaveChangesAsync();
        db.UsuarioRoles.Add(new UsuarioRol { UsuarioId = usuario.Id, RolId = rol.Id });

        DocumentoVinculado Copia() => new()
        {
            PrefijoOrigen = "COT",
            NumeroReferencia = "16215",
            Renglones =
            [
                // Como quedan después de la migración: lo marcado antes = inventario "que incluye llegadas".
                new() { Orden = 1, Codigo = "PJ-13026", Descripcion = "PJ-13026", Cantidad = 12, CantidadDisponible = marcadoAntes,
                        CantidadInventario = marcadoAntes, InventarioIncluyeLlegadas = marcadoAntes > 0 },
                new() { Orden = 2, Codigo = "PJ-12130", Descripcion = "PJ-12130", Cantidad = 10 },
            ]
        };
        var primera = Copia();
        db.DocumentosVinculados.AddRange(primera, Copia());
        await db.SaveChangesAsync();
        return (usuario.Id, primera.Id);
    }

    private static LlegadasHojaInputDto Llegadas(decimal recibida, decimal comprada = 8) => new("COT", "16215",
    [
        new("PJ-13026", comprada, recibida, recibida > 0 ? [new LlegadaRpjDto("19530", "3628", F, recibida)] : []),
        new("PJ-12130", 0, 0, []),
    ], [new ProductoFueraDeCotizacionDto("PJ-4009", "PALETA", "19608", 5, 5)]);

    [Fact]
    public async Task LoRecibido_LlenaElDisponible_EnTodasLasCopias_YLaPantallaAvisaLoDeInventario()
    {
        var (usuarioId, hojaId) = await SembrarAsync(marcadoAntes: 0);

        await Servicio().AplicarLlegadasAsync(Llegadas(8));

        Assert.All(await db.RenglonesDocumentoVinculado.Where(r => r.Codigo == "PJ-13026").ToListAsync(),
            r => Assert.Equal(8, r.CantidadDisponible));
        var detalle = await Servicio().ObtenerAsync(hojaId, usuarioId);
        Assert.True(detalle.UsaLlegadasRpj);
        var r13026 = detalle.Renglones.Single(r => r.Codigo == "PJ-13026");
        Assert.Equal((8m, 4m, 0m), (r13026.CantidadRecibida, r13026.DebeSalirDeInventario, r13026.FaltaPorLlegar));
        Assert.Equal("3628", Assert.Single(r13026.Llegadas!).NumeroRemisionProveedor);
        Assert.Equal(10m, detalle.Renglones.Single(r => r.Codigo == "PJ-12130").DebeSalirDeInventario);
        Assert.Equal("PJ-4009", Assert.Single(detalle.ProductosFueraDeCotizacion!).Codigo);
        Assert.Contains(await db.HistorialDisponible.ToListAsync(), h => h.Origen == HistorialDisponible.OrigenLlegadaRpj);
    }

    [Fact]
    public async Task LogisticaMarcaInventario_SeSumaALoRecibido_YNoPuedePasarDeLoPedido()
    {
        var (usuarioId, hojaId) = await SembrarAsync(marcadoAntes: 0);
        await Servicio().AplicarLlegadasAsync(Llegadas(8));
        var renglonId = await db.RenglonesDocumentoVinculado.Where(r => r.DocumentoVinculadoId == hojaId && r.Codigo == "PJ-13026").Select(r => r.Id).SingleAsync();

        await Assert.ThrowsAsync<InvalidOperationException>(() => Servicio().ActualizarCantidadesAsync(hojaId, usuarioId,
            new ActualizarCantidadesDisponiblesDto([new ActualizarCantidadRenglonDto(renglonId, 5)])));

        await Servicio().ActualizarCantidadesAsync(hojaId, usuarioId,
            new ActualizarCantidadesDisponiblesDto([new ActualizarCantidadRenglonDto(renglonId, 4)]));
        Assert.All(await db.RenglonesDocumentoVinculado.Where(r => r.Codigo == "PJ-13026").ToListAsync(),
            r => Assert.Equal((12m, 4m), (r.CantidadDisponible, r.CantidadInventario)));
    }

    [Fact]
    public async Task MarcadoAntesDeLasRpj_NoSeCuentaDosVeces()
    {
        // Logística ya había marcado 12 (8 que llegaron + 4 de bodega). Llega la RPJ de 8: sigue en 12, no 20.
        var (usuarioId, hojaId) = await SembrarAsync(marcadoAntes: 12);

        await Servicio().AplicarLlegadasAsync(Llegadas(8));

        var r = await db.RenglonesDocumentoVinculado.FirstAsync(x => x.DocumentoVinculadoId == hojaId && x.Codigo == "PJ-13026");
        Assert.Equal(12, r.CantidadDisponible);
        var dto = (await Servicio().ObtenerAsync(hojaId, usuarioId)).Renglones.Single(x => x.Codigo == "PJ-13026");
        Assert.Equal(4m, dto.CantidadInventario);
    }

    [Fact]
    public async Task RpjAnuladaEnWO_ElDisponibleBaja()
    {
        var (_, hojaId) = await SembrarAsync(marcadoAntes: 0);
        await Servicio().AplicarLlegadasAsync(Llegadas(8));

        await Servicio().AplicarLlegadasAsync(Llegadas(0));

        var r = await db.RenglonesDocumentoVinculado.Include(x => x.Llegadas).FirstAsync(x => x.DocumentoVinculadoId == hojaId && x.Codigo == "PJ-13026");
        Assert.Equal((0m, 0m), (r.CantidadDisponible, r.CantidadRecibida));
        Assert.Empty(r.Llegadas);
    }

    [Fact]
    public async Task CubiertoPorLaOc_NoSeMarcaAMano_AunqueNoHayaLlegado()
    {
        // La OC compró las 12: nada sale de inventario aunque todavía no llegue ninguna RPJ.
        var (usuarioId, hojaId) = await SembrarAsync(marcadoAntes: 0);
        await Servicio().AplicarLlegadasAsync(Llegadas(recibida: 0, comprada: 12));
        var ids = await db.RenglonesDocumentoVinculado.Where(r => r.DocumentoVinculadoId == hojaId)
            .ToDictionaryAsync(r => r.Codigo!, r => r.Id);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => Servicio().ActualizarCantidadesAsync(hojaId, usuarioId,
            new ActualizarCantidadesDisponiblesDto([new ActualizarCantidadRenglonDto(ids["PJ-13026"], 1)])));
        Assert.Contains("cubierto por la OC", ex.Message);

        // PJ-12130 no está en ninguna OC ligada: todo puede salir de inventario.
        await Servicio().ActualizarCantidadesAsync(hojaId, usuarioId,
            new ActualizarCantidadesDisponiblesDto([new ActualizarCantidadRenglonDto(ids["PJ-12130"], 10)]));
        Assert.Equal(10, (await db.RenglonesDocumentoVinculado.FindAsync(ids["PJ-12130"]))!.CantidadDisponible);
    }

    [Fact]
    public async Task Hoja16762_LoMarcadoAntesSeRespeta_YElCampoSoloDejaLoQueLaOcNoCompro()
    {
        // Caso real: pedida 50, OC 20072 compró 46, sin RPJ todavía; Logística ya había marcado 46.
        var (usuarioId, hojaId) = await SembrarAsync(marcadoAntes: 0);
        foreach (var r in db.RenglonesDocumentoVinculado.Where(x => x.Codigo == "PJ-13026"))
        {
            r.Cantidad = 50; r.CantidadDisponible = 46; r.CantidadInventario = 46; r.InventarioIncluyeLlegadas = true;
        }
        await db.SaveChangesAsync();

        await Servicio().AplicarLlegadasAsync(Llegadas(recibida: 0, comprada: 46));

        var dto = (await Servicio().ObtenerAsync(hojaId, usuarioId)).Renglones.Single(x => x.Codigo == "PJ-13026");
        Assert.Equal((46m, 4m, 4m, 46m), (dto.CantidadDisponible, dto.CantidadInventario, dto.DebeSalirDeInventario, dto.MarcadoAntesDeRpj!.Value));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Servicio().ActualizarCantidadesAsync(hojaId, usuarioId,
            new ActualizarCantidadesDisponiblesDto([new ActualizarCantidadRenglonDto(dto.Id, 5)])));

        // Tocar el check con el mismo 4 que muestra la pantalla no baja lo marcado antes.
        await Servicio().ActualizarCantidadesAsync(hojaId, usuarioId,
            new ActualizarCantidadesDisponiblesDto([new ActualizarCantidadRenglonDto(dto.Id, 4)]));
        Assert.Equal(46, (await db.RenglonesDocumentoVinculado.FindAsync(dto.Id))!.CantidadDisponible);
    }
}
