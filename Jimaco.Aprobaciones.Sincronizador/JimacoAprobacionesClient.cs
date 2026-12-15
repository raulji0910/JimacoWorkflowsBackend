using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Jimaco.Aprobaciones.Negocio.DTOs;

namespace Jimaco.Aprobaciones.Sincronizador;

/// <summary>
/// Cliente HTTP contra la API pública de Jimaco Aprobaciones — el mismo <c>POST /api/documentos</c>
/// que usa el formulario manual del frontend. El Sincronizador no tiene ningún atajo especial ni
/// endpoint propio: entra por la puerta de siempre, autenticado como un usuario de servicio normal
/// (ver Usuarios en el admin), para no duplicar reglas de negocio del lado de la API.
/// </summary>
public class JimacoAprobacionesClient(HttpClient http, string email, string password)
{
    private static readonly JsonSerializerOptions JsonOpciones = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
    };

    private string? _token;
    private DateTimeOffset _tokenExpira = DateTimeOffset.MinValue;

    public async Task<InstanciaDocumentoDetalleDto> CrearDocumentoAsync(CrearInstanciaDocumentoDto dto, CancellationToken ct = default)
    {
        await AsegurarTokenAsync(ct);

        using var request = new HttpRequestMessage(HttpMethod.Post, "api/documentos")
        {
            Content = JsonContent.Create(dto, options: JsonOpciones)
        };
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", _token);

        using var response = await http.SendAsync(request, ct);
        await LanzarSiErrorAsync(response, ct);

        return (await response.Content.ReadFromJsonAsync<InstanciaDocumentoDetalleDto>(JsonOpciones, ct))!;
    }

    public async Task<IReadOnlyList<TipoDocumentoDto>> ListarTiposDocumentoAsync(CancellationToken ct = default)
    {
        await AsegurarTokenAsync(ct);

        using var request = new HttpRequestMessage(HttpMethod.Get, "api/tiposdocumento");
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", _token);

        using var response = await http.SendAsync(request, ct);
        await LanzarSiErrorAsync(response, ct);

        return (await response.Content.ReadFromJsonAsync<IReadOnlyList<TipoDocumentoDto>>(JsonOpciones, ct))!;
    }

    public async Task<IReadOnlyList<PendienteEscrituraWODto>> ListarPendientesEscrituraWOAsync(CancellationToken ct = default)
    {
        await AsegurarTokenAsync(ct);

        using var request = new HttpRequestMessage(HttpMethod.Get, "api/sincronizacion/pendientes-wo");
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", _token);

        using var response = await http.SendAsync(request, ct);
        await LanzarSiErrorAsync(response, ct);

        return (await response.Content.ReadFromJsonAsync<IReadOnlyList<PendienteEscrituraWODto>>(JsonOpciones, ct))!;
    }

    public async Task ConfirmarEscrituraWOAsync(int instanciaDocumentoId, CancellationToken ct = default)
    {
        await AsegurarTokenAsync(ct);

        using var request = new HttpRequestMessage(HttpMethod.Post, $"api/sincronizacion/pendientes-wo/{instanciaDocumentoId}/confirmar");
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", _token);

        using var response = await http.SendAsync(request, ct);
        await LanzarSiErrorAsync(response, ct);
    }

    public async Task ReportarConflictoWOAsync(int instanciaDocumentoId, string mensaje, CancellationToken ct = default)
    {
        await AsegurarTokenAsync(ct);

        using var request = new HttpRequestMessage(HttpMethod.Post, $"api/sincronizacion/pendientes-wo/{instanciaDocumentoId}/conflicto")
        {
            Content = JsonContent.Create(new ReportarConflictoWODto(mensaje), options: JsonOpciones)
        };
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", _token);

        using var response = await http.SendAsync(request, ct);
        await LanzarSiErrorAsync(response, ct);
    }

    public async Task<IReadOnlyList<PendienteComprobanteEgresoDto>> ListarPendientesComprobanteEgresoAsync(CancellationToken ct = default)
    {
        await AsegurarTokenAsync(ct);

        using var request = new HttpRequestMessage(HttpMethod.Get, "api/sincronizacion/pendientes-comprobante-egreso");
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", _token);

        using var response = await http.SendAsync(request, ct);
        await LanzarSiErrorAsync(response, ct);

        return (await response.Content.ReadFromJsonAsync<IReadOnlyList<PendienteComprobanteEgresoDto>>(JsonOpciones, ct))!;
    }

    public async Task AdjuntarComprobanteEgresoAsync(int instanciaDocumentoId, ComprobanteEgresoEncontradoDto dto, CancellationToken ct = default)
    {
        await AsegurarTokenAsync(ct);

        using var request = new HttpRequestMessage(HttpMethod.Post, $"api/sincronizacion/pendientes-comprobante-egreso/{instanciaDocumentoId}/encontrado")
        {
            Content = JsonContent.Create(dto, options: JsonOpciones)
        };
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", _token);

        using var response = await http.SendAsync(request, ct);
        await LanzarSiErrorAsync(response, ct);
    }

    public async Task ReportarConflictoComprobanteEgresoAsync(int instanciaDocumentoId, string mensaje, CancellationToken ct = default)
    {
        await AsegurarTokenAsync(ct);

        using var request = new HttpRequestMessage(HttpMethod.Post, $"api/sincronizacion/pendientes-comprobante-egreso/{instanciaDocumentoId}/conflicto")
        {
            Content = JsonContent.Create(new ReportarConflictoWODto(mensaje), options: JsonOpciones)
        };
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", _token);

        using var response = await http.SendAsync(request, ct);
        await LanzarSiErrorAsync(response, ct);
    }

    public async Task EnviarCuentasPorPagarAsync(FotoCuentasPorPagarDto foto, CancellationToken ct = default)
    {
        await AsegurarTokenAsync(ct);

        using var request = new HttpRequestMessage(HttpMethod.Post, "api/sincronizacion/cuentas-por-pagar")
        {
            Content = JsonContent.Create(foto, options: JsonOpciones)
        };
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", _token);

        using var response = await http.SendAsync(request, ct);
        await LanzarSiErrorAsync(response, ct);
    }

    /// <summary>Cuándo se mandó por última vez el catálogo de terceros (null = nunca).</summary>
    public async Task<DateTime?> ObtenerFechaCorteTercerosAsync(CancellationToken ct = default)
    {
        await AsegurarTokenAsync(ct);

        using var request = new HttpRequestMessage(HttpMethod.Get, "api/sincronizacion/terceros/estado");
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", _token);

        using var response = await http.SendAsync(request, ct);
        await LanzarSiErrorAsync(response, ct);

        var texto = (await response.Content.ReadAsStringAsync(ct)).Trim();
        return string.IsNullOrEmpty(texto) || texto == "null" ? null : System.Text.Json.JsonSerializer.Deserialize<DateTime?>(texto, JsonOpciones);
    }

    public async Task EnviarTercerosAsync(IReadOnlyList<TerceroWOInputDto> terceros, CancellationToken ct = default)
    {
        await AsegurarTokenAsync(ct);

        using var request = new HttpRequestMessage(HttpMethod.Post, "api/sincronizacion/terceros")
        {
            Content = JsonContent.Create(terceros, options: JsonOpciones)
        };
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", _token);

        using var response = await http.SendAsync(request, ct);
        await LanzarSiErrorAsync(response, ct);
    }

    /// <summary>Prefijo del CE y si se crean (2026-11-11) — lo maneja un administrador desde la página.</summary>
    public async Task<ConfiguracionCuentasPorPagarDto> ObtenerConfiguracionCEAsync(CancellationToken ct = default)
    {
        await AsegurarTokenAsync(ct);

        using var request = new HttpRequestMessage(HttpMethod.Get, "api/sincronizacion/pagos-proveedor/configuracion-ce");
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", _token);

        using var response = await http.SendAsync(request, ct);
        await LanzarSiErrorAsync(response, ct);

        return (await response.Content.ReadFromJsonAsync<ConfiguracionCuentasPorPagarDto>(JsonOpciones, ct))!;
    }

    public async Task<IReadOnlyList<PendienteCreacionCEDto>> ListarPendientesCreacionCEAsync(CancellationToken ct = default)
    {
        await AsegurarTokenAsync(ct);

        using var request = new HttpRequestMessage(HttpMethod.Get, "api/sincronizacion/pagos-proveedor/pendientes-ce");
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", _token);

        using var response = await http.SendAsync(request, ct);
        await LanzarSiErrorAsync(response, ct);

        return (await response.Content.ReadFromJsonAsync<IReadOnlyList<PendienteCreacionCEDto>>(JsonOpciones, ct))!;
    }

    public async Task ConfirmarCECreadoAsync(int instanciaDocumentoId, CECreadoDto dto, CancellationToken ct = default)
    {
        await AsegurarTokenAsync(ct);

        using var request = new HttpRequestMessage(HttpMethod.Post, $"api/sincronizacion/pagos-proveedor/{instanciaDocumentoId}/ce-creado")
        {
            Content = JsonContent.Create(dto, options: JsonOpciones)
        };
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", _token);

        using var response = await http.SendAsync(request, ct);
        await LanzarSiErrorAsync(response, ct);
    }

    public async Task ReportarConflictoCreacionCEAsync(int instanciaDocumentoId, string mensaje, CancellationToken ct = default)
    {
        await AsegurarTokenAsync(ct);

        using var request = new HttpRequestMessage(HttpMethod.Post, $"api/sincronizacion/pagos-proveedor/{instanciaDocumentoId}/conflicto")
        {
            Content = JsonContent.Create(new ReportarConflictoWODto(mensaje), options: JsonOpciones)
        };
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", _token);

        using var response = await http.SendAsync(request, ct);
        await LanzarSiErrorAsync(response, ct);
    }

    public async Task<IReadOnlyList<PendienteRemisionDto>> ListarPendientesRemisionAsync(CancellationToken ct = default)
    {
        await AsegurarTokenAsync(ct);

        using var request = new HttpRequestMessage(HttpMethod.Get, "api/sincronizacion/pendientes-remision");
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", _token);

        using var response = await http.SendAsync(request, ct);
        await LanzarSiErrorAsync(response, ct);

        return (await response.Content.ReadFromJsonAsync<IReadOnlyList<PendienteRemisionDto>>(JsonOpciones, ct))!;
    }

    public async Task MarcarRemisionadaAsync(MarcarRemisionadaDto dto, CancellationToken ct = default)
    {
        await AsegurarTokenAsync(ct);

        using var request = new HttpRequestMessage(HttpMethod.Post, "api/sincronizacion/pendientes-remision/marcar")
        {
            Content = JsonContent.Create(dto, options: JsonOpciones)
        };
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", _token);

        using var response = await http.SendAsync(request, ct);
        await LanzarSiErrorAsync(response, ct);
    }

    public async Task<IReadOnlyList<PendienteRefrescoDto>> ListarPendientesRefrescoAsync(CancellationToken ct = default)
    {
        await AsegurarTokenAsync(ct);

        using var request = new HttpRequestMessage(HttpMethod.Get, "api/sincronizacion/hojas-alistamiento/pendientes-refresco");
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", _token);

        using var response = await http.SendAsync(request, ct);
        await LanzarSiErrorAsync(response, ct);

        return (await response.Content.ReadFromJsonAsync<IReadOnlyList<PendienteRefrescoDto>>(JsonOpciones, ct))!;
    }

    public async Task RefrescarHojaAlistamientoAsync(DocumentoVinculadoInputDto dto, CancellationToken ct = default)
    {
        await AsegurarTokenAsync(ct);

        using var request = new HttpRequestMessage(HttpMethod.Post, "api/sincronizacion/hojas-alistamiento/refrescar")
        {
            Content = JsonContent.Create(dto, options: JsonOpciones)
        };
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", _token);

        using var response = await http.SendAsync(request, ct);
        await LanzarSiErrorAsync(response, ct);
    }

    /// <summary>Llegadas por RPJ de una Hoja de Alistamiento (2026-12-15).</summary>
    public async Task<IReadOnlyList<OcLigadaHojaDto>> ListarOcsLigadasHojaAlistamientoAsync(CancellationToken ct = default)
    {
        await AsegurarTokenAsync(ct);

        using var request = new HttpRequestMessage(HttpMethod.Get, "api/sincronizacion/hojas-alistamiento/ocs-ligadas");
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", _token);

        using var response = await http.SendAsync(request, ct);
        await LanzarSiErrorAsync(response, ct);

        return (await response.Content.ReadFromJsonAsync<IReadOnlyList<OcLigadaHojaDto>>(JsonOpciones, ct))!;
    }

    public async Task AplicarLlegadasHojaAlistamientoAsync(LlegadasHojaInputDto dto, CancellationToken ct = default)
    {
        await AsegurarTokenAsync(ct);

        using var request = new HttpRequestMessage(HttpMethod.Post, "api/sincronizacion/hojas-alistamiento/llegadas")
        {
            Content = JsonContent.Create(dto, options: JsonOpciones)
        };
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", _token);

        using var response = await http.SendAsync(request, ct);
        await LanzarSiErrorAsync(response, ct);
    }

    public async Task CrearHojaAlistamientoSinOcAsync(DocumentoVinculadoInputDto dto, CancellationToken ct = default)
    {
        await AsegurarTokenAsync(ct);

        using var request = new HttpRequestMessage(HttpMethod.Post, "api/sincronizacion/hojas-alistamiento/crear-sin-oc")
        {
            Content = JsonContent.Create(dto, options: JsonOpciones)
        };
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", _token);

        using var response = await http.SendAsync(request, ct);
        await LanzarSiErrorAsync(response, ct);
    }

    // ---- Conciliación de facturas de proveedor (2026-11-24, modo --conciliacion) ----

    public Task<RegistroFacturasResultadoDto> RegistrarFacturasConciliacionAsync(IReadOnlyList<FacturaXmlEntradaDto> facturas, CancellationToken ct = default) =>
        PostarAsync<RegistroFacturasResultadoDto>("api/sincronizacion/conciliacion/facturas", facturas, ct);

    public Task<SincronizacionOrdenesResultadoDto> SincronizarOrdenesConciliacionAsync(IReadOnlyList<OrdenCompraEntradaDto> ordenes, CancellationToken ct = default) =>
        PostarAsync<SincronizacionOrdenesResultadoDto>("api/sincronizacion/conciliacion/ordenes", ordenes, ct);

    public Task<SincronizacionFacturasCompraResultadoDto> SincronizarFacturasCompraConciliacionAsync(SincronizacionFacturasCompraEntradaDto entrada, CancellationToken ct = default) =>
        PostarAsync<SincronizacionFacturasCompraResultadoDto>("api/sincronizacion/conciliacion/facturas-compra", entrada, ct);

    // ---- Facturas de proveedor automáticas (2026-12-04): remisiones de proveedor (RPJ) ----

    public Task<SincronizacionRemisionesResultadoDto> SincronizarRemisionesProveedorAsync(IReadOnlyList<RemisionProveedorEntradaDto> remisiones, CancellationToken ct = default) =>
        PostarAsync<SincronizacionRemisionesResultadoDto>("api/sincronizacion/conciliacion/remisiones-proveedor", remisiones, ct);

    public Task<DepuracionRemisionesResultadoDto> DepurarRemisionesProveedorAsync(DepuracionRemisionesEntradaDto entrada, CancellationToken ct = default) =>
        PostarAsync<DepuracionRemisionesResultadoDto>("api/sincronizacion/conciliacion/remisiones-proveedor/depurar", entrada, ct);

    // ---- FCJ de gasto (2026-12-09): productos de servicio y fichas de proveedores ----

    public async Task<NecesidadesCatalogoGastoDto> NecesidadesCatalogoGastoAsync(CancellationToken ct = default)
    {
        await AsegurarTokenAsync(ct);
        using var request = new HttpRequestMessage(HttpMethod.Get, "api/sincronizacion/facturas-proveedor/gastos/necesidades");
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", _token);
        using var response = await http.SendAsync(request, ct);
        await LanzarSiErrorAsync(response, ct);
        return (await response.Content.ReadFromJsonAsync<NecesidadesCatalogoGastoDto>(JsonOpciones, ct))!;
    }

    public Task<CatalogoGastoResultadoDto> SincronizarCatalogoGastoAsync(CatalogoGastoEntradaDto entrada, CancellationToken ct = default) =>
        PostarAsync<CatalogoGastoResultadoDto>("api/sincronizacion/facturas-proveedor/gastos/catalogo", entrada, ct);

    // ---- Catálogo de WO para crear documentos desde el portal (2026-11-25, modo --documentos) ----

    public async Task<EstadoCatalogoWODto> ObtenerEstadoCatalogoWOAsync(CancellationToken ct = default)
    {
        await AsegurarTokenAsync(ct);
        using var request = new HttpRequestMessage(HttpMethod.Get, "api/sincronizacion/documentos-wo/estado-catalogo");
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", _token);
        using var response = await http.SendAsync(request, ct);
        await LanzarSiErrorAsync(response, ct);
        return (await response.Content.ReadFromJsonAsync<EstadoCatalogoWODto>(JsonOpciones, ct))!;
    }

    public Task<int> EnviarProductosWOAsync(IReadOnlyList<ProductoWOInputDto> productos, CancellationToken ct = default) =>
        PostarAsync<int>("api/sincronizacion/documentos-wo/productos", productos, ct);

    public Task<int> EnviarExistenciasWOAsync(IReadOnlyList<ExistenciaWOInputDto> existencias, CancellationToken ct = default) =>
        PostarAsync<int>("api/sincronizacion/documentos-wo/existencias", existencias, ct);

    public async Task<ConfiguracionDocumentosWODto> ObtenerConfiguracionDocumentosWOAsync(CancellationToken ct = default)
    {
        await AsegurarTokenAsync(ct);
        using var request = new HttpRequestMessage(HttpMethod.Get, "api/sincronizacion/documentos-wo/configuracion");
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", _token);
        using var response = await http.SendAsync(request, ct);
        await LanzarSiErrorAsync(response, ct);
        return (await response.Content.ReadFromJsonAsync<ConfiguracionDocumentosWODto>(JsonOpciones, ct))!;
    }

    public async Task<IReadOnlyList<PendienteCreacionCotizacionDto>> ListarCotizacionesPendientesAsync(CancellationToken ct = default)
    {
        await AsegurarTokenAsync(ct);
        using var request = new HttpRequestMessage(HttpMethod.Get, "api/sincronizacion/documentos-wo/cotizaciones-pendientes");
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", _token);
        using var response = await http.SendAsync(request, ct);
        await LanzarSiErrorAsync(response, ct);
        return (await response.Content.ReadFromJsonAsync<IReadOnlyList<PendienteCreacionCotizacionDto>>(JsonOpciones, ct))!;
    }

    // ---- Facturas de proveedor automáticas, fase 2 (2026-12-07): FCJ aprobadas → WO ----

    public async Task<PendientesFacturasCompraDto> ListarFacturasCompraPendientesAsync(CancellationToken ct = default)
    {
        await AsegurarTokenAsync(ct);
        using var request = new HttpRequestMessage(HttpMethod.Get, "api/sincronizacion/facturas-proveedor/pendientes");
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", _token);
        using var response = await http.SendAsync(request, ct);
        await LanzarSiErrorAsync(response, ct);
        return (await response.Content.ReadFromJsonAsync<PendientesFacturasCompraDto>(JsonOpciones, ct))!;
    }

    public async Task ConfirmarFacturaCompraCreadaAsync(int creacionId, FacturaCompraCreadaDto dto, CancellationToken ct = default) =>
        await EnviarSinRespuestaAsync($"api/sincronizacion/facturas-proveedor/{creacionId}/creada", dto, ct);

    public async Task ReportarErrorFacturaCompraAsync(int creacionId, string mensaje, CancellationToken ct = default) =>
        await EnviarSinRespuestaAsync($"api/sincronizacion/facturas-proveedor/{creacionId}/error", new ErrorCreacionFacturaCompraDto(mensaje), ct);

    public async Task ConfirmarCotizacionCreadaAsync(int cotizacionId, CotizacionCreadaDto dto, CancellationToken ct = default) =>
        await EnviarSinRespuestaAsync($"api/sincronizacion/documentos-wo/cotizaciones/{cotizacionId}/creada", dto, ct);

    public async Task ReportarErrorCotizacionAsync(int cotizacionId, string mensaje, CancellationToken ct = default) =>
        await EnviarSinRespuestaAsync($"api/sincronizacion/documentos-wo/cotizaciones/{cotizacionId}/error", new ReportarConflictoWODto(mensaje), ct);

    private async Task EnviarSinRespuestaAsync(string ruta, object cuerpo, CancellationToken ct)
    {
        await AsegurarTokenAsync(ct);
        using var request = new HttpRequestMessage(HttpMethod.Post, ruta)
        {
            Content = JsonContent.Create(cuerpo, cuerpo.GetType(), options: JsonOpciones)
        };
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", _token);
        using var response = await http.SendAsync(request, ct);
        await LanzarSiErrorAsync(response, ct);
    }

    public async Task EnviarCatalogosWOAsync(CatalogosWOInputDto catalogos, CancellationToken ct = default)
    {
        await AsegurarTokenAsync(ct);
        using var request = new HttpRequestMessage(HttpMethod.Post, "api/sincronizacion/documentos-wo/catalogos")
        {
            Content = JsonContent.Create(catalogos, options: JsonOpciones)
        };
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", _token);
        using var response = await http.SendAsync(request, ct);
        await LanzarSiErrorAsync(response, ct);
    }

    private async Task<T> PostarAsync<T>(string ruta, object cuerpo, CancellationToken ct)
    {
        await AsegurarTokenAsync(ct);

        using var request = new HttpRequestMessage(HttpMethod.Post, ruta)
        {
            Content = JsonContent.Create(cuerpo, cuerpo.GetType(), options: JsonOpciones)
        };
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", _token);

        using var response = await http.SendAsync(request, ct);
        await LanzarSiErrorAsync(response, ct);
        return (await response.Content.ReadFromJsonAsync<T>(JsonOpciones, ct))!;
    }

    private async Task AsegurarTokenAsync(CancellationToken ct)
    {
        // Un margen de 1 minuto antes de que expire, para no arrancar una petición con un token
        // que vence a mitad de camino.
        if (_token is not null && DateTimeOffset.UtcNow < _tokenExpira.AddMinutes(-1))
            return;

        using var response = await http.PostAsJsonAsync("api/auth/login", new LoginRequestDto(email, password), JsonOpciones, ct);
        await LanzarSiErrorAsync(response, ct);

        var login = (await response.Content.ReadFromJsonAsync<LoginResponseDto>(JsonOpciones, ct))!;
        _token = login.Token;
        _tokenExpira = ObtenerExpiracion(login.Token);
    }

    // El token ya trae su propia fecha de expiración (claim "exp") — la leemos de ahí en vez de
    // hardcodear la duración configurada del lado de la Api, así nunca se desincroniza.
    private static DateTimeOffset ObtenerExpiracion(string token)
    {
        try
        {
            var payload = token.Split('.')[1];
            var base64 = payload.Replace('-', '+').Replace('_', '/').PadRight(payload.Length + (4 - payload.Length % 4) % 4, '=');
            var json = System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(base64));
            using var doc = JsonDocument.Parse(json);
            var exp = doc.RootElement.GetProperty("exp").GetInt64();
            return DateTimeOffset.FromUnixTimeSeconds(exp);
        }
        catch
        {
            // Si algo raro pasa parseando el JWT, forzamos a re-loguear en la próxima llamada
            // en vez de asumir una expiración larga.
            return DateTimeOffset.UtcNow;
        }
    }

    private static async Task LanzarSiErrorAsync(HttpResponseMessage response, CancellationToken ct)
    {
        if (response.IsSuccessStatusCode) return;

        var cuerpo = await response.Content.ReadAsStringAsync(ct);
        throw new InvalidOperationException($"{(int)response.StatusCode} {response.ReasonPhrase} — {cuerpo}");
    }
}
