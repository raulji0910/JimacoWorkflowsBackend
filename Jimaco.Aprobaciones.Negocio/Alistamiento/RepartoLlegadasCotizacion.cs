using Jimaco.Aprobaciones.Negocio.DTOs;

namespace Jimaco.Aprobaciones.Negocio.Alistamiento;

/// <summary>Una recepción real (renglón de RPJ, no anulada) que cruza un renglón de OC en World Office.</summary>
public sealed record RecepcionRpj(string NumeroRemisionProveedor, DateTime Fecha, decimal Cantidad);

/// <summary>
/// Un renglón de OC con las COT a las que pertenece (las del NúmDocumentoExterno de la OC, EN EL ORDEN
/// en que están escritas, ya normalizadas) y lo que le llegó por RPJ. <see cref="EsServicio"/> = flete,
/// cuenta de gasto… (en WO, "facturar negativos"): nunca se reporta como "fuera de la cotización".
/// </summary>
public sealed record RenglonOcLlegada(
    string NumeroOrdenCompra,
    DateTime FechaOrdenCompra,
    int IdRenglon,
    IReadOnlyList<string> Cotizaciones,
    string? Codigo,
    string Descripcion,
    decimal Cantidad,
    bool EsServicio,
    IReadOnlyList<RecepcionRpj> Recepciones);

/// <summary>
/// Llegadas por RPJ a las Hojas de Alistamiento (2026-12-15): reparte lo comprado y lo recibido de cada
/// renglón de OC entre las COT de esa OC, por código. Reglas acordadas con el usuario:
/// <list type="bullet">
/// <item>OC compartida por varias COT ("16215-16623"): se llena primero la COT que aparece primero en la
/// OC, hasta lo que pide, y lo que sobra pasa a la siguiente. Si no alcanza, a la última le falta y la
/// pantalla avisa que el resto sale de inventario.</item>
/// <item>Varias OC para la misma COT: se recorren por fecha de OC; lo que una ya cubrió no lo vuelve a
/// cubrir otra (nunca se pasa de lo pedido).</item>
/// <item>Código de la OC que la COT no tiene: no suma a ningún renglón; se informa aparte (reemplazo,
/// otra marca o número de COT equivocado en la OC — no se puede saber cuál).</item>
/// </list>
/// Pura (sin BD ni WO) para poder probarla; la usa el Sincronizador.
/// </summary>
public static class RepartoLlegadasCotizacion
{
    /// <param name="renglonesOc">Todos los renglones de las OC que nombran alguna de las COT involucradas.</param>
    /// <param name="pedidosPorCotizacion">Por COT (número normalizado): cantidad pedida por código (suma si el código se repite).</param>
    /// <param name="cotizacionesSolicitadas">Las COT cuyo resultado se quiere (las hojas pendientes).</param>
    public static IReadOnlyDictionary<string, LlegadasHojaInputDto> Repartir(
        IEnumerable<RenglonOcLlegada> renglonesOc,
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, decimal>> pedidosPorCotizacion,
        IEnumerable<string> cotizacionesSolicitadas,
        string prefijoCotizacion = "COT")
    {
        var porComprar = new Dictionary<(string Cot, string Codigo), decimal>();
        var porRecibir = new Dictionary<(string Cot, string Codigo), decimal>();
        foreach (var (cot, pedidos) in pedidosPorCotizacion)
            foreach (var (codigo, cantidad) in pedidos)
                porComprar[(cot, codigo)] = porRecibir[(cot, codigo)] = cantidad;

        var comprada = new Dictionary<(string, string), decimal>();
        var recibida = new Dictionary<(string, string), decimal>();
        var detalle = new Dictionary<(string, string), List<LlegadaRpjDto>>();
        var fuera = new Dictionary<string, List<ProductoFueraDeCotizacionDto>>();

        var ordenados = renglonesOc
            .OrderBy(r => r.FechaOrdenCompra)
            .ThenBy(r => decimal.TryParse(r.NumeroOrdenCompra, out var n) ? n : decimal.MaxValue)
            .ThenBy(r => r.IdRenglon);

        foreach (var r in ordenados)
        {
            if (string.IsNullOrWhiteSpace(r.Codigo) || r.Cantidad <= 0 && r.Recepciones.Count == 0) continue;
            var codigo = r.Codigo.Trim();

            var cots = r.Cotizaciones.Distinct().ToList();
            var conCodigo = cots.Where(c => porComprar.ContainsKey((c, codigo))).ToList();

            if (conCodigo.Count == 0)
            {
                if (r.EsServicio) continue;
                var recibidoOc = r.Recepciones.Sum(x => x.Cantidad);
                foreach (var cot in cots)
                {
                    if (!fuera.TryGetValue(cot, out var lista)) fuera[cot] = lista = [];
                    lista.Add(new ProductoFueraDeCotizacionDto(codigo, r.Descripcion, r.NumeroOrdenCompra, r.Cantidad, recibidoOc));
                }
                continue;
            }

            // Lo comprado: en el orden de las COT de la OC, hasta lo que cada una todavía no tiene comprado.
            var restante = Math.Max(0, r.Cantidad);
            foreach (var cot in conCodigo)
            {
                var clave = (cot, codigo);
                var dar = Math.Min(restante, porComprar[clave]);
                if (dar <= 0) continue;
                porComprar[clave] -= dar;
                comprada[clave] = comprada.GetValueOrDefault(clave) + dar;
                restante -= dar;
            }

            // Lo recibido: cada RPJ por fecha, con el mismo orden de COT.
            foreach (var recepcion in r.Recepciones.OrderBy(x => x.Fecha).ThenBy(x => x.NumeroRemisionProveedor))
            {
                var cantidad = recepcion.Cantidad;
                foreach (var cot in conCodigo)
                {
                    var clave = (cot, codigo);
                    var dar = Math.Min(cantidad, porRecibir[clave]);
                    if (dar <= 0) continue;
                    porRecibir[clave] -= dar;
                    recibida[clave] = recibida.GetValueOrDefault(clave) + dar;
                    if (!detalle.TryGetValue(clave, out var lista)) detalle[clave] = lista = [];
                    lista.Add(new LlegadaRpjDto(r.NumeroOrdenCompra, recepcion.NumeroRemisionProveedor, recepcion.Fecha, dar));
                    cantidad -= dar;
                }
            }
        }

        var resultado = new Dictionary<string, LlegadasHojaInputDto>();
        foreach (var cot in cotizacionesSolicitadas.Distinct())
        {
            if (!pedidosPorCotizacion.TryGetValue(cot, out var pedidos)) continue; // la COT no se encontró en WO
            var codigos = pedidos.Keys
                .Select(codigo => new LlegadaCodigoInputDto(
                    codigo,
                    comprada.GetValueOrDefault((cot, codigo)),
                    recibida.GetValueOrDefault((cot, codigo)),
                    detalle.TryGetValue((cot, codigo), out var d) ? d : []))
                .ToList();
            resultado[cot] = new LlegadasHojaInputDto(prefijoCotizacion, cot, codigos, fuera.TryGetValue(cot, out var f) ? f : []);
        }
        return resultado;
    }

    /// <summary>Números de COT escritos en el NúmDocumentoExterno de una OC ("16215-16623", "COT 16215"), en orden y sin ceros a la izquierda.</summary>
    public static List<string> CotizacionesDeOc(string? documentoExterno) =>
        System.Text.RegularExpressions.Regex.Matches(documentoExterno ?? "", @"\d+")
            .Select(m => Normalizar(m.Value))
            .Where(n => n != "0")
            .Distinct()
            .ToList();

    /// <summary>
    /// Las COT ligadas a una OC en nuestro sistema, en el orden en que la OC las nombra en su
    /// NúmDocumentoExterno (así se reparte una OC compartida); las que la OC no nombra van al final,
    /// por número. Solo las ligadas: un número del externo sin Hoja ligada no recibe nada.
    /// </summary>
    public static IReadOnlyList<string> OrdenarCotizacionesLigadas(string? documentoExterno, IEnumerable<string> ligadas)
    {
        var enExterno = CotizacionesDeOc(documentoExterno);
        return ligadas.Select(Normalizar).Distinct()
            .OrderBy(c => enExterno.IndexOf(c) is var i && i >= 0 ? i : int.MaxValue)
            .ThenBy(c => decimal.TryParse(c, out var n) ? n : decimal.MaxValue)
            .ToList();
    }

    public static string Normalizar(string numero)
    {
        var limpio = numero.Trim().TrimStart('0');
        return limpio.Length == 0 ? "0" : limpio;
    }
}
