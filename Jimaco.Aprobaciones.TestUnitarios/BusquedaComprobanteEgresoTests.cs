using Jimaco.Aprobaciones.Modelo;
using Jimaco.Aprobaciones.Modelo.Entidades;
using Jimaco.Aprobaciones.Negocio.Interfaces;
using Jimaco.Aprobaciones.Negocio.Servicios;
using Microsoft.EntityFrameworkCore;
using Moq;
using Xunit;

namespace Jimaco.Aprobaciones.TestUnitarios;

/// <summary>
/// CE no encontrado en WO (2026-11-30, caso OC Ferrealiados 1568 / CE 567): se sigue buscando — en
/// silencio los primeros minutos, después con aviso (un solo correo) — y se deja de buscar a los días.
/// </summary>
public class BusquedaComprobanteEgresoTests
{
    private sealed class Reloj : TimeProvider
    {
        public DateTime Ahora { get; set; } = new(2026, 11, 30, 15, 16, 0, DateTimeKind.Utc);
        public override DateTimeOffset GetUtcNow() => new(Ahora, TimeSpan.Zero);
    }

    private readonly AppDbContext db = new(new DbContextOptionsBuilder<AppDbContext>()
        .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
    private readonly Reloj reloj = new();
    private readonly Mock<INotificacionService> notificaciones = new();

    private InstanciaDocumentoService Servicio() => new(db, Mock.Of<IAlmacenamientoArchivos>(), notificaciones.Object, reloj);

    private async Task<int> PedirBusquedaAsync(DateTime? fechaSolicitud)
    {
        var instancia = new InstanciaDocumento
        {
            Id = 951, TipoDocumentoId = 1, DefinicionFlujoId = 1, CreadoPorUsuarioId = 1, PasoActualId = 77,
            Empresa = Empresa.Ferrealiados, NumeroReferencia = "1568",
            NumeroComprobanteEgresoSolicitado = "567", PendienteBusquedaComprobanteEgresoWO = true,
            FechaSolicitudComprobanteEgreso = fechaSolicitud
        };
        db.InstanciasDocumento.Add(instancia);
        await db.SaveChangesAsync();
        return instancia.Id;
    }

    private void VerificarCorreos(int veces) => notificaciones.Verify(n => n.NotificarConflictoComprobanteEgresoAsync(
        It.IsAny<int>(), It.IsAny<int>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Exactly(veces));

    [Fact]
    public async Task RecienPedido_NoEncontrado_SigueEnLaColaSinAviso()
    {
        var id = await PedirBusquedaAsync(reloj.Ahora);
        reloj.Ahora = reloj.Ahora.AddMinutes(10);

        await Servicio().ReportarConflictoComprobanteEgresoAsync(id, "No se encontró el comprobante de egreso 567.");

        var i = await db.InstanciasDocumento.SingleAsync();
        Assert.True(i.PendienteBusquedaComprobanteEgresoWO);
        Assert.Null(i.ConflictoComprobanteEgresoWO);
        VerificarCorreos(0);
    }

    [Fact]
    public async Task PasadaLaGracia_AvisaUnaSolaVez_YSigueBuscando()
    {
        var id = await PedirBusquedaAsync(reloj.Ahora);
        reloj.Ahora = reloj.Ahora.AddMinutes(40);
        await Servicio().ReportarConflictoComprobanteEgresoAsync(id, "No se encontró el comprobante de egreso 567.");
        reloj.Ahora = reloj.Ahora.AddMinutes(10);
        await Servicio().ReportarConflictoComprobanteEgresoAsync(id, "No se encontró el comprobante de egreso 567.");

        var i = await db.InstanciasDocumento.SingleAsync();
        Assert.True(i.PendienteBusquedaComprobanteEgresoWO);
        Assert.StartsWith("No se encontró el comprobante de egreso 567.", i.ConflictoComprobanteEgresoWO);
        Assert.Contains("Se sigue buscando", i.ConflictoComprobanteEgresoWO);
        VerificarCorreos(1);
    }

    [Fact]
    public async Task PasadoElLimite_DejaDeBuscar()
    {
        var id = await PedirBusquedaAsync(reloj.Ahora);
        reloj.Ahora = reloj.Ahora.AddDays(8);

        await Servicio().ReportarConflictoComprobanteEgresoAsync(id, "No se encontró el comprobante de egreso 567.");

        var i = await db.InstanciasDocumento.SingleAsync();
        Assert.False(i.PendienteBusquedaComprobanteEgresoWO);
        Assert.Equal("No se encontró el comprobante de egreso 567.", i.ConflictoComprobanteEgresoWO);
        VerificarCorreos(1);
    }

    [Fact]
    public async Task PedidoViejoSinFecha_ReglaAnterior_SaleDeLaCola()
    {
        var id = await PedirBusquedaAsync(null);

        await Servicio().ReportarConflictoComprobanteEgresoAsync(id, "No se encontró.");

        var i = await db.InstanciasDocumento.SingleAsync();
        Assert.False(i.PendienteBusquedaComprobanteEgresoWO);
        Assert.Equal("No se encontró.", i.ConflictoComprobanteEgresoWO);
    }
}
