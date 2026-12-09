using Jimaco.Aprobaciones.Negocio.Conciliacion;
using Jimaco.Aprobaciones.Negocio.FacturasProveedor;
using Xunit;

namespace Jimaco.Aprobaciones.TestUnitarios;

/// <summary>FCJ de gasto (2026-12-09): renglones por tasa de IVA, cuentas de la contabilización de WO y retenciones.</summary>
public class MotorFacturasGastoTests
{
    private const string Nit = "900123456";
    private static readonly DateOnly Hoy = new(2026, 12, 5);
    private const int PJ = 3;

    private static FacturaElectronica Xml(decimal subtotal, decimal iva, decimal? total = null, decimal reteFuente = 0m, decimal reteIca = 0m)
        => new("cufe-1", "FE 123", "01", Hoy, Nit, "SERVICIOS SAS", "900632353", subtotal, iva, total ?? subtotal + iva, null, [], reteFuente, reteIca, 0m);

    // Producto de servicio con la contabilización típica de WO: crédito → 2335xx, contado → caja; PJ con retefuente y ReteICA.
    private static ProductoGasto Producto(string codigo = "513525", string? cuentaRete = "23652502", decimal pctRete = 0.04m, decimal baseRete = 104748m,
        bool conIca = true, string cuentaPorPagar = "233550")
    {
        var cuentas = new List<CuentaContabilizacionGasto>();
        foreach (var fp in new[] { MotorFacturasGasto.FormaPagoContado, MotorFacturasGasto.FormaPagoCredito })
        {
            cuentas.Add(new(fp, PJ, true, codigo, "SERVICIO", null, null));
            cuentas.Add(new(fp, PJ, true, "24080201", "IVA POR COMPRAS 19%", 0m, 0.19m));
            cuentas.Add(new(fp, PJ, false, fp == MotorFacturasGasto.FormaPagoContado ? "11050501" : cuentaPorPagar, "POR PAGAR", null, null));
            if (cuentaRete is not null)
                cuentas.Add(new(fp, PJ, false, cuentaRete, "RETE SERVICIOS", baseRete, pctRete));
            if (conIca)
                cuentas.Add(new(fp, PJ, false, "23680101", "RETEICA", 0m, 0.0069m));
        }
        return new ProductoGasto(codigo.GetHashCode() & 0xFFFF, codigo, "SERVICIO", "Und.", cuentas);
    }

    private static ProveedorGasto Proveedor(bool ica = true, decimal tarifa = 0.0069m)
        => new(10, Nit, "SERVICIOS SAS", PJ, ica, tarifa, 30, null);

    private static FcjGastoPropuesta Proponer(FacturaElectronica f, IReadOnlyList<GrupoIvaGasto> grupos, ProductoGasto? producto = null,
        bool contado = false, ProveedorGasto? proveedor = null)
    {
        var p = producto ?? Producto();
        return MotorFacturasGasto.Proponer(f, grupos, grupos.Select(g => new RenglonGastoElegido(g.PorcentajeIva, p, "SERVICIO")).ToList(),
            proveedor ?? Proveedor(), contado, [], new ReglasFacturasProveedor());
    }

    private static void Cuadra(FcjGastoPropuesta r)
    {
        var p = r.Propuesta;
        Assert.Equal(p.Asiento.Sum(l => l.Debito), p.Asiento.Sum(l => l.Credito));
        Assert.Equal(p.Base + p.Iva, p.Asiento.Sum(l => l.Debito));
        Assert.Equal(p.Base, r.Renglones.Sum(x => x.Base));
        Assert.Equal(p.Iva, r.Renglones.Sum(x => x.Iva));
    }

    [Fact]
    public void GruposIva_DosTasas_UnRenglonPorTasa_YElIvaQuedaIgualAlXml()
    {
        var f = Xml(300_000m, 38_001m);
        var (grupos, error) = MotorFacturasGasto.GruposIva(f,
            [new("Servicio", 200_000m, 19m), new("Libro", 100_000m, 0m)], 1000m);

        Assert.Null(error);
        Assert.Equal(2, grupos.Count);
        Assert.Equal(19m, grupos[0].PorcentajeIva);
        Assert.Equal(200_000m, grupos[0].Base);
        Assert.Equal(38_001m, grupos[0].Iva); // 38.000 calculado + 1 de redondeo del XML
        Assert.Equal(0m, grupos[1].Iva);
    }

    [Fact]
    public void GruposIva_SinLineas_DeduceLaTasa()
    {
        var (grupos, error) = MotorFacturasGasto.GruposIva(Xml(100_000m, 19_000m), [], 1000m);
        Assert.Null(error);
        Assert.Equal(19m, Assert.Single(grupos).PorcentajeIva);
    }

    [Fact]
    public void GruposIva_IvaQueNoCorresponde_DaError()
    {
        var (_, error) = MotorFacturasGasto.GruposIva(Xml(100_000m, 12_000m), [new("X", 100_000m, 19m)], 1000m);
        Assert.NotNull(error);
    }

    [Fact]
    public void Credito_PersonaJuridica_RetefuenteYReteIca_DeLaContabilizacion()
    {
        var f = Xml(1_000_000m, 190_000m);
        var (grupos, _) = MotorFacturasGasto.GruposIva(f, [], 1000m);
        var r = Proponer(f, grupos);
        var p = r.Propuesta;

        Cuadra(r);
        Assert.Equal(40_000m, p.ReteFuente);
        Assert.Equal(6_900m, p.ReteIca);
        Assert.Equal(1_190_000m - 40_000m - 6_900m, p.NetoAPagar);
        var deuda = p.Asiento.Last();
        Assert.Equal("233550", deuda.Cuenta);
        Assert.Equal(TipoLineaAsiento.Proveedores, deuda.Tipo);
        Assert.Contains(p.Asiento, l => l.Tipo == TipoLineaAsiento.Gasto && l.Cuenta == "513525" && l.Debito == 1_000_000m);
        Assert.Contains(p.Asiento, l => l.Tipo == TipoLineaAsiento.Iva && l.Cuenta == "24080201" && l.Debito == 190_000m);
        Assert.Equal("FC FE 123 - SERVICIO", p.Nota);
    }

    [Fact]
    public void Contado_AcreditaCaja()
    {
        var f = Xml(1_000_000m, 0m);
        var (grupos, _) = MotorFacturasGasto.GruposIva(f, [], 1000m);
        var r = Proponer(f, grupos, contado: true);

        Cuadra(r);
        Assert.Equal("11050501", r.Propuesta.Asiento.Last().Cuenta);
        Assert.Equal(TipoLineaAsiento.Caja, r.Propuesta.Asiento.Last().Tipo);
    }

    [Fact]
    public void BaseMenorALaMinima_NoLlevaRetefuente()
    {
        var f = Xml(80_000m, 15_200m);
        var (grupos, _) = MotorFacturasGasto.GruposIva(f, [], 1000m);
        var r = Proponer(f, grupos);

        Cuadra(r);
        Assert.Equal(0m, r.Propuesta.ReteFuente);
        Assert.DoesNotContain(r.Propuesta.Asiento, l => l.Tipo == TipoLineaAsiento.ReteFuente);
    }

    [Fact]
    public void ProveedorSinReteIca_NoLlevaReteIca()
    {
        var f = Xml(1_000_000m, 190_000m);
        var (grupos, _) = MotorFacturasGasto.GruposIva(f, [], 1000m);
        var r = Proponer(f, grupos, proveedor: Proveedor(ica: false));

        Cuadra(r);
        Assert.Equal(0m, r.Propuesta.ReteIca);
    }

    [Fact]
    public void IvaDel5_UsaLaCuentaDel5_YLaRetencionSumaLasBasesDeLaMismaCuenta()
    {
        var f = Xml(300_000m, 29_000m); // 100.000 al 19 % + 200.000 al 5 %
        var (grupos, error) = MotorFacturasGasto.GruposIva(f, [new("A", 100_000m, 19m), new("B", 200_000m, 5m)], 1000m);
        Assert.Null(error);
        var r = Proponer(f, grupos);

        Cuadra(r);
        Assert.Contains(r.Propuesta.Asiento, l => l.Tipo == TipoLineaAsiento.Iva && l.Cuenta == "24080221" && l.Debito == 10_000m);
        Assert.Contains(r.Propuesta.Asiento, l => l.Tipo == TipoLineaAsiento.Iva && l.Cuenta == "24080201" && l.Debito == 19_000m);
        var rete = Assert.Single(r.Propuesta.Asiento, l => l.Tipo == TipoLineaAsiento.ReteFuente);
        Assert.Equal(300_000m, rete.BaseRetencion);
        Assert.Equal(12_000m, rete.Credito);
    }

    [Fact]
    public void TotalConOtrosImpuestos_QuedaPorRevisar()
    {
        var f = Xml(1_000_000m, 190_000m, total: 1_270_000m);
        var (grupos, _) = MotorFacturasGasto.GruposIva(f, [], 1000m);
        var r = Proponer(f, grupos);

        Assert.False(r.Propuesta.RetencionesSeguras);
        Assert.Contains(r.Propuesta.Avisos, a => a.Contains("no es subtotal + IVA"));
    }

    [Fact]
    public void ProductoSinCuentaPorPagarACredito_NoSePuedeGrabar()
    {
        var f = Xml(100_000m, 0m);
        var (grupos, _) = MotorFacturasGasto.GruposIva(f, [], 1000m);
        var sinCredito = Producto() with
        {
            Cuentas = Producto().Cuentas.Where(c => !(c.FormaPago == MotorFacturasGasto.FormaPagoCredito && c.Cuenta == "233550")).ToList()
        };
        Assert.Throws<InvalidOperationException>(() => Proponer(f, grupos, producto: sinCredito));
    }

    [Fact]
    public void CambioDeIvaPorLinea_RearmaLosRenglones_YQuedaPorRevisar()
    {
        var f = Xml(300_000m, 57_000m);
        IReadOnlyList<LineaXmlGasto> lineas = [new("Servicio", 200_000m, 19m), new("Libro", 100_000m, 19m)];
        var (cambiadas, modificado, errorCambio) = MotorFacturasGasto.AplicarCambiosIva(lineas, [(1, 0m)]);
        Assert.Null(errorCambio);
        Assert.True(modificado);

        var (grupos, error) = MotorFacturasGasto.GruposIva(f, cambiadas, 1000m, ivaModificado: true);
        Assert.Null(error);
        Assert.Equal(2, grupos.Count);
        Assert.Equal(38_000m, grupos.Single(g => g.PorcentajeIva == 19m).Iva);
        Assert.Equal(0m, grupos.Single(g => g.PorcentajeIva == 0m).Iva);

        var r = MotorFacturasGasto.Proponer(f, grupos, grupos.Select(g => new RenglonGastoElegido(g.PorcentajeIva, Producto(), "SERVICIO")).ToList(),
            Proveedor(), false, [], new ReglasFacturasProveedor(), ivaModificado: true);
        Assert.Equal(38_000m, r.Propuesta.Iva);
        Assert.False(r.Propuesta.RetencionesSeguras);
        Assert.Contains(r.Propuesta.Avisos, a => a.Contains("Cambiaste el IVA"));
        Cuadra(r);
    }

    [Fact]
    public void CambioDeIva_IgualAlXml_NoCuentaComoCambio_YTasaInvalida_DaError()
    {
        IReadOnlyList<LineaXmlGasto> lineas = [new("Servicio", 200_000m, 19m)];
        Assert.False(MotorFacturasGasto.AplicarCambiosIva(lineas, [(0, 19m)]).Modificado);
        Assert.NotNull(MotorFacturasGasto.AplicarCambiosIva(lineas, [(0, 8m)]).Error);
        Assert.NotNull(MotorFacturasGasto.AplicarCambiosIva(lineas, [(3, 0m)]).Error);
    }
}
