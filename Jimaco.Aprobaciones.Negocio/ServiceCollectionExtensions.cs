using Jimaco.Aprobaciones.Negocio.Interfaces;
using Jimaco.Aprobaciones.Negocio.Servicios;
using Microsoft.Extensions.DependencyInjection;

namespace Jimaco.Aprobaciones.Negocio;

public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddNegocio(this IServiceCollection services)
    {
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton<IAlmacenamientoArchivos, AlmacenamientoArchivosDisco>();
        services.AddScoped<IEmailSender, SmtpEmailSender>();
        services.AddScoped<INotificacionService, NotificacionService>();
        services.AddScoped<IJwtGenerador, JwtGenerador>();
        services.AddScoped<IAuthService, AuthService>();
        services.AddScoped<IRolService, RolService>();
        services.AddScoped<IUsuarioService, UsuarioService>();
        services.AddScoped<ITipoDocumentoService, TipoDocumentoService>();
        services.AddScoped<IDefinicionFlujoService, DefinicionFlujoService>();
        services.AddScoped<IInstanciaDocumentoService, InstanciaDocumentoService>();
        services.AddScoped<IHojaAlistamientoService, HojaAlistamientoService>();
        services.AddScoped<ICuentasPorPagarService, CuentasPorPagarService>();
        services.AddScoped<IPagosService, PagosService>();
        services.AddScoped<IConciliacionService, ConciliacionService>();
        services.AddScoped<IFacturasProveedorService, FacturasProveedorService>();
        services.AddScoped<ICatalogoWOService, CatalogoWOService>();
        services.AddScoped<ICotizacionService, CotizacionService>();
        services.AddScoped<ICajaService, CajaService>();
        services.AddScoped<IConfiguracionDocumentosWOService, ConfiguracionDocumentosWOService>();
        services.AddScoped<IConfiguracionCuentasPorPagarService, ConfiguracionCuentasPorPagarService>();
        services.AddSingleton<IDocumentoPdfGenerador, DocumentoPdfGenerador>();
        return services;
    }
}
