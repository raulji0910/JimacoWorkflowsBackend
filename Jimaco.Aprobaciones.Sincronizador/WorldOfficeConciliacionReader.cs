using Dapper;
using Jimaco.Aprobaciones.Negocio.DTOs;
using Jimaco.Aprobaciones.Negocio.FacturasProveedor;
using Microsoft.Data.SqlClient;

namespace Jimaco.Aprobaciones.Sincronizador;

/// <summary>
/// Lecturas (solo lectura) de World Office para la conciliación de facturas de proveedor
/// (2026-11-24). Mismo esquema que Ferrealiados, calibrado con el WO de Jimaco:
///  - OC: prefijo "OC"; costo = Cantidad × MontoMonetarioUnitario (TotalRenglon NO sirve en Jimaco:
///    a veces el doble, a veces menos, a veces NULL). Emisor = "elaborado por" (IdTerceroInterno).
///  - Factura de compra: prefijo "FCJ" (no "FC"). Número del proveedor completo en NúmDocumentoExterno
///    y la OC que cita Contabilidad en Personalizado1 ("20058", "19691-19583-19602").
/// </summary>
public class WorldOfficeConciliacionReader(string connectionString)
{
    private record CabeceraRow(int IdAsientoContable, decimal DocumentoNumero, DateTime Fecha, string? Identificacion,
        string? Nombre, string? Apellidos, string? EmisorNombre, string? EmisorApellidos, bool Anulada);

    private record FacturaCompraRow(int IdAsientoContable, decimal DocumentoNumero, DateTime Fecha, string? Identificacion,
        string? Nombre, string? Apellidos, string? DocExternoPrefijo, string? DocumentoExterno, string? Personalizado1, bool Anulada,
        int? IdFormaDePago, decimal? Base, decimal? Iva, decimal? ReteFuente, decimal? TasaReteFuente, string? CuentaReteFuente,
        decimal? ReteIca, decimal? ReteIva, decimal? ValorCaja, decimal? ValorProveedores);

    private record RemisionRow(int IdAsientoContable, decimal DocumentoNumero, DateTime Fecha, int? IdTercero, string? Identificacion,
        string? Nombre, string? Apellidos, string? DocumentoExterno, string? Nota, string? EmisorNombre, string? EmisorApellidos,
        bool Anulada, bool AplicaReteIca, decimal? TarifaIca, int? IdPropiedadRetencion, int? Plazo, int? IdDireccion);

    private record RenglonRemisionRow(int IdAsientoContable, int Renglon, int IdInventario, string? Codigo, string? Descripcion,
        decimal? Cantidad, decimal? ValorUnitario, decimal? Iva, string? Bodega, string? Unidad, decimal? NumeroOc,
        int? IdFcj, decimal? NumeroFcj, string? CuentaInventario, string? CuentaIva, int? FormaPagoOc,
        decimal? CantidadOc, decimal? ValorUnitarioOc);

    private record RenglonRow(int IdAsientoContable, string? Codigo, string? Descripcion, decimal? Cantidad,
        decimal? ValorUnitario, decimal? Iva);

    /// <summary>Todas las OC desde <paramref name="desde"/>, anuladas incluidas (marcadas).</summary>
    public async Task<IReadOnlyList<OrdenCompraEntradaDto>> ObtenerOrdenesCompraAsync(string prefijo, DateOnly desde, CancellationToken ct = default)
    {
        const string sqlCabeceras = """
            SELECT
                a.IdAsientoContable,
                a.DocumentoNúmero AS DocumentoNumero,
                a.Fecha,
                t.Identificacion,
                t.Nombre,
                t.Apellidos,
                e.Nombre    AS EmisorNombre,
                e.Apellidos AS EmisorApellidos,
                CAST(CASE WHEN a.senAnulado = -1 THEN 1 ELSE 0 END AS bit) AS Anulada
            FROM [CuentasContables - Asientos] a
            LEFT JOIN Terceros t ON t.IdTercero = a.IdTerceroExterno
            LEFT JOIN Terceros e ON e.IdTercero = a.IdTerceroInterno
            WHERE a.prefijo = @Prefijo AND a.Fecha >= @Desde;
            """;

        // IVA del renglón (CCA_M_Inventarios.Iva, fracción 0.19), no el de la ficha del producto: en la OC
        // se puede quitar o cambiar (caso OC 20345, 2026-12-02). Si el renglón no lo trae, el del producto.
        const string sqlRenglones = """
            SELECT
                c.IdAsientoContable,
                inv.CódigoInventario       AS Codigo,
                inv.Descripción            AS Descripcion,
                c.Cantidad,
                c.MontoMonetarioUnitario   AS ValorUnitario,
                COALESCE(c.Iva, inv.Iva) AS Iva
            FROM CCA_M_Inventarios c
            JOIN [CuentasContables - Asientos] a ON a.IdAsientoContable = c.IdAsientoContable
            LEFT JOIN Inventarios inv ON inv.IdInventario = c.IdInventario
            WHERE a.prefijo = @Prefijo AND a.Fecha >= @Desde
            ORDER BY c.IdAsientoContable, c.[Renglón];
            """;

        await using var conexion = new SqlConnection(connectionString);
        var parametros = new { Prefijo = prefijo, Desde = desde.ToDateTime(TimeOnly.MinValue) };
        var cabeceras = await conexion.QueryAsync<CabeceraRow>(new CommandDefinition(sqlCabeceras, parametros, commandTimeout: 300, cancellationToken: ct));
        var renglones = (await conexion.QueryAsync<RenglonRow>(new CommandDefinition(sqlRenglones, parametros, commandTimeout: 300, cancellationToken: ct)))
            .ToLookup(r => r.IdAsientoContable);

        return cabeceras.Select(c => new OrdenCompraEntradaDto(
                c.IdAsientoContable,
                (int)c.DocumentoNumero,
                DateOnly.FromDateTime(c.Fecha),
                c.Identificacion?.Trim() ?? "",
                $"{c.Nombre} {c.Apellidos}".Trim(),
                c.Anulada,
                renglones[c.IdAsientoContable]
                    .Select(r => new OrdenCompraRenglonEntradaDto(
                        r.Codigo?.Trim(),
                        r.Descripcion?.Trim() ?? "",
                        r.Cantidad ?? 0m,
                        r.ValorUnitario ?? 0m,
                        (r.Iva ?? 0m) * 100m))
                    .ToList(),
                NullSiVacio($"{c.EmisorNombre} {c.EmisorApellidos}")))
            .ToList();
    }

    /// <summary>
    /// Encabezados de las facturas de compra (FCJ) desde <paramref name="desde"/> (anuladas marcadas), con el
    /// resumen de su asiento (2026-12-04, facturas automáticas): base (inventario/gasto), IVA, retenciones y
    /// a qué cuenta quedó la deuda (caja o proveedores). Las 6.975 FCJ de 2026 cuadran con esta clasificación.
    /// </summary>
    public async Task<IReadOnlyList<FacturaCompraEntradaDto>> ObtenerFacturasCompraAsync(string prefijo, DateOnly desde, CancellationToken ct = default)
    {
        const string sql = """
            SELECT
                a.IdAsientoContable,
                a.DocumentoNúmero          AS DocumentoNumero,
                a.Fecha,
                t.Identificacion,
                t.Nombre,
                t.Apellidos,
                a.DocExternoPrefijo,
                a.NúmDocumentoExterno      AS DocumentoExterno,
                a.Personalizado1,
                CAST(CASE WHEN a.senAnulado = -1 THEN 1 ELSE 0 END AS bit) AS Anulada,
                a.IdFormaDePago,
                x.Base, x.Iva, x.ReteFuente, x.TasaReteFuente, x.CuentaReteFuente, x.ReteIca, x.ReteIva, x.ValorCaja, x.ValorProveedores
            FROM [CuentasContables - Asientos] a
            LEFT JOIN Terceros t ON t.IdTercero = a.IdTerceroExterno
            OUTER APPLY (
                SELECT
                    SUM(CASE WHEN c.CódigoCuentaContable LIKE '14%' OR c.CódigoCuentaContable LIKE '15%' OR c.CódigoCuentaContable LIKE '5%'
                              OR c.CódigoCuentaContable LIKE '6%' OR c.CódigoCuentaContable LIKE '7%' THEN d.Débito - d.Crédito ELSE 0 END) AS Base,
                    SUM(CASE WHEN c.CódigoCuentaContable LIKE '2408%' THEN d.Débito - d.Crédito ELSE 0 END) AS Iva,
                    SUM(CASE WHEN c.CódigoCuentaContable LIKE '2365%' THEN d.Crédito - d.Débito ELSE 0 END) AS ReteFuente,
                    MAX(CASE WHEN c.CódigoCuentaContable LIKE '2365%' THEN d.PorcRet END) AS TasaReteFuente,
                    MAX(CASE WHEN c.CódigoCuentaContable LIKE '2365%' THEN c.CódigoCuentaContable END) AS CuentaReteFuente,
                    SUM(CASE WHEN c.CódigoCuentaContable LIKE '2368%' THEN d.Crédito - d.Débito ELSE 0 END) AS ReteIca,
                    SUM(CASE WHEN c.CódigoCuentaContable LIKE '2367%' THEN d.Crédito - d.Débito ELSE 0 END) AS ReteIva,
                    SUM(CASE WHEN c.CódigoCuentaContable LIKE '1105%' THEN d.Crédito - d.Débito ELSE 0 END) AS ValorCaja,
                    SUM(CASE WHEN c.CódigoCuentaContable LIKE '2205%' OR c.CódigoCuentaContable LIKE '2335%' THEN d.Crédito - d.Débito ELSE 0 END) AS ValorProveedores
                FROM [CuentasContables - Asientos - Detalles] d
                JOIN CuentasContables c ON c.IdCuentaContable = d.IdCuentaContable
                WHERE d.IdAsientoContable = a.IdAsientoContable) x
            WHERE a.prefijo = @Prefijo AND a.Fecha >= @Desde;
            """;

        await using var conexion = new SqlConnection(connectionString);
        var filas = await conexion.QueryAsync<FacturaCompraRow>(new CommandDefinition(sql,
            new { Prefijo = prefijo, Desde = desde.ToDateTime(TimeOnly.MinValue) }, commandTimeout: 300, cancellationToken: ct));

        return filas.Select(f => new FacturaCompraEntradaDto(
                f.IdAsientoContable,
                (int)f.DocumentoNumero,
                DateOnly.FromDateTime(f.Fecha),
                f.Identificacion?.Trim() ?? "",
                $"{f.Nombre} {f.Apellidos}".Trim(),
                $"{f.DocExternoPrefijo?.Trim()}{f.DocumentoExterno?.Trim()}",
                f.Personalizado1?.Trim(),
                f.Anulada,
                f.Base is null
                    ? null
                    : new DatosContablesFacturaCompraDto(f.IdFormaDePago ?? 0, f.Base ?? 0, f.Iva ?? 0, f.ReteFuente ?? 0,
                        f.TasaReteFuente ?? 0, f.CuentaReteFuente?.Trim(), f.ReteIca ?? 0, f.ReteIva ?? 0, f.ValorCaja ?? 0,
                        f.ValorProveedores ?? 0)))
            .ToList();
    }

    /// <summary>
    /// Remisiones de proveedor (RPJ) desde <paramref name="desde"/> con sus renglones (2026-12-04, facturas
    /// automáticas). Por renglón: la OC que cruza (TipoRelacion 9), la FCJ que ya lo facturó (TipoRelacion 10,
    /// efecto -1; null = pendiente) y las cuentas de inventario e IVA de la contabilización del producto en WO
    /// (CCC_Inventario -> CCC_Detalles, documento FC, débito, crédito: TipoCuenta 3 inventario, 7 IVA).
    /// Un año de RPJ (~4.500, 10.000 renglones) tarda ~6 s.
    /// </summary>
    public async Task<IReadOnlyList<RemisionProveedorEntradaDto>> ObtenerRemisionesProveedorAsync(string prefijo, DateOnly desde, CancellationToken ct = default)
    {
        const string sqlCabeceras = """
            SELECT
                a.IdAsientoContable,
                a.DocumentoNúmero          AS DocumentoNumero,
                a.Fecha,
                a.IdTerceroExterno         AS IdTercero,
                t.Identificacion,
                t.Nombre,
                t.Apellidos,
                a.NúmDocumentoExterno      AS DocumentoExterno,
                CAST(a.Nota AS nvarchar(500)) AS Nota,
                e.Nombre                   AS EmisorNombre,
                e.Apellidos                AS EmisorApellidos,
                CAST(CASE WHEN a.senAnulado = -1 THEN 1 ELSE 0 END AS bit) AS Anulada,
                CAST(CASE WHEN t.AplicaReteIca = -1 THEN 1 ELSE 0 END AS bit) AS AplicaReteIca,
                t.TarifaIca,
                t.IdPropiedadRetencion,
                CAST(t.Plazo AS int)       AS Plazo,
                a.IdDirecciónExterno       AS IdDireccion
            FROM [CuentasContables - Asientos] a
            LEFT JOIN Terceros t ON t.IdTercero = a.IdTerceroExterno
            LEFT JOIN Terceros e ON e.IdTercero = a.IdTerceroInterno
            WHERE a.prefijo = @Prefijo AND a.Fecha >= @Desde;
            """;

        const string sqlRenglones = """
            SELECT
                m.IdAsientoContable,
                m.Renglón                  AS Renglon,
                m.IdInventario,
                inv.CódigoInventario       AS Codigo,
                inv.Descripción            AS Descripcion,
                m.Cantidad,
                m.MontoMonetarioUnitario   AS ValorUnitario,
                COALESCE(m.Iva, inv.Iva)   AS Iva,
                CAST(m.IdBodegaInventario AS nvarchar(50)) AS Bodega,
                CAST(m.UnidadDeMedida AS nvarchar(50))     AS Unidad,
                oc.Numero                  AS NumeroOc,
                fc.IdAsientoContable       AS IdFcj,
                fc.Numero                  AS NumeroFcj,
                cta.CuentaInventario,
                cta.CuentaIva,
                oc.IdFormaDePago           AS FormaPagoOc,
                oc.Cantidad                AS CantidadOc,
                oc.MontoMonetarioUnitario  AS ValorUnitarioOc
            FROM CCA_M_Inventarios m
            JOIN [CuentasContables - Asientos] a ON a.IdAsientoContable = m.IdAsientoContable
            LEFT JOIN Inventarios inv ON inv.IdInventario = m.IdInventario
            OUTER APPLY (
                SELECT TOP 1 ao.DocumentoNúmero AS Numero, ao.IdFormaDePago, mo.Cantidad, mo.MontoMonetarioUnitario
                FROM [Documentos Cruces] dc
                JOIN CCA_M_Inventarios mo ON mo.Renglón = dc.DocOrigen
                JOIN [CuentasContables - Asientos] ao ON ao.IdAsientoContable = mo.IdAsientoContable AND ao.prefijo = 'OC'
                WHERE dc.Renglon = m.Renglón AND dc.TipoRelacion = 9 AND dc.Efecto = -1) oc
            OUTER APPLY (
                SELECT TOP 1 af.IdAsientoContable, af.DocumentoNúmero AS Numero
                FROM [Documentos Cruces] dc
                JOIN CCA_M_Inventarios mf ON mf.Renglón = dc.Renglon
                JOIN [CuentasContables - Asientos] af ON af.IdAsientoContable = mf.IdAsientoContable
                     AND af.senAnulado <> -1 AND af.IdAsientoContable <> m.IdAsientoContable
                WHERE dc.DocOrigen = m.Renglón AND dc.TipoRelacion = 10 AND dc.Efecto = -1) fc
            OUTER APPLY (
                SELECT
                    MAX(CASE WHEN d.TipoCuenta = 3 THEN c.CódigoCuentaContable END) AS CuentaInventario,
                    MAX(CASE WHEN d.TipoCuenta = 7 THEN c.CódigoCuentaContable END) AS CuentaIva
                FROM CCC_Inventario ci
                JOIN CCC_Detalles d ON d.IdContabilizacion = ci.IdContabilizacion
                     AND d.IdCuentaContableDocumento = 'FC' AND d.Manejo = 'Débito' AND d.IdFormaDePago = 2
                JOIN CuentasContables c ON c.IdCuentaContable = d.IdCuentaContable
                WHERE ci.IdInventario = m.IdInventario) cta
            WHERE a.prefijo = @Prefijo AND a.Fecha >= @Desde
            ORDER BY m.IdAsientoContable, m.Renglón;
            """;

        await using var conexion = new SqlConnection(connectionString);
        var parametros = new { Prefijo = prefijo, Desde = desde.ToDateTime(TimeOnly.MinValue) };
        var cabeceras = await conexion.QueryAsync<RemisionRow>(new CommandDefinition(sqlCabeceras, parametros, commandTimeout: 300, cancellationToken: ct));
        var renglones = (await conexion.QueryAsync<RenglonRemisionRow>(new CommandDefinition(sqlRenglones, parametros, commandTimeout: 300, cancellationToken: ct)))
            .ToLookup(r => r.IdAsientoContable);

        return cabeceras.Select(c => new RemisionProveedorEntradaDto(
                c.IdAsientoContable,
                (int)c.DocumentoNumero,
                DateOnly.FromDateTime(c.Fecha),
                c.IdTercero ?? 0,
                c.Identificacion?.Trim() ?? "",
                $"{c.Nombre} {c.Apellidos}".Trim(),
                NullSiVacio(string.IsNullOrWhiteSpace(c.DocumentoExterno) ? c.Nota ?? "" : c.DocumentoExterno),
                NullSiVacio($"{c.EmisorNombre} {c.EmisorApellidos}"),
                c.Anulada,
                c.AplicaReteIca,
                c.TarifaIca ?? 0m,
                c.IdPropiedadRetencion,
                renglones[c.IdAsientoContable]
                    .Select(r => new RemisionProveedorRenglonEntradaDto(
                        r.Renglon,
                        r.IdInventario,
                        r.Codigo?.Trim(),
                        r.Descripcion?.Trim() ?? "",
                        r.Cantidad ?? 0m,
                        r.ValorUnitario ?? 0m,
                        (r.Iva ?? 0m) * 100m,
                        r.Bodega?.Trim(),
                        r.Unidad?.Trim(),
                        r.CuentaInventario?.Trim(),
                        r.CuentaIva?.Trim(),
                        r.NumeroOc is null ? null : (int)r.NumeroOc,
                        r.IdFcj,
                        r.NumeroFcj is null ? null : (int)r.NumeroFcj,
                        r.FormaPagoOc,
                        r.CantidadOc,
                        r.ValorUnitarioOc))
                    .ToList(),
                c.Plazo ?? 0,
                c.IdDireccion))
            .ToList();
    }

    private record ProductoGastoRow(int IdInventario, string? Codigo, string? Descripcion, string? Unidad, int IdContabilizacion);
    private record CuentaGastoRow(int IdContabilizacion, int FormaPago, int IdPropiedadRetencion, bool Debito, string? Cuenta, string? Nombre,
        decimal? BaseMinima, decimal? Porcentaje);
    private record TerceroGastoRow(int IdTercero, string? Identificacion, string? Nombre, string? Apellidos, int? IdPropiedadRetencion,
        bool AplicaReteIca, decimal? TarifaIca, int? Plazo, int? IdDireccion);
    private record ProductoRecienteRow(int IdTercero, string? Codigo, int N);

    /// <summary>
    /// FCJ de gasto (2026-12-09): los productos de SERVICIO de WO (IdInventarioClase 3, activos) con esos códigos y su
    /// contabilización del documento FC (contado y crédito, todos los tipos de proveedor), con la base mínima y el
    /// porcentaje de cada cuenta de retención (CCC_R_Tarifas); y la ficha tributaria de los proveedores de esos NIT con los
    /// productos de servicio de sus FCJ de gasto del último año (el más usado primero).
    /// </summary>
    public async Task<CatalogoGastoEntradaDto> ObtenerCatalogoGastoAsync(IReadOnlyList<string> codigos, IReadOnlyList<string> nits, string prefijoFactura,
        CancellationToken ct = default)
    {
        await using var conexion = new SqlConnection(connectionString);
        var productos = new List<ProductoGastoRow>();
        foreach (var lote in codigos.Chunk(1000))
            productos.AddRange(await conexion.QueryAsync<ProductoGastoRow>(new CommandDefinition("""
                SELECT i.IdInventario, LTRIM(RTRIM(i.CódigoInventario)) AS Codigo, i.Descripción AS Descripcion,
                       CAST(i.UnidadDeMedida AS nvarchar(30)) AS Unidad, ci.IdContabilizacion
                FROM Inventarios i
                JOIN CCC_Inventario ci ON ci.IdInventario = i.IdInventario
                WHERE i.IdInventarioClase = 3 AND i.Activo = -1 AND LTRIM(RTRIM(i.CódigoInventario)) IN @Codigos;
                """, new { Codigos = lote }, commandTimeout: 120, cancellationToken: ct)));

        var contabilizaciones = productos.Select(p => p.IdContabilizacion).Distinct().ToList();
        var cuentas = new List<CuentaGastoRow>();
        foreach (var lote in contabilizaciones.Chunk(1000))
            cuentas.AddRange(await conexion.QueryAsync<CuentaGastoRow>(new CommandDefinition("""
                SELECT DISTINCT d.IdContabilizacion, d.IdFormaDePago AS FormaPago, ISNULL(d.IdPropiedadRetencion, 1) AS IdPropiedadRetencion,
                       CAST(CASE WHEN d.Manejo LIKE 'D%' THEN 1 ELSE 0 END AS bit) AS Debito,
                       LTRIM(RTRIM(c.CódigoCuentaContable)) AS Cuenta, LTRIM(RTRIM(c.CuentaContable)) AS Nombre,
                       tr.Base AS BaseMinima, tr.Porcentaje
                FROM CCC_Detalles d
                JOIN CuentasContables c ON c.IdCuentaContable = d.IdCuentaContable
                LEFT JOIN CCC_R_Tarifas tr ON tr.IdCuentaContable = d.IdCuentaContable
                WHERE d.IdCuentaContableDocumento = 'FC' AND d.IdFormaDePago IN (1, 2) AND ISNULL(d.ElimReg, 0) = 0
                  AND d.IdContabilizacion IN @Ids;
                """, new { Ids = lote }, commandTimeout: 120, cancellationToken: ct)));
        var cuentasPorContabilizacion = cuentas.ToLookup(c => c.IdContabilizacion);

        var terceros = new List<TerceroGastoRow>();
        foreach (var lote in nits.Chunk(1000))
            terceros.AddRange(await conexion.QueryAsync<TerceroGastoRow>(new CommandDefinition("""
                SELECT t.IdTercero, LTRIM(RTRIM(t.Identificacion)) AS Identificacion, t.Nombre, t.Apellidos, t.IdPropiedadRetencion,
                       CAST(CASE WHEN t.AplicaReteIca = -1 THEN 1 ELSE 0 END AS bit) AS AplicaReteIca, t.TarifaIca, CAST(t.Plazo AS int) AS Plazo,
                       (SELECT TOP 1 dd.IdTerceroDireccion FROM [Terceros - Direcciones] dd WHERE dd.IdTercero = t.IdTercero
                        ORDER BY CASE WHEN ISNULL(dd.senDirecPpal, 0) <> 0 THEN 0 ELSE 1 END, dd.IdTerceroDireccion) AS IdDireccion
                FROM Terceros t
                WHERE LTRIM(RTRIM(t.Identificacion)) IN @Nits;
                """, new { Nits = lote }, commandTimeout: 120, cancellationToken: ct)));

        var recientes = new List<ProductoRecienteRow>();
        foreach (var lote in terceros.Select(t => t.IdTercero).Distinct().Chunk(1000))
            recientes.AddRange(await conexion.QueryAsync<ProductoRecienteRow>(new CommandDefinition("""
                SELECT a.IdTerceroExterno AS IdTercero, LTRIM(RTRIM(i.CódigoInventario)) AS Codigo, COUNT(*) AS N
                FROM [CuentasContables - Asientos] a
                JOIN CCA_M_Inventarios m ON m.IdAsientoContable = a.IdAsientoContable
                JOIN Inventarios i ON i.IdInventario = m.IdInventario AND i.IdInventarioClase = 3
                WHERE a.prefijo = @Prefijo AND a.IdCuentaContableDocumento = 'FC' AND a.senAnulado <> -1
                  AND a.Fecha >= DATEADD(day, -365, GETDATE()) AND a.IdTerceroExterno IN @Ids
                GROUP BY a.IdTerceroExterno, LTRIM(RTRIM(i.CódigoInventario));
                """, new { Prefijo = prefijoFactura, Ids = lote }, commandTimeout: 120, cancellationToken: ct)));
        var recientesPorTercero = recientes.ToLookup(r => r.IdTercero);

        return new CatalogoGastoEntradaDto(
            productos.Select(p => new ProductoGastoEntradaDto(
                    p.IdInventario,
                    p.Codigo?.Trim() ?? "",
                    p.Descripcion?.Trim() ?? "",
                    p.Unidad?.Trim(),
                    cuentasPorContabilizacion[p.IdContabilizacion]
                        .Where(c => !string.IsNullOrWhiteSpace(c.Cuenta))
                        .Select(c => new CuentaContabilizacionGasto(c.FormaPago, c.IdPropiedadRetencion, c.Debito, c.Cuenta!.Trim(), c.Nombre?.Trim(),
                            c.BaseMinima, c.Porcentaje))
                        .ToList()))
                .ToList(),
            terceros.Select(t => new TerceroProveedorEntradaDto(
                    t.IdTercero,
                    t.Identificacion ?? "",
                    $"{t.Nombre} {t.Apellidos}".Trim(),
                    t.IdPropiedadRetencion,
                    t.AplicaReteIca,
                    t.TarifaIca ?? 0m,
                    t.Plazo ?? 0,
                    t.IdDireccion,
                    recientesPorTercero[t.IdTercero].OrderByDescending(r => r.N).Select(r => r.Codigo?.Trim() ?? "").Where(c => c.Length > 0).Take(8).ToList()))
                .ToList());
    }

    private static string? NullSiVacio(string texto) => string.IsNullOrWhiteSpace(texto) ? null : texto.Trim();
}
