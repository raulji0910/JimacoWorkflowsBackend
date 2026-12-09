using System.Data;
using Dapper;
using Jimaco.Aprobaciones.Negocio.DTOs;
using Jimaco.Aprobaciones.Negocio.FacturasProveedor;
using Microsoft.Data.SqlClient;

namespace Jimaco.Aprobaciones.Sincronizador;

public enum ResultadoCreacionFacturaCompra { Creada, YaExistia, Conflicto }

public record CreacionFacturaCompraResultado(ResultadoCreacionFacturaCompra Resultado, string? Prefijo = null, decimal? Numero = null,
    int? IdAsientoContable = null, string? Mensaje = null)
{
    public static CreacionFacturaCompraResultado ConConflicto(string mensaje) => new(ResultadoCreacionFacturaCompra.Conflicto, Mensaje: mensaje);
}

/// <summary>
/// Graba en World Office la factura de compra (FCJ) que Contabilidad aprobó en el portal (facturas de
/// proveedor automáticas, fase 2, 2026-12-07). Es la misma "compra remisionada" que graba Camilo desde
/// una RPJ; plantillas: FCJ 4111 (IdAsientoContable 134431, desde la RPJ 4364) y FCJ 4105 (134351, con
/// retención en la fuente y ReteICA). Deja exactamente:
/// <list type="bullet">
/// <item>1 encabezado en <c>[CuentasContables - Asientos]</c> con IdCuentaContableDocumento <b>CREM</b> (no FC):
/// fecha = la de la factura, NúmDocumentoExterno = número del proveedor, Personalizado1 = OC, IdTerceroInterno
/// = quien aprobó, nota "COMPRA REMISIONADA &lt;factura&gt;";</item>
/// <item>1 renglón por renglón de RPJ en <c>CCA_M_Inventarios</c>, copiado del de la RPJ, con IdDocOrigen y
/// DevSeriales = el renglón de la RPJ (de a uno: los triggers de WO leen una fila de INSERTED);</item>
/// <item>por renglón, en <c>[Documentos Cruces]</c>: (renglón FCJ → renglón RPJ, 10, −1) y el auto-cruce de la
/// RPJ pasa de (0, +1) "pendiente" a (10, +1) "facturado". El cruce RPJ → OC no se toca;</item>
/// <item>el asiento en <c>[CuentasContables - Asientos - Detalles]</c>: inventario e IVA (con BaseRet/PorcRet),
/// retenciones (BaseRet/PorcRet; la retefuente además PagoRet) y la deuda a proveedores (AbonaADocumento = el
/// propio renglón, vencimiento = fecha + Terceros.Plazo) o a caja;</item>
/// <item>1 fila en <c>TotalesDocumentos</c> = base + IVA (antes de retenciones).</item>
/// </list>
/// Todo en una transacción: o queda la FCJ completa, o nada. Número = mayor de CREM+prefijo + 1 con bloqueo;
/// si <c>TrgI_ValidaLlave</c> rechaza (alguien grabó el mismo número), se reintenta. Antes de grabar revalida en
/// WO que cada renglón de RPJ siga pendiente y sin cambios: si Contabilidad ya la facturó a mano, no duplica.
/// </summary>
public class FacturaCompraWriter(string connectionString, string nomPc, string columnaMarca)
{
    private const int MaximoIntentos = 3;
    private const string TipoDocumento = "CREM";
    // Clasif_Peru de los renglones de inventario e IVA en todas las CREM revisadas.
    private const int ClasifPeru = 17;
    private static readonly string[] ColumnasPersonalizadas = Enumerable.Range(1, 15).Select(n => $"Personalizado{n}").ToArray();

    public static string Marca(int creacionId) => $"APROBACIONES FCJ #{creacionId}";

    /// <summary>
    /// El prefijo tiene que estar habilitado para "Compra remisionada" (CREM) en la configuración de prefijos de WO
    /// (CuentasContables_Asientos_Prefijos + _Detalle). Al 2026-12-07: FCJ sí (CREM, FC, NCPR); FCJ-2 solo para FC.
    /// Sin esto WO no muestra el documento: no se graba nada y las aprobaciones esperan en cola.
    /// </summary>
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

    public async Task<CreacionFacturaCompraResultado> CrearAsync(PendienteFacturaCompraDto pendiente, CancellationToken ct = default)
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
                Console.WriteLine($"[{DateTime.Now:s}]     El número de la factura de compra se usó al mismo tiempo en WO, reintentando ({intento}/{MaximoIntentos})...");
            }
        }
    }

    private async Task<CreacionFacturaCompraResultado> IntentarCrearAsync(PendienteFacturaCompraDto pendiente, CancellationToken ct)
    {
        var d = pendiente.Datos;
        var p = d.Propuesta;
        var prefijo = pendiente.Prefijo.Trim();
        var marca = Marca(pendiente.CreacionId);
        var fecha = d.Fecha.ToDateTime(TimeOnly.MinValue);

        await using var conexion = new SqlConnection(connectionString);
        await conexion.OpenAsync(ct);

        // 1. ¿Ya se grabó en una corrida anterior (y falló el aviso a la Api)? Por marca Y prefijo (QA y prod
        // comparten la base de WO; QA siempre usa el prefijo de prueba).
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
        var debitos = p.Asiento.Sum(l => l.Debito);
        var creditos = p.Asiento.Sum(l => l.Credito);
        if (debitos != creditos || debitos != p.Base + p.Iva)
            return CreacionFacturaCompraResultado.ConConflicto($"El asiento aprobado no cuadra (débitos {debitos:N2}, créditos {creditos:N2}).");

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

        // 3. Cada renglón de RPJ: existe, es de una RPJ vigente del proveedor, no cambió y sigue PENDIENTE.
        foreach (var r in d.Renglones)
        {
            var rpj = await conexion.QueryFirstOrDefaultAsync<RenglonRpjRow>(new CommandDefinition("""
                SELECT m.IdInventario, m.Cantidad, m.MontoMonetarioUnitario AS ValorUnitario, a.prefijo AS Prefijo, a.DocumentoNúmero AS Numero,
                       CAST(CASE WHEN a.senAnulado = -1 THEN 1 ELSE 0 END AS bit) AS Anulada, a.IdTerceroExterno AS IdTercero,
                       CAST(CASE WHEN EXISTS (SELECT 1 FROM [Documentos Cruces] x WITH (UPDLOCK)
                                              WHERE x.Renglon = m.Renglón AND x.DocOrigen = m.Renglón AND x.TipoRelacion = 0 AND x.Efecto = 1)
                                 AND NOT EXISTS (SELECT 1 FROM [Documentos Cruces] y WITH (UPDLOCK)
                                                 WHERE y.DocOrigen = m.Renglón AND y.TipoRelacion = 10 AND y.Efecto = -1)
                                 THEN 1 ELSE 0 END AS bit) AS Pendiente
                FROM CCA_M_Inventarios m WITH (UPDLOCK)
                JOIN [CuentasContables - Asientos] a ON a.IdAsientoContable = m.IdAsientoContable
                WHERE m.Renglón = @Renglon;
                """, new { Renglon = r.IdRenglonRpj }, tx, cancellationToken: ct));
            if (rpj is null)
                return await Abortar(tx, $"El renglón {r.IdRenglonRpj} de la remisión ya no existe en World Office.", ct);
            if (!string.Equals(rpj.Prefijo?.Trim(), "RPJ", StringComparison.OrdinalIgnoreCase) || rpj.Anulada)
                return await Abortar(tx, $"La remisión {rpj.Prefijo} {rpj.Numero:0} está anulada o no es una RPJ.", ct);
            if (rpj.IdTercero != d.IdTerceroProveedor)
                return await Abortar(tx, $"La RPJ {rpj.Numero:0} es de otro proveedor en World Office.", ct);
            if (!rpj.Pendiente)
                return await Abortar(tx, $"La RPJ {rpj.Numero:0} ya fue facturada en World Office (¿se hizo la FCJ a mano?). No se grabó nada.", ct);
            if (rpj.IdInventario != r.IdInventario || Math.Abs(rpj.Cantidad - r.Cantidad) > 0.0001m || Math.Abs(rpj.ValorUnitario - r.ValorUnitario) > 0.0001m)
                return await Abortar(tx, $"La RPJ {rpj.Numero:0} cambió en World Office después de aprobar (producto, cantidad o precio). Descartá y volvé a aprobar.", ct);
        }

        // 4. Cuentas contables del asiento.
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

        // 5. Sucursal del proveedor: la de la RPJ; si no, la principal.
        var idDireccion = d.IdDireccionProveedor ?? await conexion.ExecuteScalarAsync<int?>(new CommandDefinition("""
            SELECT TOP 1 IdTerceroDireccion FROM [Terceros - Direcciones]
            WHERE IdTercero = @IdTercero ORDER BY CASE WHEN ISNULL(senDirecPpal, 0) <> 0 THEN 0 ELSE 1 END, IdTerceroDireccion;
            """, new { IdTercero = d.IdTerceroProveedor }, tx, cancellationToken: ct));

        var largoNota = await LargoColumnaAsync(conexion, tx, "[dbo].[CuentasContables - Asientos]", "Nota", ct);
        var largoExterno = await LargoColumnaAsync(conexion, tx, "[dbo].[CuentasContables - Asientos]", "NúmDocumentoExterno", ct);
        var largoPersonalizado = await LargoColumnaAsync(conexion, tx, "[dbo].[CuentasContables - Asientos]", "Personalizado1", ct);
        var largoUsuario = await LargoColumnaAsync(conexion, tx, "[dbo].[CuentasContables - Asientos]", "IdUsuarioWO", ct);
        var largoNotaDetalle = await LargoColumnaAsync(conexion, tx, "[dbo].[CuentasContables - Asientos - Detalles]", "Nota", ct);
        if (d.NumeroFactura.Length > largoExterno)
            return await Abortar(tx, $"El número de factura \"{d.NumeroFactura}\" no cabe en World Office ({largoExterno} caracteres).", ct);

        // 6. Número: el mayor de CREM + prefijo, bloqueando hasta el commit.
        var numero = await conexion.ExecuteScalarAsync<decimal>(new CommandDefinition("""
            SELECT ISNULL(MAX(DocumentoNúmero), 0) + 1
            FROM [CuentasContables - Asientos] WITH (UPDLOCK, HOLDLOCK)
            WHERE IdEmpresa = 1 AND IdCuentaContableDocumento = @Tipo AND prefijo = @Prefijo;
            """, new { Tipo = TipoDocumento, Prefijo = prefijo }, tx, cancellationToken: ct));

        // 7. Encabezado (columnas de la FCJ 4111 + la marca).
        var usuario = Recortar(d.UsuarioWO, largoUsuario);
        var idAsiento = await conexion.ExecuteScalarAsync<int>(new CommandDefinition($"""
            INSERT INTO [CuentasContables - Asientos]
                (IdEmpresa, IdCuentaContableDocumento, prefijo, DocumentoNúmero, Fecha,
                 IdTerceroExterno, IdDirecciónExterno, NúmDocumentoExterno, IdTerceroInterno, Nota, Verificado, IdFormaDePago,
                 PerPagosGrande, Prestamo, NumPagos, InteresMensual, Edad, ClubDeAmigos, NumNinos, NumAdultos,
                 NomPc, senDomicilio, senAnulado, senCreadoEvento, senBloqueado, Personalizado1, IdProvResolFactura,
                 Fecha_Emision_Prov_Peru, IdUsuario, HoraRegistro, IdUsuarioWO, senElectronico, {columnaMarca})
            VALUES
                (1, @Tipo, @Prefijo, @Numero, @Fecha,
                 @IdTercero, @IdDireccion, @Externo, @IdElabora, @Nota, 0, @FormaPago,
                 0, 0, 0, 0, 0, 0, 0, 0,
                 @NomPc, 0, 0, 0, 0, @Ordenes, '',
                 @Fecha, @Usuario, GETDATE(), @Usuario, 0, @Marca);
            SELECT CAST(SCOPE_IDENTITY() AS int);
            """, new
        {
            Tipo = TipoDocumento, Prefijo = prefijo, Numero = numero, Fecha = fecha, IdTercero = d.IdTerceroProveedor, IdDireccion = idDireccion,
            Externo = d.NumeroFactura, IdElabora = d.IdTerceroElabora, Nota = Recortar(p.Nota, largoNota), FormaPago = d.FormaPago,
            NomPc = nomPc, Ordenes = d.OrdenesCompra is null ? null : Recortar(d.OrdenesCompra, largoPersonalizado), Usuario = usuario, Marca = marca
        }, tx, cancellationToken: ct));

        // 8. Renglones: copia del renglón de la RPJ + los cruces (FCJ → RPJ y la RPJ queda "facturada").
        foreach (var r in d.Renglones)
        {
            var renglon = await conexion.ExecuteScalarAsync<int>(new CommandDefinition("""
                INSERT INTO CCA_M_Inventarios
                    (IdAsientoContable, IdInventario, IdBodegaInventario, Cantidad, UnidadDeMedida, MontoMonetarioUnitario, Iva,
                     FactorConversiónMovimientoABodega, FactorConversiónMovimientoAInventario, IdTercero, Nota, Vencimiento, Verificado,
                     Dcto, Invisible, CostoPromedio, senImpreso, TotalRenglon, Nivel, IdDocOrigen, SenCruzado, MontoUnitarioExt,
                     ImpoConsumo, SenNoAuditar, SenIvaAlCosto, Cantidad_Conversion, Valor_Conversion, Clasif_Peru, PorcImpoConsumo,
                     DevSeriales, CostoPromedio_Conversion, SenReserva, HoraRegistro, senObsequio, SenImpoConsumoAlCosto)
                SELECT @IdAsiento, m.IdInventario, m.IdBodegaInventario, m.Cantidad, m.UnidadDeMedida, m.MontoMonetarioUnitario, m.Iva,
                       m.FactorConversiónMovimientoABodega, m.FactorConversiónMovimientoAInventario, @IdTercero, '', @Fecha, 0,
                       0, 0, 0, 0, ROUND(m.Cantidad * m.MontoMonetarioUnitario, 2), 0, m.Renglón, 0, 0,
                       0, -1, 0, ISNULL(m.Cantidad_Conversion, m.Cantidad), ISNULL(m.Valor_Conversion, m.MontoMonetarioUnitario), @Clasif, 0,
                       m.Renglón, 0, 0, GETDATE(), 0, 0
                FROM CCA_M_Inventarios m WHERE m.Renglón = @Rpj;
                SELECT CAST(SCOPE_IDENTITY() AS int);
                """, new { IdAsiento = idAsiento, IdTercero = d.IdTerceroProveedor, Fecha = fecha, Clasif = ClasifPeru, Rpj = r.IdRenglonRpj },
                tx, cancellationToken: ct));

            await conexion.ExecuteAsync(new CommandDefinition(
                "INSERT INTO [Documentos Cruces] (Renglon, DocOrigen, TipoRelacion, Efecto) VALUES (@Renglon, @Rpj, 10, -1);",
                new { Renglon = renglon, Rpj = r.IdRenglonRpj }, tx, cancellationToken: ct));
            var marcados = await conexion.ExecuteAsync(new CommandDefinition(
                "UPDATE [Documentos Cruces] SET TipoRelacion = 10 WHERE Renglon = @Rpj AND DocOrigen = @Rpj AND TipoRelacion = 0 AND Efecto = 1;",
                new { Rpj = r.IdRenglonRpj }, tx, cancellationToken: ct));
            if (marcados != 1)
                return await Abortar(tx, $"No se pudo marcar como facturado el renglón {r.IdRenglonRpj} de la RPJ ({marcados} filas). No se grabó nada.", ct);
        }

        // 9. Asiento.
        var vencimiento = fecha.AddDays(proveedor.Plazo);
        var notaDetalle = Recortar(p.Nota, largoNotaDetalle);
        foreach (var l in p.Asiento)
        {
            var esRetencion = l.Tipo is TipoLineaAsiento.Iva or TipoLineaAsiento.ReteFuente or TipoLineaAsiento.ReteIca;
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
                PorcRet = esRetencion ? l.Porcentaje : null, BaseRet = esRetencion ? l.BaseRetencion : null,
                PagoRet = l.Tipo == TipoLineaAsiento.ReteFuente ? l.BaseRetencion : null,
                Clasif = l.Tipo is TipoLineaAsiento.Inventario or TipoLineaAsiento.Iva ? ClasifPeru : (int?)null,
                Vencimiento = esDeuda ? vencimiento : (DateTime?)null
            }, tx, cancellationToken: ct));

            // La deuda con el proveedor queda abierta para el CE: se abona a sí misma (como la graba Camilo).
            if (l.Tipo == TipoLineaAsiento.Proveedores)
                await conexion.ExecuteAsync(new CommandDefinition(
                    "UPDATE [CuentasContables - Asientos - Detalles] SET AbonaADocumento = @Id WHERE IdDocumentoDetalle = @Id;",
                    new { Id = idDetalle }, tx, cancellationToken: ct));
        }

        // 10. Total del documento: base + IVA (antes de retenciones), como en la FCJ 4105.
        var total = p.Base + p.Iva;
        var idEsIdentidad = await conexion.ExecuteScalarAsync<int?>(new CommandDefinition(
            "SELECT COLUMNPROPERTY(OBJECT_ID('dbo.TotalesDocumentos'), 'Id', 'IsIdentity');", transaction: tx, cancellationToken: ct)) == 1;
        await conexion.ExecuteAsync(new CommandDefinition(idEsIdentidad
            ? "INSERT INTO TotalesDocumentos (IdAsientoContable, ValorTotallocal, ValorTotalExt) VALUES (@IdAsiento, @Total, 0);"
            : """
              INSERT INTO TotalesDocumentos (Id, IdAsientoContable, ValorTotallocal, ValorTotalExt)
              SELECT ISNULL(MAX(Id), 0) + 1, @IdAsiento, @Total, 0 FROM TotalesDocumentos WITH (UPDLOCK, HOLDLOCK);
              """, new { IdAsiento = idAsiento, Total = total }, tx, cancellationToken: ct));

        // 11. Controles finales: renglones, cruces y cuadre del asiento.
        var grabado = await conexion.QueryFirstAsync<ControlRow>(new CommandDefinition("""
            SELECT
                (SELECT COUNT(*) FROM CCA_M_Inventarios WHERE IdAsientoContable = @Id) AS Renglones,
                (SELECT ISNULL(SUM(ROUND(Cantidad * MontoMonetarioUnitario, 2)), 0) FROM CCA_M_Inventarios WHERE IdAsientoContable = @Id) AS ValorRenglones,
                (SELECT COUNT(*) FROM [Documentos Cruces] dc JOIN CCA_M_Inventarios m ON m.Renglón = dc.Renglon
                 WHERE m.IdAsientoContable = @Id AND dc.TipoRelacion = 10 AND dc.Efecto = -1) AS Cruces,
                (SELECT ISNULL(SUM(Débito), 0) FROM [CuentasContables - Asientos - Detalles] WHERE IdAsientoContable = @Id) AS Debitos,
                (SELECT ISNULL(SUM(Crédito), 0) FROM [CuentasContables - Asientos - Detalles] WHERE IdAsientoContable = @Id) AS Creditos;
            """, new { Id = idAsiento }, tx, cancellationToken: ct));
        if (grabado.Renglones != d.Renglones.Count || grabado.Cruces != d.Renglones.Count)
            return await Abortar(tx, $"Los renglones o cruces grabados no cuadran ({grabado.Renglones} renglones, {grabado.Cruces} cruces de {d.Renglones.Count}). No se grabó nada.", ct);
        if (grabado.Debitos != grabado.Creditos || grabado.Debitos != total)
            return await Abortar(tx, $"El asiento grabado no cuadra (débitos {grabado.Debitos:N2}, créditos {grabado.Creditos:N2}, total {total:N2}). No se grabó nada.", ct);
        if (Math.Abs(grabado.ValorRenglones - p.Base) > d.Renglones.Count)
            return await Abortar(tx, $"El valor de los renglones ({grabado.ValorRenglones:N2}) no corresponde a la base aprobada ({p.Base:N2}). No se grabó nada.", ct);

        await tx.CommitAsync(ct);
        return new CreacionFacturaCompraResultado(ResultadoCreacionFacturaCompra.Creada, prefijo, numero, idAsiento);
    }

    private static async Task<CreacionFacturaCompraResultado> Abortar(SqlTransaction tx, string mensaje, CancellationToken ct)
    {
        await tx.RollbackAsync(ct);
        return CreacionFacturaCompraResultado.ConConflicto(mensaje);
    }

    internal static async Task<int> LargoColumnaAsync(SqlConnection conexion, SqlTransaction tx, string tabla, string columna, CancellationToken ct)
    {
        var info = await conexion.QueryFirstOrDefaultAsync<(string Tipo, short Largo)>(new CommandDefinition("""
            SELECT ty.name, c.max_length
            FROM sys.columns c JOIN sys.types ty ON ty.user_type_id = c.user_type_id
            WHERE c.object_id = OBJECT_ID(@Tabla) AND c.name = @Columna;
            """, new { Tabla = tabla, Columna = columna }, tx, cancellationToken: ct));

        if (info.Tipo is null || info.Largo < 0 || info.Tipo is "ntext" or "text") return 4000;
        return info.Tipo.StartsWith('n') ? info.Largo / 2 : info.Largo;
    }

    internal static string Recortar(string texto, int maximo) => texto.Length <= maximo ? texto : texto[..maximo];

    internal static string SoloDigitos(string? texto) => new((texto ?? "").Where(char.IsDigit).ToArray());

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

    private sealed class RenglonRpjRow
    {
        public int IdInventario { get; set; }
        public decimal Cantidad { get; set; }
        public decimal ValorUnitario { get; set; }
        public string? Prefijo { get; set; }
        public decimal Numero { get; set; }
        public bool Anulada { get; set; }
        public int? IdTercero { get; set; }
        public bool Pendiente { get; set; }
    }

    private sealed class ControlRow
    {
        public int Renglones { get; set; }
        public decimal ValorRenglones { get; set; }
        public int Cruces { get; set; }
        public decimal Debitos { get; set; }
        public decimal Creditos { get; set; }
    }
}
