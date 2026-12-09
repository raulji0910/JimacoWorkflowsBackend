using Jimaco.Aprobaciones.Negocio.Conciliacion;

namespace Jimaco.Aprobaciones.Negocio.FacturasProveedor;

// ---------------------------------------------------------------------------------------------
// Facturas de proveedor automáticas (2026-12-04) — el cruce XML ↔ remisiones de proveedor (RPJ) ↔ OC
// y la FCJ que el sistema propone. Lógica pura (sin BD) para poder probarla y para comparar, en la
// fase 1, contra lo que de verdad grabó Contabilidad en WO.
//
// Reglas sacadas del backtest de 2.097 FCJ jul–nov (memoria project_jimaco_facturas_proveedor_auto):
//  - Renglones, IVA y cuentas: los de la RPJ (cada renglón de RPJ se factura completo, una vez).
//  - Retención en la fuente: desde 10 UVT; si el proveedor SIEMPRE la tuvo, a su tarifa; si NUNCA, no;
//    si es mixto o nuevo, se calcula con la tarifa general y queda para revisar (acierta 99,2 %).
//  - ReteICA: Terceros.AplicaReteIca + TarifaIca (corregida: en WO quedaron 11 ‰ por 11,04 y 7 ‰ por 6,9)
//    desde 27 UVT (acierta 98,1 %).
//  - Cuenta: la OC se pagó con un giro de caja menor → CAJA GENERAL (contado); si no → PROVEEDORES.
//  - Si el XML trae retenciones distintas a las calculadas → revisar.
// ---------------------------------------------------------------------------------------------

public sealed record RenglonRemision(
    int IdRenglonWO,
    string? Codigo,
    string Descripcion,
    decimal Cantidad,
    decimal ValorUnitario,
    decimal PorcentajeIva,
    string? CuentaInventario,
    string? CuentaIva,
    int? NumeroOrdenCompra,
    int? IdAsientoFacturaCompra,
    int? FormaPagoOrdenCompra = null,
    decimal? CantidadOrdenCompra = null,
    decimal? ValorUnitarioOrdenCompra = null)
{
    public decimal Base => Math.Round(Cantidad * ValorUnitario, 2, MidpointRounding.AwayFromZero);

    /// <summary>Lo recibido valorado al precio de la OC (sin OC = al precio de la remisión).</summary>
    public decimal BaseSegunOc => Math.Round(Cantidad * (ValorUnitarioOrdenCompra ?? ValorUnitario), 2, MidpointRounding.AwayFromZero);
}

public sealed record RemisionProveedor(
    int IdAsientoContable,
    int Numero,
    DateOnly Fecha,
    string NitProveedor,
    string NombreProveedor,
    bool AplicaReteIca,
    decimal TarifaIca,
    bool Anulada,
    IReadOnlyList<RenglonRemision> Renglones)
{
    public IReadOnlyList<RenglonRemision> Pendientes => Renglones.Where(r => r.IdAsientoFacturaCompra is null).ToList();
}

/// <summary>Una FCJ ya grabada en WO, con su asiento (FormaPago null = sin datos contables).</summary>
public sealed record FacturaCompraRegistrada(
    int IdAsientoContable,
    int Numero,
    DateOnly Fecha,
    string NitProveedor,
    string? DocumentoExterno,
    int? FormaPago,
    decimal Base,
    decimal Iva,
    decimal ReteFuente,
    decimal TasaReteFuente,
    string? CuentaReteFuente,
    decimal ReteIca,
    decimal ReteIva,
    decimal ValorCaja,
    decimal ValorProveedores)
{
    public bool TieneDatosContables => FormaPago is not null;

    public bool CorrespondeA(FacturaElectronica factura)
        => new FacturaCompraConciliable(IdAsientoContable, Numero, Fecha, NitProveedor, "", DocumentoExterno, null).CorrespondeA(factura);
}

public sealed record FacturaXml(int FacturaId, FacturaElectronica Factura);

public sealed record ReglasFacturasProveedor(
    decimal ToleranciaPesos = 1000m,
    decimal ValorUvt = 52374m,
    decimal UmbralReteFuenteUvt = 10m,
    decimal UmbralReteIcaUvt = 27m,
    decimal TarifaReteFuente = 2.5m,
    int DiasAntes = 120,
    int DiasDespues = 45,
    int HistorialDias = 365,
    // Tope de una OC que se paga con un giro de caja menor (CajaService): una OC de contado hasta ese valor
    // casi siempre se pagó en efectivo (408 de 436, jul–nov) aunque no haya giro registrado.
    decimal TopeOrdenContadoCaja = 300_000m)
{
    public decimal UmbralReteFuente => UmbralReteFuenteUvt * ValorUvt;
    public decimal UmbralReteIca => UmbralReteIcaUvt * ValorUvt;
}

public enum EstadoFacturaAutomatica
{
    /// <summary>XML, remisiones y retenciones cuadran: se puede crear la FCJ.</summary>
    Lista,
    /// <summary>Cuadra el valor, pero las retenciones o las cuentas no son seguras.</summary>
    RevisarRetenciones,
    /// <summary>Hay remisiones pendientes del proveedor, pero ninguna combinación da el valor del XML.</summary>
    Diferencia,
    /// <summary>El proveedor suele tener remisiones y no hay ninguna pendiente para esta factura.</summary>
    FaltaRemision,
    /// <summary>Proveedor sin remisiones (servicios, peajes…): la FCJ va a mano.</summary>
    Manual,
    /// <summary>Contabilidad ya grabó la FCJ en WO.</summary>
    Registrada,
    // ---- Fase 2: aprobadas en el portal para grabarlas en WO (CreacionFacturaCompra) ----
    /// <summary>Aprobada, esperando al Sincronizador.</summary>
    PorCrear,
    /// <summary>El sistema ya la grabó en WO.</summary>
    CreadaEnWO,
    /// <summary>WO no la aceptó: Contabilidad la revisa y la descarta.</summary>
    ErrorCreacion
}

public enum ResultadoComparacion
{
    /// <summary>Lo que propone el sistema es lo mismo que grabó Contabilidad.</summary>
    Coincide,
    Difiere,
    /// <summary>La FCJ no salió de remisiones: no hay contra qué comparar.</summary>
    SinRemision,
    /// <summary>La FCJ todavía no tiene el asiento sincronizado.</summary>
    SinDatos
}

// Gasto y ReteIva (2026-12-09, FCJ de gasto) van al final: el JSON de las FCJ congeladas guarda el número.
public enum TipoLineaAsiento { Otro, Inventario, Iva, ReteFuente, ReteIca, Proveedores, Caja, Gasto, ReteIva }

/// <summary>
/// Una línea del asiento. Tipo, BaseRetencion y Porcentaje son lo que WO guarda en BaseRet/PorcRet
/// (IVA: base del grupo y 0.19; retefuente: base y 0.025; ReteICA: base y 0.01104).
/// </summary>
public sealed record LineaAsiento(string Cuenta, string Concepto, decimal Debito, decimal Credito,
    TipoLineaAsiento Tipo = TipoLineaAsiento.Otro, decimal? BaseRetencion = null, decimal? Porcentaje = null);

public sealed record FcjPropuesta(
    decimal Base,
    decimal Iva,
    decimal ReteFuente,
    decimal TasaReteFuente,
    string CuentaReteFuente,
    string CriterioReteFuente,
    decimal ReteIca,
    decimal TarifaIcaPorMil,
    string CriterioReteIca,
    bool Contado,
    string CuentaCredito,
    decimal NetoAPagar,
    bool RetencionesSeguras,
    IReadOnlyList<string> Avisos,
    IReadOnlyList<LineaAsiento> Asiento,
    string Nota,
    // Tercer lado del cruce (OC ↔ remisión): lo recibido a precio de la OC, la diferencia con la remisión y si cuadra.
    decimal ValorSegunOrdenCompra = 0m,
    decimal DiferenciaOrdenCompra = 0m,
    bool CuadraOrdenCompra = true,
    // FCJ de gasto (2026-12-09): la cuenta de ReteICA sale del producto (23680101 compras, 23680102 servicios…) y puede haber ReteIVA.
    string CuentaReteIcaUsada = MotorFacturasProveedor.CuentaReteIca,
    decimal ReteIva = 0m);

public sealed record ComparacionFcj(ResultadoComparacion Resultado, IReadOnlyList<string> Diferencias);

public sealed record ResultadoFacturaAutomatica(
    FacturaXml Xml,
    EstadoFacturaAutomatica Estado,
    IReadOnlyList<RemisionProveedor> Remisiones,
    FcjPropuesta? Propuesta,
    string Detalle,
    decimal? DiferenciaSubtotal = null,
    decimal? DiferenciaIva = null,
    FacturaCompraRegistrada? FacturaCompra = null,
    ComparacionFcj? Comparacion = null)
{
    public IReadOnlyList<int> OrdenesCompra => Remisiones
        .SelectMany(r => r.Renglones)
        .Where(r => r.NumeroOrdenCompra is not null)
        .Select(r => r.NumeroOrdenCompra!.Value)
        .Distinct()
        .Order()
        .ToList();
}

public sealed record RemisionSinFactura(RemisionProveedor Remision, decimal Subtotal, decimal Iva);

public sealed record ResultadoFacturasAutomaticas(
    IReadOnlyList<ResultadoFacturaAutomatica> Facturas,
    IReadOnlyList<RemisionSinFactura> RemisionesSinFactura);

public static class MotorFacturasProveedor
{
    public const string CuentaReteFuenteCompras = "23654001";
    public const string CuentaReteIca = "23680101";
    public const string CuentaProveedores = "220501";
    public const string CuentaCaja = "11050501";

    private const int MaximoCandidatasCombinacion = 14;
    private const int MaximoRemisionesPorFactura = 5;
    private const decimal ToleranciaComparacion = 2m;

    /// <summary>
    /// Tarifas de ICA que quedaron redondeadas en la ficha del tercero en WO y que Contabilidad corrige a
    /// mano en cada factura (por mil): 11 → 11,04 y 7 → 6,9. Ver estudio 2026-12-04.
    /// </summary>
    private static readonly Dictionary<decimal, decimal> CorreccionTarifaIca = new()
    {
        [11m] = 11.04m,
        [7m] = 6.9m,
    };

    public static decimal TarifaIcaPorMil(decimal tarifaWo)
    {
        var porMil = Math.Round(tarifaWo * 1000m, 2);
        return CorreccionTarifaIca.GetValueOrDefault(porMil, porMil);
    }

    public static ResultadoFacturasAutomaticas Procesar(
        IEnumerable<FacturaXml> facturas,
        IEnumerable<RemisionProveedor> remisiones,
        IEnumerable<FacturaCompraRegistrada> facturasCompra,
        IReadOnlySet<int> ordenesPagadasConCaja,
        ReglasFacturasProveedor? reglas = null,
        IReadOnlyDictionary<int, decimal>? totalesOrdenCompra = null)
    {
        reglas ??= new ReglasFacturasProveedor();
        var pagos = new Pagos(ordenesPagadasConCaja, totalesOrdenCompra ?? new Dictionary<int, decimal>());
        var todasRemisiones = remisiones.Where(r => !r.Anulada).ToList();
        var fcjs = facturasCompra.ToList();
        var fcjPorNit = fcjs.ToLookup(f => LectorFacturaElectronica.NormalizarNit(f.NitProveedor));
        var nitsConRemision = todasRemisiones.Select(r => LectorFacturaElectronica.NormalizarNit(r.NitProveedor)).ToHashSet();
        var renglonesPorFcj = todasRemisiones
            .SelectMany(r => r.Renglones.Where(x => x.IdAsientoFacturaCompra is not null).Select(x => (Remision: r, Renglon: x)))
            .ToLookup(x => x.Renglon.IdAsientoFacturaCompra!.Value);

        var pendientes = todasRemisiones
            .Where(r => r.Pendientes.Count > 0)
            .Select(r => r with { Renglones = r.Pendientes })
            .GroupBy(r => LectorFacturaElectronica.NormalizarNit(r.NitProveedor))
            .ToDictionary(g => g.Key, g => g.OrderBy(r => r.Fecha).ThenBy(r => r.Numero).ToList());
        var usadas = new HashSet<int>();
        var resultados = new List<ResultadoFacturaAutomatica>();

        foreach (var xml in facturas.Where(f => f.Factura.EsFactura)
                     .OrderBy(f => f.Factura.FechaEmision).ThenBy(f => f.Factura.Numero, StringComparer.Ordinal))
        {
            var f = xml.Factura;
            var nit = LectorFacturaElectronica.NormalizarNit(f.NitEmisor);
            // El historial solo del proveedor (recorrer todas las FCJ por factura hacía la bandeja de 11 s).
            var delProveedor = fcjPorNit[nit].ToList();

            // 1. Ya registrada en WO: se compara lo que habría propuesto el sistema con lo que grabó Contabilidad.
            var fcj = fcjPorNit[nit].FirstOrDefault(c => c.CorrespondeA(f));
            if (fcj is not null)
            {
                resultados.Add(Registrada(xml, fcj, renglonesPorFcj[fcj.IdAsientoContable].ToList(), delProveedor, pagos, reglas));
                continue;
            }

            // 2. Pendiente: buscar las remisiones que la cubren.
            var candidatas = pendientes.GetValueOrDefault(nit, [])
                .Where(r => !usadas.Contains(r.IdAsientoContable)
                            && r.Fecha >= f.FechaEmision.AddDays(-reglas.DiasAntes)
                            && r.Fecha <= f.FechaEmision.AddDays(reglas.DiasDespues))
                .ToList();
            if (candidatas.Count == 0)
            {
                resultados.Add(nitsConRemision.Contains(nit)
                    ? new ResultadoFacturaAutomatica(xml, EstadoFacturaAutomatica.FaltaRemision, [], null,
                        "No hay remisiones pendientes de este proveedor: falta hacer la RPJ en WO o ya se facturó.")
                    : new ResultadoFacturaAutomatica(xml, EstadoFacturaAutomatica.Manual, [], null,
                        "Este proveedor no tiene remisiones en WO (servicios, peajes…): la factura va a mano."));
                continue;
            }

            var (elegidas, criterio) = BuscarRemisiones(f, candidatas, reglas);
            if (elegidas is null)
            {
                var cercana = candidatas.OrderBy(r => Math.Abs(f.Subtotal - Subtotal(r))).First();
                var propuestaCercana = Proponer(f, [cercana], delProveedor, null, pagos, reglas);
                resultados.Add(new ResultadoFacturaAutomatica(xml, EstadoFacturaAutomatica.Diferencia, [cercana], propuestaCercana,
                    $"Ninguna combinación de las {candidatas.Count} remisiones pendientes del proveedor da el valor de la factura; la más cercana es la RPJ {cercana.Numero}.",
                    f.Subtotal - Subtotal(cercana), f.Iva - Iva(cercana)));
                continue;
            }

            foreach (var r in elegidas) usadas.Add(r.IdAsientoContable);
            var propuesta = Proponer(f, elegidas, delProveedor, null, pagos, reglas);
            var subtotal = elegidas.Sum(Subtotal);
            var iva = elegidas.Sum(Iva);
            resultados.Add(new ResultadoFacturaAutomatica(xml,
                propuesta.RetencionesSeguras ? EstadoFacturaAutomatica.Lista : EstadoFacturaAutomatica.RevisarRetenciones,
                elegidas, propuesta, criterio, f.Subtotal - subtotal, f.Iva - iva));
        }

        // Remisiones que siguen pendientes y que ninguna factura reclamó (también las consumidas por una FCJ ya no aparecen).
        var sinFactura = pendientes.Values.SelectMany(l => l)
            .Where(r => !usadas.Contains(r.IdAsientoContable))
            .OrderBy(r => r.Fecha).ThenBy(r => r.Numero)
            .Select(r => new RemisionSinFactura(r, Subtotal(r), Iva(r)))
            .ToList();

        return new ResultadoFacturasAutomaticas(resultados, sinFactura);
    }

    public static decimal Subtotal(RemisionProveedor r) => r.Renglones.Sum(x => x.Base);

    public static decimal Iva(RemisionProveedor r) => r.Renglones
        .GroupBy(x => x.PorcentajeIva)
        .Sum(g => Math.Round(g.Sum(x => x.Base) * g.Key / 100m, 0, MidpointRounding.AwayFromZero));

    /// <summary>
    /// Orden: (1) la(s) OC que el proveedor citó en el XML; (2) una sola remisión con el valor, la más
    /// cercana en fecha; (3) la combinación más pequeña de remisiones del proveedor que dé el valor
    /// (entregas parciales, facturas que cubren varias OC). Valor = subtotal e IVA ± tolerancia.
    /// </summary>
    private static (List<RemisionProveedor>? Elegidas, string Criterio) BuscarRemisiones(
        FacturaElectronica f, List<RemisionProveedor> candidatas, ReglasFacturasProveedor reglas)
    {
        bool Cuadra(IEnumerable<RemisionProveedor> rs)
        {
            var lista = rs.ToList();
            return Math.Abs(f.Subtotal - lista.Sum(Subtotal)) <= reglas.ToleranciaPesos
                   && Math.Abs(f.Iva - lista.Sum(Iva)) <= reglas.ToleranciaPesos;
        }
        int Distancia(RemisionProveedor r) => Math.Abs(r.Fecha.DayNumber - f.FechaEmision.DayNumber);
        string Lista(IEnumerable<RemisionProveedor> rs) => string.Join(", ", rs.Select(r => r.Numero));

        if (f.NumeroOrdenReferenciada is { } oc)
        {
            var deLaOc = candidatas.Where(r => r.Renglones.Any(x => x.NumeroOrdenCompra == oc)).ToList();
            if (deLaOc.Count > 0 && Cuadra(deLaOc))
                return (deLaOc, $"OC {oc} indicada por el proveedor: RPJ {Lista(deLaOc)}.");
            var combinacion = Combinacion(deLaOc, Cuadra, Distancia);
            if (combinacion is not null)
                return (combinacion, $"OC {oc} indicada por el proveedor: RPJ {Lista(combinacion)}.");
        }

        var una = candidatas.Where(r => Cuadra([r])).OrderBy(Distancia).FirstOrDefault();
        if (una is not null)
            return ([una], $"Mismo proveedor y valor que la RPJ {una.Numero}.");

        var varias = Combinacion(candidatas, Cuadra, Distancia);
        return varias is not null
            ? (varias, $"La factura cubre {varias.Count} remisiones del proveedor: RPJ {Lista(varias)}.")
            : (null, "");
    }

    // Combinación más pequeña (2 a 5 remisiones) entre las más cercanas en fecha; a igual tamaño, la más cercana.
    private static List<RemisionProveedor>? Combinacion(
        List<RemisionProveedor> candidatas, Func<IEnumerable<RemisionProveedor>, bool> cuadra, Func<RemisionProveedor, int> distancia)
    {
        var lista = candidatas.OrderBy(distancia).Take(MaximoCandidatasCombinacion).ToList();
        List<RemisionProveedor>? mejor = null;
        var mejorCosto = (int.MaxValue, int.MaxValue);
        for (var mascara = 1; mascara < 1 << lista.Count; mascara++)
        {
            var tamano = System.Numerics.BitOperations.PopCount((uint)mascara);
            if (tamano < 2 || tamano > MaximoRemisionesPorFactura || tamano > mejorCosto.Item1) continue;
            var elegidas = lista.Where((_, i) => (mascara & (1 << i)) != 0).ToList();
            if (!cuadra(elegidas)) continue;
            var costo = (tamano, elegidas.Sum(distancia));
            if (costo.CompareTo(mejorCosto) < 0)
            {
                mejor = elegidas;
                mejorCosto = costo;
            }
        }
        return mejor?.OrderBy(r => r.Fecha).ThenBy(r => r.Numero).ToList();
    }

    private static ResultadoFacturaAutomatica Registrada(
        FacturaXml xml, FacturaCompraRegistrada fcj, List<(RemisionProveedor Remision, RenglonRemision Renglon)> renglones,
        List<FacturaCompraRegistrada> fcjs, Pagos pagos, ReglasFacturasProveedor reglas)
    {
        if (renglones.Count == 0)
            return new ResultadoFacturaAutomatica(xml, EstadoFacturaAutomatica.Registrada, [], null,
                $"Contabilidad la registró como FCJ {fcj.Numero} sin remisión (a mano).",
                FacturaCompra: fcj, Comparacion: new ComparacionFcj(ResultadoComparacion.SinRemision, []));

        var remisiones = renglones
            .GroupBy(x => x.Remision.IdAsientoContable)
            .Select(g => g.First().Remision with { Renglones = g.Select(x => x.Renglon).ToList() })
            .OrderBy(r => r.Fecha).ThenBy(r => r.Numero)
            .ToList();
        var propuesta = Proponer(xml.Factura, remisiones, fcjs, fcj.IdAsientoContable, pagos, reglas);
        var comparacion = Comparar(propuesta, fcj);
        return new ResultadoFacturaAutomatica(xml, EstadoFacturaAutomatica.Registrada, remisiones, propuesta,
            $"Contabilidad la registró como FCJ {fcj.Numero} con la(s) RPJ {string.Join(", ", remisiones.Select(r => r.Numero))}.",
            xml.Factura.Subtotal - remisiones.Sum(Subtotal), xml.Factura.Iva - remisiones.Sum(Iva), fcj, comparacion);
    }

    public static ComparacionFcj Comparar(FcjPropuesta p, FacturaCompraRegistrada real)
    {
        if (!real.TieneDatosContables)
            return new ComparacionFcj(ResultadoComparacion.SinDatos, []);

        var diferencias = new List<string>();
        void Ver(string que, decimal propuesto, decimal grabado)
        {
            if (Math.Abs(propuesto - grabado) > ToleranciaComparacion)
                diferencias.Add($"{que}: el sistema calcula {Pesos(propuesto)} y en WO quedó {Pesos(grabado)}.");
        }
        Ver("Base", p.Base, real.Base);
        Ver("IVA", p.Iva, real.Iva);
        Ver("Retención en la fuente", p.ReteFuente, real.ReteFuente);
        Ver("ReteICA", p.ReteIca, real.ReteIca);
        if (real.ReteIva > 0)
            diferencias.Add($"ReteIVA: en WO quedó {Pesos(real.ReteIva)} y el sistema no la calcula.");
        var contadoReal = real.ValorCaja > 0;
        if (contadoReal != p.Contado)
            diferencias.Add(contadoReal
                ? "Cuenta: en WO quedó a CAJA GENERAL (contado) y el sistema propone PROVEEDORES."
                : "Cuenta: en WO quedó a PROVEEDORES y el sistema propone CAJA GENERAL (contado).");

        return new ComparacionFcj(diferencias.Count == 0 ? ResultadoComparacion.Coincide : ResultadoComparacion.Difiere, diferencias);
    }

    /// <summary>
    /// La FCJ que propone el sistema para esas remisiones. <paramref name="excluirFcj"/>: la misma FCJ no
    /// cuenta como historial cuando se compara contra ella.
    /// </summary>
    /// <summary>Cómo se pagaron las OC: giros de caja menor y valor (con IVA) de cada OC.</summary>
    public sealed record Pagos(IReadOnlySet<int> PagadasConCaja, IReadOnlyDictionary<int, decimal> TotalOrdenCompra);

    public static FcjPropuesta Proponer(
        FacturaElectronica factura, IReadOnlyList<RemisionProveedor> remisiones, IReadOnlyList<FacturaCompraRegistrada> fcjs,
        int? excluirFcj, Pagos pagos, ReglasFacturasProveedor reglas)
    {
        var renglones = remisiones.SelectMany(r => r.Renglones).ToList();
        var avisos = new List<string>();
        var seguras = true;

        // En WO el inventario queda al peso por cuenta (los precios de la RPJ traen decimales largos).
        var inventario = renglones.GroupBy(r => r.CuentaInventario ?? "(sin cuenta)").OrderBy(g => g.Key)
            .Select(g => (Cuenta: g.Key, Valor: Math.Round(g.Sum(r => r.Base), 0, MidpointRounding.AwayFromZero)))
            .ToList();
        var baseTotal = inventario.Sum(x => x.Valor);
        var iva = remisiones.Sum(Iva);
        if (renglones.Any(r => string.IsNullOrWhiteSpace(r.CuentaInventario)))
        {
            seguras = false;
            avisos.Add("Hay productos sin contabilización de compra en WO: no se sabe a qué cuenta de inventario van.");
        }
        if (renglones.Any(r => r.PorcentajeIva > 0 && string.IsNullOrWhiteSpace(r.CuentaIva)))
        {
            seguras = false;
            avisos.Add("Hay productos con IVA sin cuenta de IVA descontable en WO.");
        }

        // ---- Retención en la fuente ----
        var nit = LectorFacturaElectronica.NormalizarNit(factura.NitEmisor);
        var desdeHistorial = factura.FechaEmision.AddDays(-reglas.HistorialDias);
        var historial = fcjs
            .Where(c => c.TieneDatosContables && c.IdAsientoContable != excluirFcj
                        && LectorFacturaElectronica.NormalizarNit(c.NitProveedor) == nit
                        && c.Fecha >= desdeHistorial
                        && c.Base >= reglas.UmbralReteFuente)
            .ToList();
        var conRete = historial.Where(c => c.ReteFuente > 0).ToList();
        var tarifaGeneral = reglas.TarifaReteFuente / 100m;
        decimal tasa;
        string cuentaRete = CuentaReteFuenteCompras;
        string criterioRete;
        if (baseTotal < reglas.UmbralReteFuente)
        {
            tasa = 0m;
            criterioRete = $"Base menor a {reglas.UmbralReteFuenteUvt:0.##} UVT ({Pesos(reglas.UmbralReteFuente)}): no aplica.";
        }
        else if (historial.Count == 0)
        {
            tasa = tarifaGeneral;
            seguras = false;
            criterioRete = $"Proveedor sin facturas anteriores de más de {reglas.UmbralReteFuenteUvt:0.##} UVT: se calcula al {reglas.TarifaReteFuente:0.##} %, revisar.";
        }
        else if (conRete.Count == historial.Count)
        {
            var masUsada = conRete.GroupBy(c => (c.TasaReteFuente, c.CuentaReteFuente)).OrderByDescending(g => g.Count()).First().Key;
            tasa = masUsada.TasaReteFuente > 0 ? masUsada.TasaReteFuente : tarifaGeneral;
            cuentaRete = masUsada.CuentaReteFuente ?? CuentaReteFuenteCompras;
            criterioRete = $"El proveedor siempre ha tenido retención ({historial.Count} factura(s)): {tasa * 100m:0.##} %.";
        }
        else if (conRete.Count == 0)
        {
            tasa = 0m;
            criterioRete = $"El proveedor nunca ha tenido retención en sus {historial.Count} factura(s) de más de {reglas.UmbralReteFuenteUvt:0.##} UVT.";
        }
        else
        {
            tasa = tarifaGeneral;
            seguras = false;
            criterioRete = $"Historial mixto: {conRete.Count} factura(s) con retención y {historial.Count - conRete.Count} sin. Se calcula al {reglas.TarifaReteFuente:0.##} %, revisar.";
        }
        var reteFuente = Math.Round(baseTotal * tasa, 0, MidpointRounding.AwayFromZero);

        // ---- ReteICA ----
        var primera = remisiones[0];
        var tarifaIca = primera.AplicaReteIca ? TarifaIcaPorMil(primera.TarifaIca) : 0m;
        decimal reteIca;
        string criterioIca;
        if (!primera.AplicaReteIca || tarifaIca == 0)
        {
            reteIca = 0m;
            criterioIca = "El proveedor no tiene ReteICA en WO.";
        }
        else if (baseTotal < reglas.UmbralReteIca)
        {
            reteIca = 0m;
            criterioIca = $"Base menor a {reglas.UmbralReteIcaUvt:0.##} UVT ({Pesos(reglas.UmbralReteIca)}): no aplica.";
        }
        else
        {
            reteIca = Math.Round(baseTotal * tarifaIca / 1000m, 0, MidpointRounding.AwayFromZero);
            var corregida = tarifaIca != Math.Round(primera.TarifaIca * 1000m, 2);
            criterioIca = $"Tarifa del proveedor: {tarifaIca:0.##} por mil" + (corregida ? $" (en WO dice {primera.TarifaIca * 1000m:0.##}; se usa la real)." : ".");
        }

        // Historial de ReteICA del proveedor (facturas sobre el umbral): si contradice la ficha de WO, revisar.
        // Caso real: FERREALIADOS JV no tiene ICA en WO y Contabilidad se la aplica.
        var historialIca = fcjs
            .Where(c => c.TieneDatosContables && c.IdAsientoContable != excluirFcj
                        && LectorFacturaElectronica.NormalizarNit(c.NitProveedor) == nit
                        && c.Fecha >= desdeHistorial && c.Base >= reglas.UmbralReteIca)
            .ToList();
        if (baseTotal >= reglas.UmbralReteIca && historialIca.Count > 0)
        {
            var conIca = historialIca.Count(c => c.ReteIca > 0);
            if (reteIca == 0 && conIca > 0)
            {
                seguras = false;
                avisos.Add($"WO dice que el proveedor no tiene ReteICA, pero se le aplicó en {conIca} de {historialIca.Count} factura(s): revisar.");
            }
            else if (reteIca > 0 && conIca == 0)
            {
                seguras = false;
                avisos.Add($"WO dice que el proveedor tiene ReteICA, pero no se le aplicó en sus {historialIca.Count} factura(s) anteriores: revisar.");
            }
        }

        // ---- ReteIVA: el sistema no la calcula; si el proveedor la ha tenido, que la revise Contabilidad ----
        var conReteIva = fcjs.Count(c => c.TieneDatosContables && c.IdAsientoContable != excluirFcj && c.ReteIva > 0
                                         && LectorFacturaElectronica.NormalizarNit(c.NitProveedor) == nit && c.Fecha >= desdeHistorial);
        if (conReteIva > 0)
        {
            seguras = false;
            avisos.Add($"El proveedor ha tenido ReteIVA en {conReteIva} factura(s): revisar si aplica.");
        }

        // ---- Lo que trae el XML ----
        if (factura.ReteFuente > 0 && Math.Abs(factura.ReteFuente - reteFuente) > reglas.ToleranciaPesos)
        {
            seguras = false;
            avisos.Add($"La factura trae retención en la fuente de {Pesos(factura.ReteFuente)} y el cálculo da {Pesos(reteFuente)}.");
        }
        if (factura.ReteIca > 0 && Math.Abs(factura.ReteIca - reteIca) > reglas.ToleranciaPesos)
        {
            seguras = false;
            avisos.Add($"La factura trae ReteICA de {Pesos(factura.ReteIca)} y el cálculo da {Pesos(reteIca)}.");
        }
        if (factura.ReteIva > 0)
        {
            seguras = false;
            avisos.Add($"La factura trae ReteIVA de {Pesos(factura.ReteIva)}: el sistema no la calcula.");
        }

        // ---- OC ↔ remisión: precio y cantidad de cada renglón contra su renglón de la OC (cruce de WO) ----
        var sinOc = renglones.Where(r => r.NumeroOrdenCompra is null).ToList();
        var valorSegunOc = Math.Round(renglones.Sum(r => r.BaseSegunOc), 0, MidpointRounding.AwayFromZero);
        var diferenciaOc = baseTotal - valorSegunOc;
        var cuadraOc = sinOc.Count == 0 && Math.Abs(diferenciaOc) <= reglas.ToleranciaPesos;
        if (sinOc.Count > 0)
            avisos.Add($"{sinOc.Count} renglón(es) de la remisión no cruzan con ninguna OC en WO.");
        var precioDistinto = renglones
            .Where(r => r.ValorUnitarioOrdenCompra is not null
                        && Math.Abs(r.Cantidad * (r.ValorUnitario - r.ValorUnitarioOrdenCompra.Value)) > 1m)
            .ToList();
        if (Math.Abs(diferenciaOc) > reglas.ToleranciaPesos)
        {
            var ejemplos = string.Join("; ", precioDistinto.Take(3).Select(r =>
                $"{r.Descripcion}: OC {Pesos(r.ValorUnitarioOrdenCompra!.Value)}, remisión {Pesos(r.ValorUnitario)}"));
            avisos.Add($"La remisión vale {Pesos(Math.Abs(diferenciaOc))} {(diferenciaOc > 0 ? "más" : "menos")} que la OC a sus precios" +
                       (ejemplos.Length > 0 ? $" ({ejemplos})." : "."));
        }
        var demasiado = renglones.Where(r => r.CantidadOrdenCompra is not null && r.Cantidad > r.CantidadOrdenCompra.Value).ToList();
        if (demasiado.Count > 0)
            avisos.Add("Se recibió más cantidad que la pedida en la OC: " +
                       string.Join("; ", demasiado.Take(3).Select(r => $"{r.Descripcion} ({r.Cantidad:0.##} de {r.CantidadOrdenCompra:0.##})")) + ".");
        if (!cuadraOc || demasiado.Count > 0)
            seguras = false;

        // ---- Cuenta del crédito ----
        var ordenes = renglones.Where(r => r.NumeroOrdenCompra is not null).Select(r => r.NumeroOrdenCompra!.Value).Distinct().ToList();
        var conGiro = ordenes.Where(pagos.PagadasConCaja.Contains).ToList();
        // Respaldo mientras no se exija giro para todo pago en efectivo: OC de contado pequeña sin giro = caja, para revisar.
        var contadoPequenas = renglones
            .Where(r => r.NumeroOrdenCompra is not null && r.FormaPagoOrdenCompra == 1
                        && pagos.TotalOrdenCompra.TryGetValue(r.NumeroOrdenCompra.Value, out var total) && total <= reglas.TopeOrdenContadoCaja)
            .Select(r => r.NumeroOrdenCompra!.Value).Distinct().ToList();
        var contado = conGiro.Count > 0 || contadoPequenas.Count > 0;
        if (conGiro.Count == 0 && contadoPequenas.Count > 0)
        {
            seguras = false;
            avisos.Add($"La OC {string.Join(", ", contadoPequenas)} es de contado por menos de {Pesos(reglas.TopeOrdenContadoCaja)} y no tiene giro de caja: se propone CAJA GENERAL, confirmar cómo se pagó.");
        }
        var cuentaCredito = contado ? CuentaCaja : CuentaProveedores;
        var neto = baseTotal + iva - reteFuente - reteIca;

        var nota = $"COMPRA REMISIONADA {factura.Numero}";
        var asiento = new List<LineaAsiento>();
        foreach (var (cuenta, valor) in inventario)
            asiento.Add(new LineaAsiento(cuenta, "Inventario", valor, 0m, TipoLineaAsiento.Inventario));
        foreach (var g in renglones.Where(r => r.PorcentajeIva > 0)
                     .GroupBy(r => (Cuenta: r.CuentaIva ?? "(sin cuenta)", r.PorcentajeIva)).OrderBy(g => g.Key.Cuenta))
            asiento.Add(new LineaAsiento(g.Key.Cuenta, $"IVA descontable {g.Key.PorcentajeIva:0.##} %",
                Math.Round(g.Sum(r => r.Base) * g.Key.PorcentajeIva / 100m, 0, MidpointRounding.AwayFromZero), 0m,
                TipoLineaAsiento.Iva, Math.Round(g.Sum(r => r.Base), 0, MidpointRounding.AwayFromZero), g.Key.PorcentajeIva / 100m));
        if (reteFuente > 0)
            asiento.Add(new LineaAsiento(cuentaRete, $"Retención en la fuente {tasa * 100m:0.##} %", 0m, reteFuente,
                TipoLineaAsiento.ReteFuente, baseTotal, tasa));
        if (reteIca > 0)
            asiento.Add(new LineaAsiento(CuentaReteIca, $"ReteICA {tarifaIca:0.##} por mil", 0m, reteIca,
                TipoLineaAsiento.ReteIca, baseTotal, tarifaIca / 1000m));
        asiento.Add(new LineaAsiento(cuentaCredito, contado ? "Caja general (pagada con giro de caja)" : "Proveedores nacionales", 0m, neto,
            contado ? TipoLineaAsiento.Caja : TipoLineaAsiento.Proveedores));

        if (conGiro.Count > 0)
            avisos.Add($"La OC {string.Join(", ", conGiro)} se pagó con un giro de caja menor: va de contado a CAJA GENERAL.");
        return new FcjPropuesta(baseTotal, iva, reteFuente, tasa, cuentaRete, criterioRete, reteIca, tarifaIca, criterioIca,
            contado, cuentaCredito, neto, seguras, avisos, asiento, nota, valorSegunOc, diferenciaOc, cuadraOc && demasiado.Count == 0);
    }

    /// <summary>
    /// La propuesta con las retenciones que fijó Contabilidad al aprobar una factura de "Revisar"
    /// (null = deja la calculada). Rehace las líneas de retención y el crédito (neto).
    /// </summary>
    public static FcjPropuesta AjustarRetenciones(FcjPropuesta p, decimal? reteFuente, decimal? reteIca)
    {
        var rete = Math.Round(reteFuente ?? p.ReteFuente, 0, MidpointRounding.AwayFromZero);
        var ica = Math.Round(reteIca ?? p.ReteIca, 0, MidpointRounding.AwayFromZero);
        if (rete < 0 || ica < 0)
            throw new ArgumentException("Las retenciones no pueden ser negativas.");
        if (rete + ica + p.ReteIva >= p.Base)
            throw new ArgumentException("Las retenciones no pueden ser mayores que la base.");
        if (rete == p.ReteFuente && ica == p.ReteIca)
            return p;

        // Si hay varias retenciones del mismo tipo (FCJ de gasto con renglones de conceptos distintos) no se sabe a cuál
        // aplicarle el valor fijado: solo se permite cambiar cuando hay una (o ninguna) de cada.
        var cambiaRete = rete != p.ReteFuente;
        var cambiaIca = ica != p.ReteIca;
        if ((cambiaRete && p.Asiento.Count(l => l.Tipo == TipoLineaAsiento.ReteFuente) > 1)
            || (cambiaIca && p.Asiento.Count(l => l.Tipo == TipoLineaAsiento.ReteIca) > 1))
            throw new ArgumentException("La factura tiene varias retenciones del mismo tipo (renglones de conceptos distintos): no se puede fijar un solo valor.");

        var tasa = !cambiaRete ? p.TasaReteFuente : p.Base == 0 ? 0m : Math.Round(rete / p.Base, 4);
        var tarifaIca = !cambiaIca ? p.TarifaIcaPorMil : p.Base == 0 ? 0m : Math.Round(ica / p.Base * 1000m, 2);
        var neto = p.Base + p.Iva - rete - ica - p.ReteIva;
        var credito = p.Asiento.LastOrDefault(l => l.Tipo is TipoLineaAsiento.Proveedores or TipoLineaAsiento.Caja);
        var asiento = p.Asiento
            .Where(l => l.Tipo is not (TipoLineaAsiento.ReteFuente or TipoLineaAsiento.ReteIca or TipoLineaAsiento.Proveedores or TipoLineaAsiento.Caja))
            .ToList();
        if (!cambiaRete)
            asiento.AddRange(p.Asiento.Where(l => l.Tipo == TipoLineaAsiento.ReteFuente));
        else if (rete > 0)
        {
            var original = p.Asiento.FirstOrDefault(l => l.Tipo == TipoLineaAsiento.ReteFuente);
            asiento.Add(new LineaAsiento(original?.Cuenta ?? p.CuentaReteFuente, $"Retención en la fuente {tasa * 100m:0.##} % (fijada por Contabilidad)", 0m, rete,
                TipoLineaAsiento.ReteFuente, original?.BaseRetencion ?? p.Base, tasa));
        }
        if (!cambiaIca)
            asiento.AddRange(p.Asiento.Where(l => l.Tipo == TipoLineaAsiento.ReteIca));
        else if (ica > 0)
        {
            var original = p.Asiento.FirstOrDefault(l => l.Tipo == TipoLineaAsiento.ReteIca);
            asiento.Add(new LineaAsiento(original?.Cuenta ?? p.CuentaReteIcaUsada, $"ReteICA {tarifaIca:0.##} por mil (fijada por Contabilidad)", 0m, ica,
                TipoLineaAsiento.ReteIca, original?.BaseRetencion ?? p.Base, tarifaIca / 1000m));
        }
        asiento.Add(new LineaAsiento(p.CuentaCredito,
            credito?.Concepto ?? (p.Contado ? "Caja general (pagada con giro de caja)" : "Proveedores nacionales"), 0m, neto,
            p.Contado ? TipoLineaAsiento.Caja : TipoLineaAsiento.Proveedores));

        return p with
        {
            ReteFuente = rete,
            TasaReteFuente = tasa,
            ReteIca = ica,
            TarifaIcaPorMil = tarifaIca,
            NetoAPagar = neto,
            Asiento = asiento,
            CriterioReteFuente = !cambiaRete ? p.CriterioReteFuente : $"Fijada por Contabilidad al aprobar (el sistema calculaba {Pesos(p.ReteFuente)}).",
            CriterioReteIca = !cambiaIca ? p.CriterioReteIca : $"Fijada por Contabilidad al aprobar (el sistema calculaba {Pesos(p.ReteIca)}).",
        };
    }

    private static string Pesos(decimal valor) => valor.ToString("$#,##0;-$#,##0", System.Globalization.CultureInfo.GetCultureInfo("es-CO"));
}
