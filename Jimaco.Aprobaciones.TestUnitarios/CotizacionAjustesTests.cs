using Jimaco.Aprobaciones.Modelo;
using Jimaco.Aprobaciones.Modelo.Entidades;
using Jimaco.Aprobaciones.Negocio.DTOs;
using Jimaco.Aprobaciones.Negocio.Interfaces;
using Jimaco.Aprobaciones.Negocio.Servicios;
using Microsoft.EntityFrameworkCore;
using Moq;
using Xunit;

namespace Jimaco.Aprobaciones.TestUnitarios;

/// <summary>
/// Ajustes de la cotización (2026-12-17): forma de pago y vencimiento como los propone WO al elegir el
/// cliente (ficha del tercero: forma de pago y plazo), y productos por código exacto para el pegado desde Excel.
/// </summary>
public class CotizacionAjustesTests
{
    private const int Vendedora = 1;

    private static AppDbContext CrearContexto()
    {
        var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        db.Roles.Add(new Rol { Id = 900, Nombre = "Crea cotizaciones", Activo = true, PuedeCrearCotizaciones = true });
        db.Usuarios.Add(new Usuario { Id = Vendedora, Nombre = "Laura", Email = "laura@x.com", PasswordHash = "x", UsuarioWO = "LAURA", IdTerceroWO = 9602 });
        db.UsuarioRoles.Add(new UsuarioRol { UsuarioId = Vendedora, RolId = 900 });
        db.FormasPagoWO.AddRange(new FormaPagoWO { IdFormaPagoWO = 1, Nombre = "Contado" }, new FormaPagoWO { IdFormaPagoWO = 2, Nombre = "Credito" });
        db.TercerosWO.AddRange(
            new TerceroWO { IdTerceroWO = 9250, Identificacion = "830129423", Nombre = "CENTRO FERRETERO MAFER SAS", Plazo = 45 },
            new TerceroWO { IdTerceroWO = 100, Identificacion = "1010", Nombre = "CLIENTE MOSTRADOR", Plazo = 0 },
            new TerceroWO { IdTerceroWO = 200, Identificacion = "2020", Nombre = "CLIENTE CONTADO PACTADO", IdFormaPagoWO = 1, Plazo = 30 },
            new TerceroWO { IdTerceroWO = 300, Identificacion = "3030", Nombre = "CLIENTE SIN DATOS" });
        db.BodegasWO.Add(new BodegaWO { IdBodegaWO = "Uno", Nombre = "Principal", Activa = true });
        db.ProductosWO.AddRange(
            new ProductoWO { IdInventarioWO = 10, Codigo = "PJ-10029", Descripcion = "TORNILLO HEXAGONAL", UnidadMedida = "Und.", Iva = 0.19m, Activo = true },
            new ProductoWO { IdInventarioWO = 11, Codigo = "15400801", Descripcion = "CAMION TRANSPORTE DE CARGA", UnidadMedida = "Und.", Iva = 0m, Activo = true },
            new ProductoWO { IdInventarioWO = 12, Codigo = "PJ-VIEJO", Descripcion = "DESCONTINUADO", UnidadMedida = "Und.", Iva = 0.19m, Activo = false });
        db.ExistenciasWO.Add(new ExistenciaWO { IdInventarioWO = 10, IdBodegaWO = "Uno", Existencia = 7 });
        db.SaveChanges();
        db.ChangeTracker.Clear();
        return db;
    }

    [Fact]
    public void FormaPagoSugerida_LaDeLaFicha_SiNoCreditoConPlazoYContadoSinPlazo()
    {
        List<FormaPagoWO> formas = [new() { IdFormaPagoWO = 1, Nombre = "Contado" }, new() { IdFormaPagoWO = 2, Nombre = "Crédito" }];

        Assert.Equal(1, CatalogoWOService.FormaPagoSugerida(1, 30, formas));   // la ficha manda aunque tenga plazo
        Assert.Equal(2, CatalogoWOService.FormaPagoSugerida(null, 45, formas)); // MAFER
        Assert.Equal(1, CatalogoWOService.FormaPagoSugerida(null, 0, formas));
        Assert.Equal(2, CatalogoWOService.FormaPagoSugerida(99, 45, formas));   // forma de la ficha que ya no existe
        Assert.Null(CatalogoWOService.FormaPagoSugerida(null, null, formas));   // aún no se conoce: no se propone nada
    }

    [Fact]
    public async Task BuscarClientes_TraePlazoYFormaDePagoSugerida()
    {
        using var db = CrearContexto();
        var servicio = new CatalogoWOService(db, TimeProvider.System);

        var mafer = Assert.Single(await servicio.BuscarClientesAsync("mafer", Vendedora));
        Assert.Equal(45, mafer.Plazo);
        Assert.Equal(2, mafer.IdFormaPagoSugerida);
        Assert.Equal(1, Assert.Single(await servicio.BuscarClientesAsync("mostrador", Vendedora)).IdFormaPagoSugerida);
        Assert.Equal(1, Assert.Single(await servicio.BuscarClientesAsync("pactado", Vendedora)).IdFormaPagoSugerida);
        var sinDatos = Assert.Single(await servicio.BuscarClientesAsync("sin datos", Vendedora));
        Assert.Null(sinDatos.Plazo);
        Assert.Null(sinDatos.IdFormaPagoSugerida);
    }

    [Fact]
    public async Task ProductosPorCodigo_ExactoSinImportarMayusculas_SinInactivosNiInexistentes()
    {
        using var db = CrearContexto();
        var servicio = new CatalogoWOService(db, TimeProvider.System);

        var productos = await servicio.BuscarProductosPorCodigoAsync([" pj-10029 ", "15400801", "PJ-VIEJO", "NO-EXISTE", "PJ-10029", "PJ-1"], Vendedora);

        Assert.Equal(["15400801", "PJ-10029"], productos.Select(p => p.Codigo));
        Assert.Equal(7, productos.Single(p => p.Codigo == "PJ-10029").ExistenciaTotal);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => servicio.BuscarProductosPorCodigoAsync(["PJ-10029"], 77));
    }

    [Theory]
    [InlineData(9250, 45)] // MAFER: el plazo de la ficha, no los 30 que mande la pantalla
    [InlineData(100, 0)]   // sin plazo: vence el mismo día, como en WO
    [InlineData(300, 30)]  // el catálogo aún no trae el plazo: queda lo que mandó la pantalla
    public async Task Vigencia_EsElPlazoDelCliente(int idTercero, int esperada)
    {
        using var db = CrearContexto();
        var servicio = new CotizacionService(db, TimeProvider.System);

        var cotizacion = await servicio.CrearAsync(new GuardarCotizacionDto(idTercero, null, 2, null, 30, null, [new(10, "Uno", 1, 5005, null)]), Vendedora);

        Assert.Equal(esperada, cotizacion.VigenciaDias);
    }

    [Fact]
    public async Task Vigencia_SeRecalculaAlEnviar_SiElPlazoCambioEnWO()
    {
        using var db = CrearContexto();
        var servicio = new CotizacionService(db, TimeProvider.System);
        var cotizacion = await servicio.CrearAsync(new GuardarCotizacionDto(9250, null, 2, null, 30, null, [new(10, "Uno", 1, 5005, null)]), Vendedora);
        db.ChangeTracker.Clear();
        var mafer = await db.TercerosWO.SingleAsync(t => t.IdTerceroWO == 9250);
        mafer.Plazo = 60;
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        var enviada = await servicio.EnviarAsync(cotizacion.Id, Vendedora);

        Assert.Equal(60, enviada.VigenciaDias);
    }

    [Fact]
    public async Task Terceros_UnSincronizadorAnteriorNoBorraPlazoNiFormaDePago()
    {
        using var db = CrearContexto();
        var servicio = new CuentasPorPagarService(db, Mock.Of<IInstanciaDocumentoService>(), Mock.Of<INotificacionService>(), TimeProvider.System);

        // Exe viejo: sin condiciones → se conservan las que había.
        await servicio.GuardarTercerosAsync([new(9250, "830129423", "CENTRO FERRETERO MAFER SAS"), new(200, "2020", "CLIENTE CONTADO PACTADO"), new(400, "4040", "NUEVO")]);
        db.ChangeTracker.Clear();
        var terceros = await db.TercerosWO.ToDictionaryAsync(t => t.IdTerceroWO);
        Assert.Equal(45, terceros[9250].Plazo);
        Assert.Equal(1, terceros[200].IdFormaPagoWO);
        Assert.Null(terceros[400].Plazo);
        Assert.Equal(3, terceros.Count);

        // Exe nuevo: manda la foto completa con condiciones.
        await servicio.GuardarTercerosAsync([new(9250, "830129423", "CENTRO FERRETERO MAFER SAS", null, 60), new(400, "4040", "NUEVO", 2, 15)]);
        db.ChangeTracker.Clear();
        terceros = await db.TercerosWO.ToDictionaryAsync(t => t.IdTerceroWO);
        Assert.Equal(60, terceros[9250].Plazo);
        Assert.Equal(15, terceros[400].Plazo);
        Assert.Equal(2, terceros[400].IdFormaPagoWO);
    }
}
