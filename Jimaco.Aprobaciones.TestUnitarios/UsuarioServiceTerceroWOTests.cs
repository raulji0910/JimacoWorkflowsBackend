using Jimaco.Aprobaciones.Modelo;
using Jimaco.Aprobaciones.Modelo.Entidades;
using Jimaco.Aprobaciones.Negocio.DTOs;
using Jimaco.Aprobaciones.Negocio.Servicios;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Jimaco.Aprobaciones.TestUnitarios;

/// <summary>
/// Usuario de WO + persona "Elaborado por" (2026-11-30): a Yazmín le faltaba el tercero y se enteró al
/// enviar la cotización. Ahora el modal busca la persona por nombre y no deja guardar el rol incompleto.
/// </summary>
public class UsuarioServiceTerceroWOTests
{
    private static AppDbContext Crear()
    {
        var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        db.Roles.AddRange(new Rol { Id = 801, Nombre = "Crea cotizaciones", PuedeCrearCotizaciones = true }, new Rol { Id = 802, Nombre = "Emisor de OC" });
        db.TercerosWO.AddRange(
            new TerceroWO { IdTerceroWO = 10899, Identificacion = "52275446", Nombre = "YAZMIN RENDON RODRIGUEZ" },
            new TerceroWO { IdTerceroWO = 9602, Identificacion = "1010127322", Nombre = "LAURA SOFIA HERNANDEZ CARO" });
        db.Usuarios.Add(new Usuario { Id = 805, Nombre = "Yazmin Rendon", Email = "compras@x.com", PasswordHash = "x", UsuarioWO = "YAZMIN RENDON" });
        db.UsuarioRoles.Add(new UsuarioRol { UsuarioId = 805, RolId = 802 });
        db.SaveChanges();
        return db;
    }

    [Fact]
    public async Task RolDeCotizacionesSinPersonaDeWO_NoDejaGuardar()
    {
        using var db = Crear();
        var servicio = new UsuarioService(db);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => servicio.ActualizarAsync(805,
            new ActualizarUsuarioDto("Yazmin Rendon", "compras@x.com", null, "YAZMIN RENDON", true, [801, 802]), 1));

        Assert.Contains("Elaborado por", ex.Message);
        Assert.DoesNotContain("el usuario de World Office", ex.Message);
    }

    [Fact]
    public async Task RolDeCotizacionesConLosDosDatos_GuardaYMuestraLaPersona()
    {
        using var db = Crear();
        var servicio = new UsuarioService(db);

        await servicio.ActualizarAsync(805, new ActualizarUsuarioDto("Yazmin Rendon", "compras@x.com", null, "YAZMIN RENDON", true, [801, 802], IdTerceroWO: 10899), 1);

        var yazmin = (await servicio.ListarAsync()).Single(u => u.Id == 805);
        Assert.Equal(10899, yazmin.IdTerceroWO);
        Assert.Equal("YAZMIN RENDON RODRIGUEZ", yazmin.TerceroWONombre);
        Assert.Equal("52275446", yazmin.TerceroWOIdentificacion);
    }

    [Fact]
    public async Task SinRolDeCotizaciones_NoExigeLaPersona()
    {
        using var db = Crear();

        await new UsuarioService(db).ActualizarAsync(805, new ActualizarUsuarioDto("Yazmin Rendon", "compras@x.com", null, "YAZMIN RENDON", true, [802]), 1);
    }

    [Fact]
    public async Task PersonaQueNoExisteEnWO_SeRechaza()
    {
        using var db = Crear();

        await Assert.ThrowsAsync<InvalidOperationException>(() => new UsuarioService(db).ActualizarAsync(805,
            new ActualizarUsuarioDto("Yazmin Rendon", "compras@x.com", null, "YAZMIN RENDON", true, [802], IdTerceroWO: 123456), 1));
    }

    [Fact]
    public async Task BuscarPersona_PorNombreOCedula()
    {
        using var db = Crear();
        var servicio = new UsuarioService(db);

        Assert.Equal(10899, Assert.Single(await servicio.BuscarTercerosWOAsync("yazmin rendon")).IdTerceroWO);
        Assert.Equal(9602, Assert.Single(await servicio.BuscarTercerosWOAsync("1010127")).IdTerceroWO);
        Assert.Empty(await servicio.BuscarTercerosWOAsync(" "));
    }
}
