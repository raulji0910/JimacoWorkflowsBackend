using System.Data;
using Dapper;
using Jimaco.Aprobaciones.Negocio.DTOs;
using Jimaco.Aprobaciones.Negocio.FacturasProveedor;
using Microsoft.Data.SqlClient;
using static Jimaco.Aprobaciones.Sincronizador.FacturaCompraWriter;

namespace Jimaco.Aprobaciones.Sincronizador;

/// <summary>
/// Graba en World Office la FCJ de GASTO que Contabilidad aprobó en el portal (facturas de proveedor sin OC/RPJ,
/// 2026-12-09). Es la factura que Camilo graba a mano como documento <b>FC</b> (no CREM) con un producto de SERVICIO
/// cuyo código es la cuenta del gasto. Plantillas: FCJ 22179 (IdAsientoContable 130627, crédito, retefuente) y
/// FCJ 22314 (134621, contado). Deja exactamente:
/// <list type="bullet">
/// <item>1 encabezado en <c>[CuentasContables - Asientos]</c> tipo FC: fecha = la de la factura, NúmDocumentoExterno =
/// número del proveedor, IdTerceroInterno = quien aprobó, forma de pago 1 contado / 2 crédito, nota "FC &lt;factura&gt; - ...";</item>
/// <item>1 renglón por tasa de IVA en <c>CCA_M_Inventarios</c>: el producto de servicio, cantidad 1, valor = base, Iva =
/// tasa, bodega "Uno", Clasif_Peru 19, sin documento origen ni cruces;</item>
/// <item>el asiento en <c>[CuentasContables - Asientos - Detalles]</c>: gasto (Clasif 19), IVA (Clasif 19 + BaseRet/PorcRet),
/// retenciones (BaseRet/PorcRet; la retefuente además PagoRet) y la deuda: proveedores (AbonaADocumento = el propio
/// renglón, vencimiento = fecha + Terceros.Plazo) o caja (vencimiento = fecha);</item>
/// <item>1 fila en <c>TotalesDocumentos</c> = base + IVA.</item>
/// </list>
/// Todo en una transacción. Número = mayor de FC + prefijo + 1 con bloqueo; si WO rechaza la llave, se reintenta.
/// Antes de grabar busca si el proveedor ya tiene esa factura en WO (FC o CREM vigente): si Contabilidad la hizo a mano, no duplica.
/// </summary>
public class FacturaGastoWriter(string connectionString, string nomPc, string columnaMarca)
{
    private const int MaximoIntentos = 3;
    private const string TipoDocumento = "FC";
    // Clasif_Peru de renglones, gasto e IVA en las FCJ de gasto revisadas (las de inventario usan 17).
    private const int ClasifPeru = 19;
    private const string Bodega = "Uno";
    private static readonly string[] ColumnasPersonalizadas = Enumerable.Range(1, 15).Select(n => $"Personalizado{n}").ToArray();

    /// <summary>El prefijo tiene que estar habilitado para "Factura de compra" (FC) en WO (al 2026-12-09: FCJ y FCJ-2 sí).</summary>
    public async Task<bool> PrefijoHabilitadoAsync(string prefijo, CancellationToken ct = default)
    {
        await using var conexion = new SqlConnection(connectionString);
        await conexion.OpenAsync(ct);
        return await conexion.ExecuteScalarAsync<bool>(new CommandDefinition("""
            SELECT CASE WHEN EXISTS (
                SELECT 1 FROM CuentasContables_Asientos_Prefijos p
                JOIN CuentasContables_Asientos_Prefijos_Detalle d ON d.IdPrefijo = p.IdPrefijo
                WHERE p.Prefijo = @Prefijo AND d.IdCuentaContableDocumento = @Tipo) THEN 1 ELSE 0 END;
            """, new { Prefijo = prefijo.Trim(), Tipo = TipoDocumento }, cancellationToken: ct));
    }

    public async Task<CreacionFacturaCompraResultado> CrearAsync(PendienteFacturaGastoDto pendiente, CancellationToken ct = default)
    {
        if (!ColumnasPersonalizadas.Contains(columnaMarca) || columnaMarca == "Personalizado1")
            return CreacionFacturaCompraResultado.ConConflicto($"Columna de marca inválida en la configuración: {columnaMarca}.");

        for (var intento = 1; ; intento++)
        {
            try
            {
                return await IntentarCrearAsync(pendiente, ct);
            }
            catch (SqlException ex) when (ex.Message.Contains("La llave ya existe", StringComparison.OrdinalIgnoreCase) && intento < MaximoIntentos)
            {
                Console.WriteLine($"[{DateTime.Now:s}]     El número de la factura de gasto se usó al mismo tiempo en WO, reintentando ({intento}/{MaximoIntentos})...");
            }
        }
    }

    private async Task<CreacionFacturaCompraResultado> IntentarCrearAsync(PendienteFacturaGastoDto pendiente, CancellationToken ct)
    {
        var d = pendiente.Datos;
        var p = d.Propuesta;
        var prefijo = pendiente.Prefijo.Trim();
        var marca = Marca(pendiente.CreacionId);
        var fecha = d.Fecha.ToDateTime(TimeOnly.MinValue);
        var numeroFactura = d.NumeroFactura.Trim();

        await using var conexion = new SqlConnection(connectionString);
        await conexion.OpenAsync(ct);

        // 1. ¿Ya se grabó en una corrida anterior (y falló el aviso a la Api)?
        var existente = await conexion.QueryFirstOrDefaultAsync<ExistenteRow>(new CommandDefinition($"""
            SELECT TOP 1 IdAsientoContable, prefijo AS Prefijo, DocumentoNúmero AS DocumentoNumero
            FROM [CuentasContables - Asientos]
            WHERE IdEmpresa = 1 AND IdCuentaContableDocumento = @Tipo AND prefijo = @Prefijo AND NomPc = @NomPc AND {columnaMarca} = @Marca
            ORDER BY IdAsientoContable DESC;
            """, new { Tipo = TipoDocumento, Prefijo = prefijo, NomPc = nomPc, Marca = marca }, cancellationToken: ct));
        if (existente is not null)
            return new CreacionFacturaCompraResultado(ResultadoCreacionFacturaCompra.YaExistia, existente.Prefijo, existente.DocumentoNumero, existente.IdAsientoContable);

        if (d.Renglones.Count == 0)
            return CreacionFacturaCompraResultado.ConConflicto("La factura no tiene renglones.");
        if (d.FormaPago is not (MotorFacturasGasto.FormaPagoContado or MotorFacturasGasto.FormaPagoCredito))
            return CreacionFacturaCompraResultado.ConConflicto($"Forma de pago inválida ({d.FormaPago}).");
        var debitos = p.Asiento.Sum(l => l.Debito);
        var creditos = p.Asiento.Sum(l => l.Credito);
        if (debitos != creditos || debitos != p.Base + p.Iva)
            return CreacionFacturaCompraResultado.ConConflicto($"El asiento aprobado no cuadra (débitos {debitos:N2}, créditos {creditos:N2}).");
        if (d.Renglones.Sum(r => r.Base) != p.Base || d.Renglones.Sum(r => r.Iva) != p.Iva)
            return CreacionFacturaCompraResultado.ConConflicto("Los renglones aprobados no suman la base y el IVA de la factura.");

        await using var tx = (SqlTransaction)await conexion.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);

        // 2. Proveedor y "elaborado por".
        var proveedor = await conexion.QueryFirstOrDefaultAsync<TerceroRow>(new CommandDefinition(
            "SELECT LTRIM(RTRIM(Identificacion)) AS Identificacion, CAST(ISNULL(Plazo, 0) AS int) AS Plazo FROM Terceros WHERE IdTercero = @Id;",
            new { Id = d.IdTerceroProveedor }, tx, cancellationToken: ct));
        if (proveedor is null)
            return await Abortar(tx, "El proveedor ya no existe en World Office.", ct);
        if (SoloDigitos(proveedor.Identificacion) != SoloDigitos(d.NitProveedor))
            return await Abortar(tx, $"El proveedor cambió de identificación en World Office ({proveedor.Identificacion}, se esperaba {d.NitProveedor}).", ct);
        if (!await conexion.ExecuteScalarAsync<bool>(new CommandDefinition(
                "SELECT CASE WHEN EXISTS (SELECT 1 FROM Terceros WHERE IdTercero = @Id) THEN 1 ELSE 0 END;",
                new { Id = d.IdTerceroElabora }, tx, cancellationToken: ct)))
            return await Abortar(tx, $"El tercero \"elaborado por\" ({d.IdTerceroElabora}) no existe en World Office.", ct);

        // 3. ¿El proveedor ya tiene esta factura en WO (FC o CREM vigente, hecha a mano)? Bloquea para que nadie la grabe a la vez.
        var duplicada = await conexion.QueryFirstOrDefaultAsync<ExistenteRow>(new CommandDefinition("""
            SELECT TOP 1 IdAsientoContable, prefijo AS Prefijo, DocumentoNúmero AS DocumentoNumero
            FROM [CuentasContables - Asientos] WITH (UPDLOCK, HOLDLOCK)
            WHERE IdEmpresa = 1 AND IdCuentaContableDocumento IN ('FC', 'CREM') AND IdTerceroExterno = @IdTercero AND senAnulado <> -1
              AND (LTRIM(RTRIM(NúmDocumentoExterno)) = @Numero OR Nota LIKE '% ' + @Numero + ' -%');
            """, new { IdTercero = d.IdTerceroProveedor, Numero = numeroFactura }, tx, cancellationToken: ct));
        if (duplicada is not null)
            return await Abortar(tx, $"El proveedor ya tiene la factura {numeroFactura} en World Office ({duplicada.Prefijo?.Trim()} {duplicada.DocumentoNumero:0}). No se grabó nada.", ct);

        // 4. Productos de servicio de los renglones: existen, son de servicio y activos, y no cambiaron de código.
        var unidades = new Dictionary<int, string?>();
        foreach (var r in d.Renglones)
        {
            var producto = await conexion.QueryFirstOrDefaultAsync<ProductoRow>(new CommandDefinition("""
                SELECT LTRIM(RTRIM(CódigoInventario)) AS Codigo, CAST(UnidadDeMedida AS nvarchar(30)) AS Unidad,
                       CAST(CASE WHEN IdInventarioClase = 3 AND Activo = -1 THEN 1 ELSE 0 END AS bit) AS Valido
                FROM Inventarios WHERE IdInventario = @Id;
                """, new { Id = r.IdInventario }, tx, cancellationToken: ct));
            if (producto is null || !producto.Valido)
                return await Abortar(tx, $"El producto de servicio {r.CodigoProducto} ya no existe o no está activo en World Office.", ct);
            if (!string.Equals(producto.Codigo, r.CodigoProducto.Trim(), StringComparison.OrdinalIgnoreCase))
                return await Abortar(tx, $"El producto {r.CodigoProducto} cambió de código en World Office ({producto.Codigo}).", ct);
            unidades[r.IdInventario] = producto.Unidad?.Trim();
        }

        // 5. Cuentas contables del asiento.
        var cuentas = new Dictionary<string, int>();
        foreach (var codigo in p.Asiento.Select(l => l.Cuenta).Distinct())
        {
            var ids = (await conexion.QueryAsync<int>(new CommandDefinition(
                "SELECT IdCuentaContable FROM CuentasContables WHERE CódigoCuentaContable = @Codigo;",
                new { Codigo = codigo }, tx, cancellationToken: ct))).ToList();
            if (ids.Count != 1)
                return await Abortar(tx, $"La cuenta {codigo} no existe (o está repetida) en World Office.", ct);
            cuentas[codigo] = ids[0];
        }

        // 6. Sucursal del proveedor: la de la ficha; si no, la principal.
        var idDireccion = d.IdDireccionProveedor ?? await conexion.ExecuteScalarAsync<int?>(new CommandDefinition("""
            SELECT TOP 1 IdTerceroDireccion FROM [Terceros - Direcciones]
            WHERE IdTercero = @IdTercero ORDER BY CASE WHEN ISNULL(senDirecPpal, 0) <> 0 THEN 0 ELSE 1 END, IdTerceroDireccion;
            """, new { IdTercero = d.IdTerceroProveedor }, tx, cancellationToken: ct));

        var largoNota = await LargoColumnaAsync(conexion, tx, "[dbo].[CuentasContables - Asientos]", "Nota", ct);
        var largoExterno = await LargoColumnaAsync(conexion, tx, "[dbo].[CuentasContables - Asientos]", "NúmDocumentoExterno", ct);
        var largoUsuario = await LargoColumnaAsync(conexion, tx, "[dbo].[CuentasContables - Asientos]", "IdUsuarioWO", ct);
        var largoNotaDetalle = await LargoColumnaAsync(conexion, tx, "[dbo].[CuentasContables - Asientos - Detalles]", "Nota", ct);
        if (numeroFactura.Length > largoExterno)
            return await Abortar(tx, $"El número de factura \"{numeroFactura}\" no cabe en World Office ({largoExterno} caracteres).", ct);

        // 7. Número: el mayor de FC + prefijo, bloqueando hasta el commit.
        var numero = await conexion.ExecuteScalarAsync<decimal>(new CommandDefinition("""
            SELECT ISNULL(MAX(DocumentoNúmero), 0) + 1
            FROM [CuentasContables - Asientos] WITH (UPDLOCK, HOLDLOCK)
            WHERE IdEmpresa = 1 AND IdCuentaContableDocumento = @Tipo AND prefijo = @Prefijo;
            """, new { Tipo = TipoDocumento, Prefijo = prefijo }, tx, cancellationToken: ct));

        // 8. Encabezado (columnas de la FCJ 22179 + la marca).
        var usuario = Recortar(d.UsuarioWO, largoUsuario);
        var idAsiento = await conexion.ExecuteScalarAsync<int>(new CommandDefinition($"""
            INSERT INTO [CuentasContables - Asientos]
                (IdEmpresa, IdCuentaContableDocumento, prefijo, DocumentoNúmero, Fecha,
                 IdTerceroExterno, IdDirecciónExterno, NúmDocumentoExterno, IdTerceroInterno, Nota, Verificado, IdFormaDePago,
                 PerPagosGrande, Prestamo, NumPagos, InteresMensual, Edad, ClubDeAmigos, NumNinos, NumAdultos,
                 NomPc, senDomicilio, senAnulado, senCreadoEvento, senBloqueado, IdProvResolFactura,
                 Fecha_Emision_Prov_Peru, IdUsuario, HoraRegistro, IdUsuarioWO, senElectronico, {columnaMarca})
            VALUES
                (1, @Tipo, @Prefijo, @Numero, @Fecha,
                 @IdTercero, @IdDireccion, @Externo, @IdElabora, @Nota, 0, @FormaPago,
                 0, 0, 0, 0, 0, 0, 0, 0,
                 @NomPc, 0, 0, 0, 0, '',
                 @Fecha, @Usuario, GETDATE(), @Usuario, 0, @Marca);
            SELECT CAST(SCOPE_IDENTITY() AS int);
            """, new
        {
            Tipo = TipoDocumento, Prefijo = prefijo, Numero = numero, Fecha = fecha, IdTercero = d.IdTerceroProveedor, IdDireccion = idDireccion,
            Externo = numeroFactura, IdElabora = d.IdTerceroElabora, Nota = Recortar(p.Nota, largoNota), d.FormaPago,
            NomPc = nomPc, Usuario = usuario, Marca = marca
        }, tx, cancellationToken: ct));

        // 9. Renglones: un producto de servicio por tasa de IVA, cantidad 1, valor = base.
        foreach (var r in d.Renglones)
        {
            await conexion.ExecuteAsync(new CommandDefinition("""
                INSERT INTO CCA_M_Inventarios
                    (IdAsientoContable, IdInventario, IdBodegaInventario, Cantidad, UnidadDeMedida, MontoMonetarioUnitario, Iva,
                     FactorConversiónMovimientoABodega, FactorConversiónMovimientoAInventario, IdTercero, Nota, Vencimiento, Verificado,
                     Dcto, Invisible, CostoPromedio, senImpreso, TotalRenglon, Nivel, IdDocOrigen, SenCruzado, MontoUnitarioExt,
                     ImpoConsumo, SenNoAuditar, SenIvaAlCosto, Cantidad_Conversion, Valor_Conversion, Clasif_Peru, PorcImpoConsumo,
                     DevSeriales, CostoPromedio_Conversion, SenReserva, HoraRegistro, senObsequio, SenImpoConsumoAlCosto)
                VALUES
                    (@IdAsiento, @IdInventario, @Bodega, 1, @Unidad, @Base, @Iva,
                     1, 1, @IdTercero, NULL, @Fecha, 0,
                     0, 0, 0, 0, 0, 0, NULL, 0, 0,
                     0, -1, 0, 1, @Base, @Clasif, 0,
                     NULL, 0, 0, GETDATE(), 0, 0);
                """, new
            {
                IdAsiento = idAsiento, r.IdInventario, Bodega, Unidad = unidades[r.IdInventario] ?? r.Unidad ?? "Und.", r.Base,
                Iva = r.PorcentajeIva / 100m, IdTercero = d.IdTerceroProveedor, Fecha = fecha, Clasif = ClasifPeru
            }, tx, cancellationToken: ct));
        }

        // 10. Asiento.
        var vencimiento = d.FormaPago == MotorFacturasGasto.FormaPagoCredito ? fecha.AddDays(proveedor.Plazo) : fecha;
        var notaDetalle = Recortar(p.Nota, largoNotaDetalle);
        foreach (var l in p.Asiento)
        {
            var conBase = l.Tipo is TipoLineaAsiento.Iva or TipoLineaAsiento.ReteFuente or TipoLineaAsiento.ReteIca or TipoLineaAsiento.ReteIva;
            var esDeuda = l.Tipo is TipoLineaAsiento.Proveedores or TipoLineaAsiento.Caja;
            var idDetalle = await conexion.ExecuteScalarAsync<int>(new CommandDefinition("""
                INSERT INTO [CuentasContables - Asientos - Detalles]
                    (IdAsientoContable, IdCuentaContable, Débito, Crédito, IdTercero, Nota, Verificado, SenEntregado, SenEnviadoConcil,
                     PorcRet, BaseRet, PagoRet, senalAXI, Impto_Banc_Exento, SenMovBogota, IVACosto, SenCajaMenorDet, Clasif_Peru,
                     ImpoConsumoCosto, SenalExcNIIFS, SenNoDeducible, Vencimiento, HoraRegistro)
                VALUES
                    (@IdAsiento, @IdCuenta, @Debito, @Credito, @IdTercero, @Nota, 0, 0, 0,
                     @PorcRet, @BaseRet, @PagoRet, 0, 0, 0, 0, 0, @Clasif,
                     0, 0, 0, @Vencimiento, GETDATE());
                SELECT CAST(SCOPE_IDENTITY() AS int);
                """, new
            {
                IdAsiento = idAsiento, IdCuenta = cuentas[l.Cuenta], l.Debito, l.Credito, IdTercero = d.IdTerceroProveedor, Nota = notaDetalle,
                PorcRet = conBase ? l.Porcentaje : null, BaseRet = conBase ? l.BaseRetencion : null,
                PagoRet = l.Tipo == TipoLineaAsiento.ReteFuente ? l.BaseRetencion : null,
                Clasif = l.Tipo is TipoLineaAsiento.Gasto or TipoLineaAsiento.Iva ? ClasifPeru : (int?)null,
                Vencimiento = esDeuda ? vencimiento : (DateTime?)null
            }, tx, cancellationToken: ct));

            // La deuda con el proveedor queda abierta para el CE: se abona a sí misma (como la graba Camilo). La caja no.
            if (l.Tipo == TipoLineaAsiento.Proveedores)
                await conexion.ExecuteAsync(new CommandDefinition(
                    "UPDATE [CuentasContables - Asientos - Detalles] SET AbonaADocumento = @Id WHERE IdDocumentoDetalle = @Id;",
                    new { Id = idDetalle }, tx, cancellationToken: ct));
        }

        // 11. Total del documento: base + IVA (antes de retenciones).
        var total = p.Base + p.Iva;
        var idEsIdentidad = await conexion.ExecuteScalarAsync<int?>(new CommandDefinition(
            "SELECT COLUMNPROPERTY(OBJECT_ID('dbo.TotalesDocumentos'), 'Id', 'IsIdentity');", transaction: tx, cancellationToken: ct)) == 1;
        await conexion.ExecuteAsync(new CommandDefinition(idEsIdentidad
            ? "INSERT INTO TotalesDocumentos (IdAsientoContable, ValorTotallocal, ValorTotalExt) VALUES (@IdAsiento, @Total, 0);"
            : """
              INSERT INTO TotalesDocumentos (Id, IdAsientoContable, ValorTotallocal, ValorTotalExt)
              SELECT ISNULL(MAX(Id), 0) + 1, @IdAsiento, @Total, 0 FROM TotalesDocumentos WITH (UPDLOCK, HOLDLOCK);
              """, new { IdAsiento = idAsiento, Total = total }, tx, cancellationToken: ct));

        // 12. Controles finales.
        var grabado = await conexion.QueryFirstAsync<ControlRow>(new CommandDefinition("""
            SELECT
                (SELECT COUNT(*) FROM CCA_M_Inventarios WHERE IdAsientoContable = @Id) AS Renglones,
                (SELECT ISNULL(SUM(ROUND(Cantidad * MontoMonetarioUnitario, 2)), 0) FROM CCA_M_Inventarios WHERE IdAsientoContable = @Id) AS ValorRenglones,
                (SELECT ISNULL(SUM(Débito), 0) FROM [CuentasContables - Asientos - Detalles] WHERE IdAsientoContable = @Id) AS Debitos,
                (SELECT ISNULL(SUM(Crédito), 0) FROM [CuentasContables - Asientos - Detalles] WHERE IdAsientoContable = @Id) AS Creditos;
            """, new { Id = idAsiento }, tx, cancellationToken: ct));
        if (grabado.Renglones != d.Renglones.Count)
            return await Abortar(tx, $"Los renglones grabados no cuadran ({grabado.Renglones} de {d.Renglones.Count}). No se grabó nada.", ct);
        if (grabado.Debitos != grabado.Creditos || grabado.Debitos != total)
            return await Abortar(tx, $"El asiento grabado no cuadra (débitos {grabado.Debitos:N2}, créditos {grabado.Creditos:N2}, total {total:N2}). No se grabó nada.", ct);
        if (Math.Abs(grabado.ValorRenglones - p.Base) > 0.01m * d.Renglones.Count)
            return await Abortar(tx, $"El valor de los renglones ({grabado.ValorRenglones:N2}) no corresponde a la base aprobada ({p.Base:N2}). No se grabó nada.", ct);

        await tx.CommitAsync(ct);
        return new CreacionFacturaCompraResultado(ResultadoCreacionFacturaCompra.Creada, prefijo, numero, idAsiento);
    }

    private static async Task<CreacionFacturaCompraResultado> Abortar(SqlTransaction tx, string mensaje, CancellationToken ct)
    {
        await tx.RollbackAsync(ct);
        return CreacionFacturaCompraResultado.ConConflicto(mensaje);
    }

    private sealed class ExistenteRow
    {
        public int IdAsientoContable { get; set; }
        public string? Prefijo { get; set; }
        public decimal DocumentoNumero { get; set; }
    }

    private sealed class TerceroRow
    {
        public string? Identificacion { get; set; }
        public int Plazo { get; set; }
    }

    private sealed class ProductoRow
    {
        public string? Codigo { get; set; }
        public string? Unidad { get; set; }
        public bool Valido { get; set; }
    }

    private sealed class ControlRow
    {
        public int Renglones { get; set; }
        public decimal ValorRenglones { get; set; }
        public decimal Debitos { get; set; }
        public decimal Creditos { get; set; }
    }
}
