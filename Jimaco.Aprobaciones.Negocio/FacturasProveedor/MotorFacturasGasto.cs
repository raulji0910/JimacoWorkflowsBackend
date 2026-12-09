using Jimaco.Aprobaciones.Negocio.Conciliacion;

namespace Jimaco.Aprobaciones.Negocio.FacturasProveedor;

// ---------------------------------------------------------------------------------------------
// FCJ de GASTO (2026-12-09): facturas de proveedores sin remisión (servicios, peajes, papelería, arriendos…)
// que hoy Camilo graba a mano. En WO van como documento FC normal (no CREM), sin cruces, con un PRODUCTO DE
// SERVICIO por renglón cuyo código es la cuenta (529566 PEAJES). La contabilización del producto para el
// documento FC, según la forma de pago y el tipo de proveedor (IdPropiedadRetencion; 1 = "Todos"), da:
//  - débito: la cuenta de gasto y la de IVA (24080201/03/05…);
//  - crédito: la cuenta por pagar (2335xx; contado = CAJA GENERAL 11050501), la retención en la fuente del
//    concepto (2365xx, con base mínima y porcentaje en CCC_R_Tarifas), el ReteICA (2368xx) y a veces ReteIVA.
// Decisiones del usuario 2026-12-09: el IVA y el total quedan IGUAL que el XML; un renglón por cada tasa de IVA
// (el contador escoge la cuenta de cada uno); forma de pago crédito/contado la escoge el contador; la lista de
// cuentas es la del pago extraordinario (TiposGiro).
// Backtest jul–dic contra 984 FCJ de gasto reales: retefuente 945 (96 %), ReteICA 970 (98,6 %).
// ---------------------------------------------------------------------------------------------

/// <summary>Una fila de la contabilización del producto en WO (CCC_Detalles, documento FC).</summary>
public sealed record CuentaContabilizacionGasto(
    int FormaPago,
    int IdPropiedadRetencion,
    bool Debito,
    string Cuenta,
    string? Nombre,
    decimal? BaseMinima,
    decimal? Porcentaje);

public sealed record ProductoGasto(int IdInventario, string Codigo, string Descripcion, string? Unidad, IReadOnlyList<CuentaContabilizacionGasto> Cuentas);

public sealed record ProveedorGasto(
    int IdTercero,
    string Nit,
    string Nombre,
    int? IdPropiedadRetencion,
    bool AplicaReteIca,
    decimal TarifaIca,
    int Plazo,
    int? IdDireccion);

/// <summary>Una línea del XML (valor antes de IVA y tasa en %).</summary>
public sealed record LineaXmlGasto(string Descripcion, decimal Subtotal, decimal? PorcentajeIva);

/// <summary>Los renglones del XML de una misma tasa de IVA: un renglón de la FCJ.</summary>
public sealed record GrupoIvaGasto(decimal PorcentajeIva, decimal Base, decimal Iva, IReadOnlyList<string> Descripciones);

/// <summary>La cuenta (producto de WO) que el contador escogió para un grupo de IVA.</summary>
public sealed record RenglonGastoElegido(decimal PorcentajeIva, ProductoGasto Producto, string NombreCuenta);

/// <summary>Un renglón de la FCJ de gasto tal como se graba en CCA_M_Inventarios (Cantidad 1, valor = base).</summary>
public sealed record RenglonGasto(
    decimal PorcentajeIva,
    decimal Base,
    decimal Iva,
    int IdInventario,
    string CodigoProducto,
    string? Unidad,
    string CuentaGasto,
    string? CuentaIva,
    string NombreCuenta);

public sealed record FcjGastoPropuesta(FcjPropuesta Propuesta, IReadOnlyList<RenglonGasto> Renglones);

public static class MotorFacturasGasto
{
    public const int FormaPagoContado = 1;
    public const int FormaPagoCredito = 2;
    private const int PropiedadTodos = 1;

    /// <summary>IVA descontable cuando el producto no trae cuenta de esa tasa (IVA POR COMPRAS 5 % / 10 %).</summary>
    private static readonly Dictionary<decimal, string> CuentaIvaPorTasa = new()
    {
        [5m] = "24080221",
        [10m] = "24080202",
        [19m] = "24080201",
    };

    private static readonly decimal[] TasasIva = [0m, 5m, 19m];

    /// <summary>
    /// Las líneas del XML con el IVA que el contador cambió (por posición). Devuelve si quedó alguna distinta al XML,
    /// o el error si un cambio no es válido.
    /// </summary>
    public static (IReadOnlyList<LineaXmlGasto> Lineas, bool Modificado, string? Error) AplicarCambiosIva(
        IReadOnlyList<LineaXmlGasto> lineas, IReadOnlyList<(int Indice, decimal PorcentajeIva)>? cambios)
    {
        if (cambios is null || cambios.Count == 0)
            return (lineas, false, null);
        var resultado = lineas.ToList();
        var modificado = false;
        foreach (var (indice, tasa) in cambios)
        {
            if (indice < 0 || indice >= resultado.Count)
                return (lineas, false, "La factura cambió: cerrá y volvé a abrir el diálogo.");
            if (!TasasIva.Contains(tasa))
                return (lineas, false, $"El IVA de una línea solo puede ser {string.Join(", ", TasasIva.Select(t => t.ToString("0.##")))} %.");
            if (Math.Round(resultado[indice].PorcentajeIva ?? 0m, 2) == tasa)
                continue;
            resultado[indice] = resultado[indice] with { PorcentajeIva = tasa };
            modificado = true;
        }
        return (resultado, modificado, null);
    }

    /// <summary>
    /// Los renglones de la FCJ: uno por cada tasa de IVA del XML. Base e IVA cuadran SIEMPRE con el XML (la
    /// diferencia de redondeo va al grupo más grande); si el XML no trae líneas, la tasa se deduce de IVA/subtotal.
    /// Devuelve el error si el XML no se puede repartir (líneas que no suman el subtotal, IVA que no corresponde).
    /// Con <paramref name="ivaModificado"/> (el contador cambió el IVA de alguna línea) el IVA de cada renglón es
    /// base × tasa y NO se cuadra con el del XML.
    /// </summary>
    public static (IReadOnlyList<GrupoIvaGasto> Grupos, string? Error) GruposIva(FacturaElectronica factura, IReadOnlyList<LineaXmlGasto> lineas, decimal tolerancia,
        bool ivaModificado = false)
    {
        if (factura.Subtotal <= 0)
            return ([], "La factura no tiene subtotal.");

        List<(decimal Tasa, decimal Base, List<string> Descripciones)> grupos;
        if (lineas.Count == 0 || Math.Abs(lineas.Sum(l => l.Subtotal) - factura.Subtotal) > tolerancia)
        {
            if (lineas.Count > 0 && lineas.Sum(l => l.Subtotal) != 0 && Math.Abs(lineas.Sum(l => l.Subtotal) - factura.Subtotal) > tolerancia)
                return ([], $"Las líneas del XML suman {Pesos(lineas.Sum(l => l.Subtotal))} y el subtotal de la factura es {Pesos(factura.Subtotal)}: hacela a mano.");
            var tasa = factura.Iva == 0 ? 0m : Math.Round(factura.Iva / factura.Subtotal * 100m, 2);
            var cercana = TasasIva.OrderBy(t => Math.Abs(t - tasa)).First();
            if (Math.Abs(cercana - tasa) > 0.6m)
                return ([], $"El IVA de la factura ({Pesos(factura.Iva)}) no corresponde a una sola tasa (0, 5 ó 19 %) y el XML no trae líneas: hacela a mano.");
            grupos = [(cercana, factura.Subtotal, lineas.Select(l => l.Descripcion).ToList())];
        }
        else
        {
            grupos = lineas
                .GroupBy(l => Math.Round(l.PorcentajeIva ?? 0m, 2))
                .OrderByDescending(g => g.Sum(l => l.Subtotal))
                .Select(g => (g.Key, g.Sum(l => l.Subtotal), g.Select(l => l.Descripcion).ToList()))
                .ToList();
            var diferenciaBase = factura.Subtotal - grupos.Sum(g => g.Base);
            if (diferenciaBase != 0)
                grupos[0] = (grupos[0].Tasa, grupos[0].Base + diferenciaBase, grupos[0].Descripciones);
        }

        var resultado = grupos
            .Select(g => new GrupoIvaGasto(g.Tasa, Math.Round(g.Base, 2), Math.Round(g.Base * g.Tasa / 100m, 0, MidpointRounding.AwayFromZero), g.Descripciones))
            .ToList();
        var diferenciaIva = ivaModificado ? 0m : factura.Iva - resultado.Sum(g => g.Iva);
        if (diferenciaIva != 0)
        {
            var conIva = resultado.Where(g => g.PorcentajeIva > 0).OrderByDescending(g => g.Base).FirstOrDefault();
            if (conIva is null || Math.Abs(diferenciaIva) > tolerancia)
                return ([], $"El IVA del XML ({Pesos(factura.Iva)}) no corresponde a sus líneas (darían {Pesos(resultado.Sum(g => g.Iva))}): hacela a mano.");
            var i = resultado.IndexOf(conIva);
            resultado[i] = conIva with { Iva = conIva.Iva + diferenciaIva };
        }
        if (resultado.Any(g => g.Base <= 0))
            return ([], "La factura tiene líneas con valor cero o negativo (descuentos por línea): hacela a mano.");
        return (resultado, null);
    }

    /// <summary>
    /// La FCJ de gasto: renglones, asiento y retenciones. Lanza <see cref="InvalidOperationException"/> si el
    /// producto de WO no tiene las cuentas necesarias (no se puede grabar).
    /// </summary>
    public static FcjGastoPropuesta Proponer(
        FacturaElectronica factura,
        IReadOnlyList<GrupoIvaGasto> grupos,
        IReadOnlyList<RenglonGastoElegido> elegidos,
        ProveedorGasto proveedor,
        bool contado,
        IReadOnlyList<FacturaCompraRegistrada> historialProveedor,
        ReglasFacturasProveedor reglas,
        bool ivaModificado = false)
    {
        if (grupos.Count == 0)
            throw new InvalidOperationException("La factura no tiene renglones.");
        if (elegidos.Count != grupos.Count)
            throw new InvalidOperationException("Falta escoger la cuenta de cada renglón.");

        var formaPago = contado ? FormaPagoContado : FormaPagoCredito;
        var propiedad = proveedor.IdPropiedadRetencion ?? PropiedadTodos;
        var avisos = new List<string>();
        var seguras = true;

        // Cuentas del producto para esta forma de pago y este tipo de proveedor (las del tipo exacto primero).
        List<CuentaContabilizacionGasto> CuentasDe(ProductoGasto p) => p.Cuentas
            .Where(c => c.FormaPago == formaPago && (c.IdPropiedadRetencion == propiedad || c.IdPropiedadRetencion == PropiedadTodos))
            .OrderBy(c => c.IdPropiedadRetencion == propiedad ? 0 : 1)
            .ToList();

        var renglones = new List<RenglonGasto>();
        var lineasRete = new List<(CuentaContabilizacionGasto Cuenta, decimal Base, decimal Iva)>();
        string? cuentaCredito = null;
        string? nombreCredito = null;
        foreach (var (grupo, elegido) in grupos.Zip(elegidos))
        {
            if (elegido.PorcentajeIva != grupo.PorcentajeIva)
                throw new InvalidOperationException("Los renglones escogidos no corresponden a las tasas de IVA de la factura.");
            var cuentas = CuentasDe(elegido.Producto);
            var etiqueta = $"El producto {elegido.Producto.Codigo} de WO";

            var gasto = cuentas.FirstOrDefault(c => c.Debito && !c.Cuenta.StartsWith("2408", StringComparison.Ordinal))
                ?? throw new InvalidOperationException($"{etiqueta} no tiene cuenta de gasto para {(contado ? "contado" : "crédito")}.");
            string? cuentaIva = null;
            if (grupo.PorcentajeIva > 0)
            {
                var delProducto = cuentas.FirstOrDefault(c => c.Debito && c.Cuenta.StartsWith("2408", StringComparison.Ordinal));
                cuentaIva = grupo.PorcentajeIva == 19m
                    ? delProducto?.Cuenta ?? CuentaIvaPorTasa[19m]
                    : delProducto is not null && delProducto.Porcentaje is { } pct && pct * 100m == grupo.PorcentajeIva
                        ? delProducto.Cuenta
                        : CuentaIvaPorTasa.GetValueOrDefault(grupo.PorcentajeIva)
                          ?? throw new InvalidOperationException($"No hay cuenta de IVA descontable para la tasa {grupo.PorcentajeIva:0.##} %.");
            }

            var credito = cuentas.FirstOrDefault(c => !c.Debito && !c.Cuenta.StartsWith("236", StringComparison.Ordinal)
                                                     && !c.Cuenta.StartsWith("2408", StringComparison.Ordinal));
            var codigoCredito = credito?.Cuenta ?? (contado ? MotorFacturasProveedor.CuentaCaja : null)
                ?? throw new InvalidOperationException($"{etiqueta} no tiene cuenta por pagar para crédito.");
            if (cuentaCredito is not null && cuentaCredito != codigoCredito)
            {
                avisos.Add($"Los renglones tienen cuentas por pagar distintas ({cuentaCredito} y {codigoCredito}): se usa {cuentaCredito}.");
                seguras = false;
            }
            cuentaCredito ??= codigoCredito;
            nombreCredito ??= credito?.Nombre;

            foreach (var rete in cuentas.Where(c => !c.Debito && c.Cuenta.StartsWith("236", StringComparison.Ordinal))
                         .GroupBy(c => c.Cuenta[..4]).Select(g => g.First()))
                lineasRete.Add((rete, grupo.Base, grupo.Iva));

            renglones.Add(new RenglonGasto(grupo.PorcentajeIva, grupo.Base, grupo.Iva, elegido.Producto.IdInventario, elegido.Producto.Codigo,
                elegido.Producto.Unidad, gasto.Cuenta, cuentaIva, elegido.NombreCuenta));
        }

        var baseTotal = renglones.Sum(r => r.Base);
        var iva = renglones.Sum(r => r.Iva);

        // ---- Retenciones: por cuenta (renglones de conceptos distintos suman cada uno a la suya) ----
        var porCuenta = lineasRete.GroupBy(x => x.Cuenta.Cuenta)
            .Select(g => (g.First().Cuenta, Base: g.Sum(x => x.Base), Iva: g.Sum(x => x.Iva)))
            .ToList();

        var retefuente = new List<LineaAsiento>();
        var criteriosRete = new List<string>();
        foreach (var (c, b, _) in porCuenta.Where(x => x.Cuenta.Cuenta.StartsWith("2365", StringComparison.Ordinal)))
        {
            var pct = c.Porcentaje ?? 0m;
            var minimo = c.BaseMinima ?? 0m;
            if (pct <= 0)
                continue;
            if (b < minimo)
            {
                criteriosRete.Add($"{c.Nombre ?? c.Cuenta}: base menor a {Pesos(minimo)}, no aplica.");
                continue;
            }
            var valor = Math.Round(b * pct, 0, MidpointRounding.AwayFromZero);
            retefuente.Add(new LineaAsiento(c.Cuenta, $"Retención {pct * 100m:0.##} % ({c.Nombre ?? c.Cuenta})", 0m, valor, TipoLineaAsiento.ReteFuente, b, pct));
            criteriosRete.Add($"{c.Nombre ?? c.Cuenta}: {pct * 100m:0.##} % sobre {Pesos(b)}" + (minimo > 0 ? $" (aplica desde {Pesos(minimo)})." : "."));
        }
        if (porCuenta.All(x => !x.Cuenta.Cuenta.StartsWith("2365", StringComparison.Ordinal)))
            criteriosRete.Add("La cuenta no lleva retención en la fuente para este tipo de proveedor en WO.");

        var reteIca = new List<LineaAsiento>();
        string criterioIca;
        var tarifaIca = proveedor.AplicaReteIca ? MotorFacturasProveedor.TarifaIcaPorMil(proveedor.TarifaIca) : 0m;
        var cuentasIca = porCuenta.Where(x => x.Cuenta.Cuenta.StartsWith("2368", StringComparison.Ordinal)).ToList();
        if (cuentasIca.Count == 0)
            criterioIca = "La cuenta no lleva ReteICA para este tipo de proveedor en WO.";
        else if (tarifaIca == 0)
            criterioIca = "El proveedor no tiene ReteICA en WO.";
        else
        {
            var partes = new List<string>();
            foreach (var (c, b, _) in cuentasIca)
            {
                var minimo = c.BaseMinima ?? 0m;
                if (b < minimo)
                {
                    partes.Add($"base menor a {Pesos(minimo)}, no aplica");
                    continue;
                }
                var valor = Math.Round(b * tarifaIca / 1000m, 0, MidpointRounding.AwayFromZero);
                reteIca.Add(new LineaAsiento(c.Cuenta, $"ReteICA {tarifaIca:0.##} por mil", 0m, valor, TipoLineaAsiento.ReteIca, b, tarifaIca / 1000m));
                partes.Add($"{tarifaIca:0.##} por mil sobre {Pesos(b)}");
            }
            var corregida = tarifaIca != Math.Round(proveedor.TarifaIca * 1000m, 2);
            criterioIca = "Tarifa del proveedor: " + string.Join("; ", partes) + (corregida ? $" (en WO dice {proveedor.TarifaIca * 1000m:0.##}; se usa la real)." : ".");
        }

        var reteIva = new List<LineaAsiento>();
        foreach (var (c, _, ivaCuenta) in porCuenta.Where(x => x.Cuenta.Cuenta.StartsWith("2367", StringComparison.Ordinal)))
        {
            var pct = c.Porcentaje ?? 0m;
            if (pct <= 0 || ivaCuenta <= 0 || ivaCuenta < (c.BaseMinima ?? 0m)) continue;
            var valor = Math.Round(ivaCuenta * pct, 0, MidpointRounding.AwayFromZero);
            reteIva.Add(new LineaAsiento(c.Cuenta, $"ReteIVA {pct * 100m:0.##} %", 0m, valor, TipoLineaAsiento.ReteIva, ivaCuenta, pct));
            avisos.Add($"Se calcula ReteIVA de {Pesos(valor)} ({pct * 100m:0.##} % del IVA): revisar.");
            seguras = false;
        }

        var totalRete = retefuente.Sum(l => l.Credito);
        var totalIca = reteIca.Sum(l => l.Credito);
        var totalReteIva = reteIva.Sum(l => l.Credito);

        // ---- Historial del proveedor y lo que trae el XML: si contradicen el cálculo, revisar ----
        var nit = LectorFacturaElectronica.NormalizarNit(proveedor.Nit);
        var desde = factura.FechaEmision.AddDays(-reglas.HistorialDias);
        var historial = historialProveedor
            .Where(c => c.TieneDatosContables && c.Fecha >= desde && LectorFacturaElectronica.NormalizarNit(c.NitProveedor) == nit)
            .ToList();
        if (totalRete > 0)
        {
            var comparables = historial.Where(c => c.Base >= baseTotal * 0.5m).ToList();
            if (comparables.Count >= 2 && comparables.All(c => c.ReteFuente == 0))
            {
                seguras = false;
                avisos.Add($"WO calcula retención en la fuente, pero en sus {comparables.Count} facturas anteriores parecidas no se le aplicó: revisar.");
            }
        }
        else
        {
            var conRete = historial.Where(c => c.ReteFuente > 0 && c.Base <= baseTotal * 2m).ToList();
            if (conRete.Count >= 2 && conRete.Count == historial.Count(c => c.Base <= baseTotal * 2m))
            {
                seguras = false;
                avisos.Add($"No se calcula retención en la fuente, pero en sus {conRete.Count} facturas anteriores parecidas sí se le aplicó: revisar.");
            }
        }
        if (factura.ReteFuente > 0 && Math.Abs(factura.ReteFuente - totalRete) > reglas.ToleranciaPesos)
        {
            seguras = false;
            avisos.Add($"La factura trae retención en la fuente de {Pesos(factura.ReteFuente)} y el cálculo da {Pesos(totalRete)}.");
        }
        if (factura.ReteIca > 0 && Math.Abs(factura.ReteIca - totalIca) > reglas.ToleranciaPesos)
        {
            seguras = false;
            avisos.Add($"La factura trae ReteICA de {Pesos(factura.ReteIca)} y el cálculo da {Pesos(totalIca)}.");
        }
        if (factura.ReteIva > 0 && Math.Abs(factura.ReteIva - totalReteIva) > reglas.ToleranciaPesos)
        {
            seguras = false;
            avisos.Add($"La factura trae ReteIVA de {Pesos(factura.ReteIva)} y el cálculo da {Pesos(totalReteIva)}.");
        }

        if (ivaModificado)
        {
            seguras = false;
            avisos.Add($"Cambiaste el IVA de líneas del XML: la FCJ queda con IVA de {Pesos(iva)} y la factura trae {Pesos(factura.Iva)}.");
        }

        // Otros impuestos del XML (impuesto al consumo, bolsas…) que no son IVA: el total a pagar no cuadraría.
        var otros = factura.Total - factura.Subtotal - factura.Iva;
        if (Math.Abs(otros) > reglas.ToleranciaPesos)
        {
            seguras = false;
            avisos.Add($"El total de la factura ({Pesos(factura.Total)}) no es subtotal + IVA (diferencia {Pesos(otros)}: impuesto al consumo, descuentos…). " +
                       "La FCJ queda por subtotal + IVA: revisar.");
        }

        var neto = baseTotal + iva - totalRete - totalIca - totalReteIva;
        var nombre = renglones[0].NombreCuenta;
        var nota = $"FC {factura.Numero.Trim()} - {nombre}";

        var asiento = new List<LineaAsiento>();
        foreach (var g in renglones.GroupBy(r => r.CuentaGasto).OrderBy(g => g.Key))
            asiento.Add(new LineaAsiento(g.Key, g.First().NombreCuenta, g.Sum(r => r.Base), 0m, TipoLineaAsiento.Gasto));
        foreach (var g in renglones.Where(r => r.PorcentajeIva > 0).GroupBy(r => (Cuenta: r.CuentaIva!, r.PorcentajeIva)).OrderBy(g => g.Key.Cuenta))
            asiento.Add(new LineaAsiento(g.Key.Cuenta, $"IVA descontable {g.Key.PorcentajeIva:0.##} %", g.Sum(r => r.Iva), 0m,
                TipoLineaAsiento.Iva, g.Sum(r => r.Base), g.Key.PorcentajeIva / 100m));
        asiento.AddRange(reteIva);
        asiento.AddRange(retefuente);
        asiento.AddRange(reteIca);
        asiento.Add(new LineaAsiento(cuentaCredito!, contado ? "Caja general (contado)" : nombreCredito ?? "Cuentas por pagar", 0m, neto,
            contado ? TipoLineaAsiento.Caja : TipoLineaAsiento.Proveedores));

        var unaRete = retefuente.Count == 1 ? retefuente[0] : null;
        var propuesta = new FcjPropuesta(
            baseTotal, iva,
            totalRete, unaRete?.Porcentaje ?? 0m, unaRete?.Cuenta ?? (retefuente.Count > 0 ? retefuente[0].Cuenta : ""),
            string.Join(" ", criteriosRete),
            totalIca, reteIca.Count > 0 ? tarifaIca : 0m, criterioIca,
            contado, cuentaCredito!, neto, seguras, avisos, asiento, nota,
            CuentaReteIcaUsada: reteIca.Count > 0 ? reteIca[0].Cuenta : cuentasIca.Count > 0 ? cuentasIca[0].Cuenta.Cuenta : MotorFacturasProveedor.CuentaReteIca,
            ReteIva: totalReteIva);
        return new FcjGastoPropuesta(propuesta, renglones);
    }

    private static string Pesos(decimal valor) => valor.ToString("$#,##0;-$#,##0", System.Globalization.CultureInfo.GetCultureInfo("es-CO"));
}
