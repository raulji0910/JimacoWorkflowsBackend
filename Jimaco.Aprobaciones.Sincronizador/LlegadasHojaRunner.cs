using Dapper;
using Jimaco.Aprobaciones.Negocio.Alistamiento;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;

namespace Jimaco.Aprobaciones.Sincronizador;

/// <summary>
/// Llegadas por RPJ a las Hojas de Alistamiento (2026-12-15). Pedido real: Logística digitaba en la Hoja
/// lo que iba llegando y en bodega hacían la RPJ de lo mismo (doble trabajo). Ahora, por cada Hoja
/// todavía incompleta, se sigue en World Office (SOLO LECTURA): Hoja → las OC LIGADAS a ella en nuestro
/// sistema (botón "Ver OC"; una OC puede estar ligada a varias Hojas) → renglones de RPJ que cruzan cada renglón
/// de la OC ([Documentos Cruces] TipoRelacion 9, efecto -1, igual que en las facturas automáticas). El
/// reparto entre COT está en <see cref="RepartoLlegadasCotizacion"/>.
///
/// Corre dentro del pase normal del Sincronizador si <c>Alistamiento:LlegadasRpjActivo=true</c> (por
/// ahora solo Jimaco; la Api rechaza el endpoint a otras empresas), o suelto con
/// <c>--llegadas-ha</c> (para probar contra QA sin correr el resto del pase).
/// </summary>
public static class LlegadasHojaRunner
{
    private sealed record RenglonOcRow(int IdAsientoContable, decimal DocumentoNumero, DateTime Fecha, string? Externo,
        int Renglon, string? Codigo, string? Descripcion, decimal? Cantidad, bool EsServicio);
    private sealed record RecepcionRow(int RenglonOc, decimal DocumentoNumero, DateTime Fecha, decimal? Cantidad);
    private sealed record PedidoRow(decimal DocumentoNumero, string? Codigo, decimal? Cantidad);

    /// <summary>
    /// Modo suelto: <c>Jimaco.Aprobaciones.Sincronizador.exe --llegadas-ha</c>. Con <c>--simular</c> no
    /// cambia NADA en el sistema: solo lee WO y la Api y deja un CSV con lo que haría (para revisar antes
    /// de encender <c>Alistamiento:LlegadasRpjActivo</c> en producción).
    /// </summary>
    public static async Task<int> EjecutarAsync(IConfiguration config, bool simular = false)
    {
        string Requerido(string clave) => config[clave] ?? throw new InvalidOperationException($"Falta configurar {clave}.");
        void Log(string texto) => Console.WriteLine($"[{DateTime.Now:s}] {texto}");

        using var http = new HttpClient { BaseAddress = new Uri(Requerido("Jimaco:ApiBaseUrl")), Timeout = TimeSpan.FromMinutes(5) };
        // Sin X-Empresa = Jimaco (las llegadas por RPJ son solo de Jimaco por ahora).
        var api = new JimacoAprobacionesClient(http, Requerido("Jimaco:UsuarioServicio:Email"), Requerido("Jimaco:UsuarioServicio:Password"));
        try
        {
            await EjecutarFaseAsync(Requerido("WorldOffice:ConnectionString"), api, config, Log, simular: simular);
            return 0;
        }
        catch (Exception ex)
        {
            Log($"ERROR en llegadas por RPJ: {ex.Message}");
            return 1;
        }
    }

    public static async Task EjecutarFaseAsync(string connectionString, JimacoAprobacionesClient api, IConfiguration config, Action<string> log, CancellationToken ct = default, bool simular = false)
    {
        var prefijoOc = config["Alistamiento:PrefijoOrdenCompra"] ?? "OC";
        var prefijoRpj = config["Alistamiento:PrefijoRemisionProveedor"] ?? "RPJ";
        var prefijoCot = config["Alistamiento:PrefijoCotizacion"] ?? "COT";

        // Solo las Hojas INCOMPLETAS que todavía tienen algo por REMISIONAR (pedido del usuario, 2026-12-15):
        // una Hoja completa no tiene nada que sumar, y una ya remisionada toda salió al cliente — llenarla
        // con las RPJ solo dispararía avisos de "completa y remisionada" de algo ya despachado.
        HashSet<string> DeCotizacion(IEnumerable<(string Prefijo, string Numero)> lista) => lista
            .Where(p => string.Equals(p.Prefijo, prefijoCot, StringComparison.OrdinalIgnoreCase))
            .Select(p => RepartoLlegadasCotizacion.Normalizar(p.Numero))
            .ToHashSet();
        var incompletas = DeCotizacion((await api.ListarPendientesRefrescoAsync(ct)).Select(p => (p.PrefijoOrigen, p.NumeroReferencia)));
        var porRemisionar = DeCotizacion((await api.ListarPendientesRemisionAsync(ct)).Select(p => (p.PrefijoOrigen, p.NumeroReferencia)));
        var pendientes = incompletas.Intersect(porRemisionar).ToHashSet();
        log($"Llegadas por RPJ: {pendientes.Count} Hoja(s) incompleta(s) con algo por remisionar ({incompletas.Count - pendientes.Count} incompleta(s) ya remisionada(s) del todo se omiten).");
        if (pendientes.Count == 0) return;

        // Ajuste del usuario (2026-12-15): solo cuentan las OC LIGADAS a la Hoja en nuestro sistema (las
        // del botón "Ver OC"), no cualquier OC de WO cuyo NúmDocumentoExterno mencione el número de la COT.
        var ligadas = (await api.ListarOcsLigadasHojaAlistamientoAsync(ct))
            .Where(l => string.Equals(l.PrefijoOrigen, prefijoCot, StringComparison.OrdinalIgnoreCase)
                     && string.Equals(l.PrefijoOrdenCompra, prefijoOc, StringComparison.OrdinalIgnoreCase))
            .ToList();
        var cotsPorOc = ligadas
            .GroupBy(l => RepartoLlegadasCotizacion.Normalizar(l.NumeroOrdenCompra))
            .ToDictionary(g => g.Key, g => g.Select(l => RepartoLlegadasCotizacion.Normalizar(l.NumeroReferencia)).ToHashSet());
        // Las OC de las Hojas pendientes; y las otras Hojas ligadas a esas OC entran al reparto (una OC
        // compartida primero cubre a la COT que nombra primero, aunque esa Hoja ya esté completa).
        var ocsUsadas = cotsPorOc.Where(kv => kv.Value.Overlaps(pendientes)).Select(kv => kv.Key).ToHashSet();
        var involucradas = ocsUsadas.SelectMany(oc => cotsPorOc[oc]).ToHashSet();
        involucradas.UnionWith(pendientes);

        await using var conexion = new SqlConnection(connectionString);

        const string sqlOc = """
            SELECT a.IdAsientoContable, a.DocumentoNúmero AS DocumentoNumero, a.Fecha,
                   CAST(a.NúmDocumentoExterno AS nvarchar(300)) AS Externo,
                   m.Renglón AS Renglon, inv.CódigoInventario AS Codigo, inv.Descripción AS Descripcion, m.Cantidad,
                   CAST(CASE WHEN inv.SenFactNegativos = -1 THEN 1 ELSE 0 END AS bit) AS EsServicio
            FROM [CuentasContables - Asientos] a
            JOIN CCA_M_Inventarios m ON m.IdAsientoContable = a.IdAsientoContable
            LEFT JOIN Inventarios inv ON inv.IdInventario = m.IdInventario
            WHERE a.prefijo = @PrefijoOc AND a.senAnulado <> -1 AND a.DocumentoNúmero IN @Numeros;
            """;
        const string sqlRecepciones = """
            SELECT m.Renglón AS RenglonOc, x.DocumentoNúmero AS DocumentoNumero, x.Fecha, mx.Cantidad
            FROM [CuentasContables - Asientos] a
            JOIN CCA_M_Inventarios m ON m.IdAsientoContable = a.IdAsientoContable
            JOIN [Documentos Cruces] dc ON dc.DocOrigen = m.Renglón AND dc.TipoRelacion = 9 AND dc.Efecto = -1 AND dc.Renglon <> m.Renglón
            JOIN CCA_M_Inventarios mx ON mx.Renglón = dc.Renglon
            JOIN [CuentasContables - Asientos] x ON x.IdAsientoContable = mx.IdAsientoContable AND x.senAnulado <> -1 AND x.prefijo = @PrefijoRpj
            WHERE a.prefijo = @PrefijoOc AND a.senAnulado <> -1 AND a.DocumentoNúmero IN @Numeros;
            """;
        var renglonesOc = new List<RenglonOcRow>();
        var listaRecepciones = new List<RecepcionRow>();
        var numerosOc = ocsUsadas.Select(n => decimal.TryParse(n, out var v) ? v : -1).Where(v => v > 0).ToList();
        foreach (var tanda in numerosOc.Chunk(500))
        {
            var parametros = new { PrefijoOc = prefijoOc, PrefijoRpj = prefijoRpj, Numeros = tanda };
            renglonesOc.AddRange(await conexion.QueryAsync<RenglonOcRow>(new CommandDefinition(sqlOc, parametros, commandTimeout: 300, cancellationToken: ct)));
            listaRecepciones.AddRange(await conexion.QueryAsync<RecepcionRow>(new CommandDefinition(sqlRecepciones, parametros, commandTimeout: 300, cancellationToken: ct)));
        }
        var recepciones = listaRecepciones.ToLookup(r => r.RenglonOc);

        // Lo que pide cada COT involucrada, por código.
        var pedidos = new Dictionary<string, IReadOnlyDictionary<string, decimal>>();
        const string sqlCot = """
            SELECT a.DocumentoNúmero AS DocumentoNumero, inv.CódigoInventario AS Codigo, SUM(m.Cantidad) AS Cantidad
            FROM [CuentasContables - Asientos] a
            JOIN CCA_M_Inventarios m ON m.IdAsientoContable = a.IdAsientoContable
            LEFT JOIN Inventarios inv ON inv.IdInventario = m.IdInventario
            WHERE a.prefijo = @PrefijoCot AND a.senAnulado <> -1 AND a.DocumentoNúmero IN @Numeros
            GROUP BY a.DocumentoNúmero, inv.CódigoInventario;
            """;
        var numeros = involucradas.Select(n => decimal.TryParse(n, out var v) ? v : -1).Where(v => v > 0).ToList();
        foreach (var tanda in numeros.Chunk(500))
        {
            var filas = await conexion.QueryAsync<PedidoRow>(new CommandDefinition(sqlCot, new { PrefijoCot = prefijoCot, Numeros = tanda }, commandTimeout: 300, cancellationToken: ct));
            foreach (var cot in filas.GroupBy(f => f.DocumentoNumero.ToString("0")))
                pedidos[cot.Key] = cot.Where(f => !string.IsNullOrWhiteSpace(f.Codigo))
                    .GroupBy(f => f.Codigo!.Trim())
                    .ToDictionary(g => g.Key, g => g.Sum(f => f.Cantidad ?? 0));
        }

        var entrada = renglonesOc
            .Select(r => new RenglonOcLlegada(
                r.DocumentoNumero.ToString("0"),
                r.Fecha,
                r.Renglon,
                RepartoLlegadasCotizacion.OrdenarCotizacionesLigadas(r.Externo, cotsPorOc[r.DocumentoNumero.ToString("0")]),
                r.Codigo?.Trim(),
                r.Descripcion?.Trim() ?? "",
                r.Cantidad ?? 0,
                r.EsServicio,
                recepciones[r.Renglon]
                    .Select(x => new RecepcionRpj(x.DocumentoNumero.ToString("0"), x.Fecha, x.Cantidad ?? 0))
                    .ToList()))
            .ToList();

        var resultado = RepartoLlegadasCotizacion.Repartir(entrada, pedidos, pendientes, prefijoCot);
        log($"Llegadas por RPJ: {ocsUsadas.Count} OC, {entrada.Sum(r => r.Recepciones.Count)} renglón(es) de {prefijoRpj}, {resultado.Count} hoja(s) a actualizar.");

        if (simular)
        {
            EscribirSimulacion(resultado, pedidos, log);
            return;
        }

        int ok = 0, fallidas = 0;
        foreach (var (cot, dto) in resultado)
        {
            try
            {
                await api.AplicarLlegadasHojaAlistamientoAsync(dto, ct);
                ok++;
            }
            catch (Exception ex)
            {
                // Independiente por hoja: las demás siguen y esta se reintenta en la próxima corrida.
                fallidas++;
                log($"  ERROR aplicando llegadas a la Hoja {cot}: {ex.Message}");
            }
        }
        log($"Llegadas por RPJ: {ok} hoja(s) actualizada(s){(fallidas > 0 ? $", {fallidas} con error" : "")}.");
    }

    /// <summary>CSV (separado por ";", abre directo en Excel) con lo que se aplicaría a cada Hoja. No escribe nada en la Api.</summary>
    private static void EscribirSimulacion(IReadOnlyDictionary<string, Negocio.DTOs.LlegadasHojaInputDto> resultado,
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, decimal>> pedidos, Action<string> log)
    {
        static string Q(string? t) => "\"" + (t ?? "").Replace("\"", "'") + "\"";
        static string N(decimal d) => d.ToString("0.###", System.Globalization.CultureInfo.GetCultureInfo("es-CO"));
        var lineas = new List<string> { "COT;Codigo;Pedida;Comprada en OC;Llego por RPJ;Falta por llegar;Maximo de inventario;Estado;Detalle" };
        int cubiertos = 0, parciales = 0, sinOc = 0, llegados = 0;
        foreach (var (cot, dto) in resultado.OrderBy(kv => decimal.TryParse(kv.Key, out var n) ? n : 0))
        {
            foreach (var c in dto.Codigos.OrderBy(c => c.Codigo))
            {
                var pedida = pedidos.TryGetValue(cot, out var p) ? p.GetValueOrDefault(c.Codigo) : 0;
                var maximo = Math.Max(0, pedida - Math.Max(c.Comprada, c.Recibida));
                var falta = Math.Max(0, Math.Min(c.Comprada, pedida) - c.Recibida);
                var estado = c.Comprada <= 0 && c.Recibida <= 0 ? "Sin OC: todo manual"
                    : maximo <= 0 ? (falta <= 0 ? "Llego completo por RPJ" : "Cubierto por OC (campo bloqueado)")
                    : "OC no alcanza (manual parcial)";
                if (c.Comprada <= 0 && c.Recibida <= 0) sinOc++; else if (maximo <= 0) cubiertos++; else parciales++;
                if (c.Recibida > 0) llegados++;
                var detalle = string.Join(" | ", c.Detalle.Select(d => $"OC {d.NumeroOrdenCompra} RPJ {d.NumeroRemisionProveedor} {d.Fecha:yyyy-MM-dd} x{N(d.Cantidad)}"));
                lineas.Add($"{cot};{Q(c.Codigo)};{N(pedida)};{N(c.Comprada)};{N(c.Recibida)};{N(falta)};{N(maximo)};{estado};{Q(detalle)}");
            }
            foreach (var f in dto.FueraDeCotizacion)
                lineas.Add($"{cot};{Q(f.Codigo)};0;{N(f.Comprada)};{N(f.Recibida)};0;0;Producto de la OC que NO esta en la COT;{Q($"OC {f.NumeroOrdenCompra}: {f.Descripcion}")}");
        }
        var archivo = Path.Combine(AppContext.BaseDirectory, $"simulacion-llegadas-{DateTime.Now:yyyyMMdd-HHmm}.csv");
        File.WriteAllLines(archivo, lineas, new System.Text.UTF8Encoding(true));
        log($"SIMULACION (no se cambio nada): {resultado.Count} hoja(s); por producto: {cubiertos} cubiertos por OC, {parciales} con OC que no alcanza, {sinOc} sin OC, {llegados} con algo llegado por RPJ.");
        log($"Reporte: {archivo}");
    }
}
