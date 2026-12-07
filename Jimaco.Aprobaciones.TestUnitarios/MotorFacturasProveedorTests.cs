using Jimaco.Aprobaciones.Negocio.Conciliacion;
using Jimaco.Aprobaciones.Negocio.FacturasProveedor;
using Xunit;

namespace Jimaco.Aprobaciones.TestUnitarios;

/// <summary>Facturas de proveedor automáticas (2026-12-04): cruce XML ↔ RPJ y FCJ propuesta.</summary>
public class MotorFacturasProveedorTests
{
    private const string Nit = "890900652";
    private static readonly DateOnly Hoy = new(2026, 11, 20);
    private static readonly IReadOnlySet<int> SinCaja = new HashSet<int>();
    private static int _siguienteId = 1000;

    private static FacturaXml Xml(string numero, decimal subtotal, decimal iva, string? referencia = null, DateOnly? fecha = null,
        decimal reteFuente = 0m, decimal reteIca = 0m, decimal reteIva = 0m, string nit = Nit)
        => new(_siguienteId++, new FacturaElectronica($"cufe-{numero}", numero, "01", fecha ?? Hoy, nit, "FERRETERIA X", "900632353",
            subtotal, iva, subtotal + iva, referencia, [], reteFuente, reteIca, reteIva));

    // Por defecto la remisión cruza una OC con el mismo precio y cantidad (precioOc/cantidadOc para simular diferencias).
    private static RemisionProveedor Rpj(int numero, decimal valor, int? oc = 20000, decimal porcentajeIva = 19m, DateOnly? fecha = null,
        bool aplicaIca = false, decimal tarifaIca = 0m, int? facturadaPor = null, string nit = Nit, string? cuenta = "14350203",
        decimal? precioOc = null, decimal cantidad = 1m, decimal? cantidadOc = null)
        => new(numero + 50000, numero, fecha ?? Hoy.AddDays(-2), nit, "FERRETERIA X", aplicaIca, tarifaIca, false,
            [new RenglonRemision(numero * 10, "P1", "TORNILLO", cantidad, valor / cantidad, porcentajeIva, cuenta, porcentajeIva > 0 ? "24080201" : null,
                oc, facturadaPor, null, oc is null ? null : cantidadOc ?? cantidad, oc is null ? null : precioOc ?? valor / cantidad)]);

    // Una FCJ vieja del proveedor (historial de retención).
    private static FacturaCompraRegistrada Historial(decimal baseValor, decimal reteFuente, int dias = 30, decimal tasa = 0.025m, string nit = Nit,
        string? documento = null, int numero = 1, int? id = null, decimal iva = 0m, decimal reteIca = 0m, decimal caja = 0m)
        => new(id ?? _siguienteId++, numero, Hoy.AddDays(-dias), nit, documento ?? $"H{_siguienteId}", 2, baseValor, iva, reteFuente,
            reteFuente > 0 ? tasa : 0m, reteFuente > 0 ? "23654001" : null, reteIca, 0m, caja,
            caja > 0 ? 0m : baseValor + iva - reteFuente - reteIca);

    private static ResultadoFacturasAutomaticas Procesar(IEnumerable<FacturaXml> xml, IEnumerable<RemisionProveedor> rpj,
        IEnumerable<FacturaCompraRegistrada>? fcj = null, IReadOnlySet<int>? caja = null)
        => MotorFacturasProveedor.Procesar(xml, rpj, fcj ?? [], caja ?? SinCaja, new ReglasFacturasProveedor());

    [Fact]
    public void UnaRemisionConElMismoValor_QuedaListaConSuAsiento()
    {
        var r = Assert.Single(Procesar([Xml("FE1", 100_000m, 19_000m)], [Rpj(4001, 100_000m)]).Facturas);

        Assert.Equal(EstadoFacturaAutomatica.Lista, r.Estado);
        Assert.Equal(4001, Assert.Single(r.Remisiones).Numero);
        var p = r.Propuesta!;
        Assert.Equal(0m, p.ReteFuente); // base menor a 10 UVT
        Assert.Equal(119_000m, p.NetoAPagar);
        Assert.Equal("220501", p.CuentaCredito);
        Assert.Equal("COMPRA REMISIONADA FE1", p.Nota);
        Assert.Equal(p.Asiento.Sum(l => l.Debito), p.Asiento.Sum(l => l.Credito));
    }

    [Fact]
    public void DiferenciaDentroDeLaTolerancia_Cuadra_YFueraDeElla_EsDiferencia()
    {
        var dentro = Procesar([Xml("FE1", 100_900m, 19_000m)], [Rpj(4001, 100_000m)]).Facturas.Single();
        Assert.Equal(EstadoFacturaAutomatica.Lista, dentro.Estado);
        Assert.Equal(900m, dentro.DiferenciaSubtotal);

        var fuera = Procesar([Xml("FE2", 101_500m, 19_000m)], [Rpj(4002, 100_000m)]).Facturas.Single();
        Assert.Equal(EstadoFacturaAutomatica.Diferencia, fuera.Estado);
        Assert.Equal(1_500m, fuera.DiferenciaSubtotal);
    }

    [Fact]
    public void FacturaQueCubreVariasRemisiones_LasEncuentra()
    {
        var resultado = Procesar([Xml("FE1", 350_000m, 66_500m)],
            [Rpj(4001, 100_000m), Rpj(4002, 70_000m), Rpj(4003, 250_000m), Rpj(4004, 33_000m)]);

        var r = resultado.Facturas.Single();
        Assert.Equal(EstadoFacturaAutomatica.Lista, r.Estado);
        Assert.Equal([4001, 4003], r.Remisiones.Select(x => x.Numero));
        Assert.Equal([4002, 4004], resultado.RemisionesSinFactura.Select(x => x.Remision.Numero));
    }

    [Fact]
    public void OcCitadaEnElXml_TienePrioridad()
    {
        // Dos remisiones con el mismo valor: gana la de la OC que citó el proveedor, aunque sea más vieja.
        var r = Procesar([Xml("FE1", 100_000m, 19_000m, referencia: "OC 20339")],
            [Rpj(4001, 100_000m, oc: 20111, fecha: Hoy), Rpj(4002, 100_000m, oc: 20339, fecha: Hoy.AddDays(-20))]).Facturas.Single();

        Assert.Equal(4002, r.Remisiones.Single().Numero);
        Assert.Equal([20339], r.OrdenesCompra);
    }

    [Fact]
    public void EntregasParciales_CadaFacturaTomaSuRemision()
    {
        var resultado = Procesar(
            [Xml("FE1", 60_000m, 11_400m, fecha: Hoy), Xml("FE2", 40_000m, 7_600m, fecha: Hoy.AddDays(10))],
            [Rpj(4001, 60_000m, oc: 20339), Rpj(4002, 40_000m, oc: 20339, fecha: Hoy.AddDays(9))]);

        Assert.All(resultado.Facturas, f => Assert.Equal(EstadoFacturaAutomatica.Lista, f.Estado));
        Assert.Equal([4001, 4002], resultado.Facturas.Select(f => f.Remisiones.Single().Numero));
        Assert.Empty(resultado.RemisionesSinFactura);
    }

    [Fact]
    public void ProveedorSinRemisiones_EsManual_YConRemisionesYaFacturadas_FaltaRemision()
    {
        var manual = Procesar([Xml("FE1", 100_000m, 19_000m, nit: "800111222")], [Rpj(4001, 100_000m)]).Facturas.Single();
        Assert.Equal(EstadoFacturaAutomatica.Manual, manual.Estado);

        var falta = Procesar([Xml("FE2", 100_000m, 19_000m)], [Rpj(4002, 100_000m, facturadaPor: 777)]).Facturas.Single();
        Assert.Equal(EstadoFacturaAutomatica.FaltaRemision, falta.Estado);
    }

    [Fact]
    public void ReteFuente_ProveedorQueSiempreLaTuvo_SeAplicaASuTarifa()
    {
        var r = Procesar([Xml("FE1", 1_000_000m, 190_000m)], [Rpj(4001, 1_000_000m)],
            [Historial(900_000m, 22_500m), Historial(2_000_000m, 50_000m, dias: 60)]).Facturas.Single();

        Assert.Equal(EstadoFacturaAutomatica.Lista, r.Estado);
        Assert.Equal(25_000m, r.Propuesta!.ReteFuente);
        Assert.Equal(1_165_000m, r.Propuesta.NetoAPagar);
        Assert.Contains(r.Propuesta.Asiento, l => l.Cuenta == "23654001" && l.Credito == 25_000m);
    }

    [Fact]
    public void ReteFuente_ProveedorQueNuncaLaTuvo_NoSeAplica()
    {
        var r = Procesar([Xml("FE1", 1_000_000m, 190_000m)], [Rpj(4001, 1_000_000m)],
            [Historial(900_000m, 0m), Historial(3_000_000m, 0m, dias: 90)]).Facturas.Single();

        Assert.Equal(EstadoFacturaAutomatica.Lista, r.Estado);
        Assert.Equal(0m, r.Propuesta!.ReteFuente);
    }

    [Fact]
    public void ReteFuente_HistorialMixtoOSinHistorial_SeCalculaYQuedaParaRevisar()
    {
        var mixto = Procesar([Xml("FE1", 1_000_000m, 190_000m)], [Rpj(4001, 1_000_000m)],
            [Historial(900_000m, 0m), Historial(900_000m, 22_500m, dias: 10)]).Facturas.Single();
        Assert.Equal(EstadoFacturaAutomatica.RevisarRetenciones, mixto.Estado);
        Assert.Equal(25_000m, mixto.Propuesta!.ReteFuente);

        var nuevo = Procesar([Xml("FE2", 1_000_000m, 190_000m)], [Rpj(4002, 1_000_000m)]).Facturas.Single();
        Assert.Equal(EstadoFacturaAutomatica.RevisarRetenciones, nuevo.Estado);
        Assert.Contains("sin facturas anteriores", nuevo.Propuesta!.CriterioReteFuente);
    }

    [Fact]
    public void ReteFuente_HistorialDeHaceMasDeUnAno_NoCuenta()
    {
        var r = Procesar([Xml("FE1", 1_000_000m, 190_000m)], [Rpj(4001, 1_000_000m)],
            [Historial(900_000m, 22_500m, dias: 400)]).Facturas.Single();
        Assert.Equal(EstadoFacturaAutomatica.RevisarRetenciones, r.Estado);
    }

    [Fact]
    public void ReteIca_ConTarifaRedondeadaEnWO_UsaLaReal_YSoloDesde27Uvt()
    {
        // 11 por mil en la ficha del tercero → 11,04 (lo que aplica Contabilidad).
        var r = Procesar([Xml("FE1", 2_000_000m, 380_000m)], [Rpj(4001, 2_000_000m, aplicaIca: true, tarifaIca: 0.011m)],
            [Historial(2_000_000m, 0m)]).Facturas.Single();
        Assert.Equal(11.04m, r.Propuesta!.TarifaIcaPorMil);
        Assert.Equal(22_080m, r.Propuesta.ReteIca);
        Assert.Contains("en WO dice 11", r.Propuesta.CriterioReteIca);

        var bajo = Procesar([Xml("FE2", 1_000_000m, 190_000m)], [Rpj(4002, 1_000_000m, aplicaIca: true, tarifaIca: 0.01104m)],
            [Historial(2_000_000m, 0m)]).Facturas.Single();
        Assert.Equal(0m, bajo.Propuesta!.ReteIca); // 1.000.000 < 27 UVT (1.414.098)
    }

    [Fact]
    public void XmlConRetencionDistintaALaCalculada_QuedaParaRevisar()
    {
        var r = Procesar([Xml("FE1", 1_000_000m, 190_000m, reteFuente: 35_000m)], [Rpj(4001, 1_000_000m)],
            [Historial(900_000m, 22_500m)]).Facturas.Single();

        Assert.Equal(EstadoFacturaAutomatica.RevisarRetenciones, r.Estado);
        Assert.Contains(r.Propuesta!.Avisos, a => a.Contains("trae retención en la fuente"));
    }

    [Fact]
    public void OcPagadaConGiroDeCaja_VaDeContadoACajaGeneral()
    {
        var r = Procesar([Xml("FE1", 100_000m, 19_000m)], [Rpj(4001, 100_000m, oc: 20500)],
            caja: new HashSet<int> { 20500 }).Facturas.Single();

        Assert.True(r.Propuesta!.Contado);
        Assert.Equal("11050501", r.Propuesta.CuentaCredito);
        Assert.Contains(r.Propuesta.Asiento, l => l.Cuenta == "11050501" && l.Credito == 119_000m);
    }

    [Fact]
    public void ProductoSinContabilizacionEnWO_QuedaParaRevisar()
    {
        var r = Procesar([Xml("FE1", 100_000m, 19_000m)], [Rpj(4001, 100_000m, cuenta: null)]).Facturas.Single();
        Assert.Equal(EstadoFacturaAutomatica.RevisarRetenciones, r.Estado);
        Assert.Contains(r.Propuesta!.Avisos, a => a.Contains("sin contabilización"));
    }

    [Fact]
    public void YaRegistradaEnWO_SeComparaContraLoQueGraboContabilidad()
    {
        // FCJ 3001 facturó la RPJ 4001; el proveedor siempre tuvo retención (otra FCJ del historial).
        var fcj = Historial(1_000_000m, 25_000m, dias: 0, documento: "FE1", numero: 3001, id: 9001, iva: 190_000m);
        var resultado = Procesar([Xml("FE1", 1_000_000m, 190_000m)], [Rpj(4001, 1_000_000m, facturadaPor: 9001)],
            [fcj, Historial(800_000m, 20_000m, dias: 40)]);

        var r = resultado.Facturas.Single();
        Assert.Equal(EstadoFacturaAutomatica.Registrada, r.Estado);
        Assert.Equal(3001, r.FacturaCompra!.Numero);
        Assert.Equal(ResultadoComparacion.Coincide, r.Comparacion!.Resultado);
        Assert.Empty(resultado.RemisionesSinFactura);
    }

    [Fact]
    public void YaRegistradaConOtraRetencion_Difiere()
    {
        var fcj = Historial(1_000_000m, 0m, dias: 0, documento: "FE1", numero: 3001, id: 9001, iva: 190_000m);
        var r = Procesar([Xml("FE1", 1_000_000m, 190_000m)], [Rpj(4001, 1_000_000m, facturadaPor: 9001)],
            [fcj, Historial(800_000m, 20_000m, dias: 40)]).Facturas.Single();

        Assert.Equal(ResultadoComparacion.Difiere, r.Comparacion!.Resultado);
        Assert.Contains(r.Comparacion.Diferencias, d => d.StartsWith("Retención en la fuente"));
    }

    [Fact]
    public void RegistradaSinRemision_NoSeCompara()
    {
        var fcj = Historial(500_000m, 0m, dias: 0, documento: "FE1", numero: 3001, id: 9001);
        var r = Procesar([Xml("FE1", 500_000m, 0m)], [], [fcj]).Facturas.Single();

        Assert.Equal(EstadoFacturaAutomatica.Registrada, r.Estado);
        Assert.Equal(ResultadoComparacion.SinRemision, r.Comparacion!.Resultado);
    }

    [Fact]
    public void OcConOtroPrecio_QuedaParaRevisar_AunqueXmlYRemisionCuadren()
    {
        // XML = remisión = 100.000, pero la OC se pidió a 95.000: el tercer lado no cuadra.
        var r = Procesar([Xml("FE1", 100_000m, 19_000m)], [Rpj(4001, 100_000m, precioOc: 95_000m)]).Facturas.Single();

        Assert.Equal(EstadoFacturaAutomatica.RevisarRetenciones, r.Estado);
        Assert.False(r.Propuesta!.CuadraOrdenCompra);
        Assert.Equal(95_000m, r.Propuesta.ValorSegunOrdenCompra);
        Assert.Equal(5_000m, r.Propuesta.DiferenciaOrdenCompra);
        Assert.Contains(r.Propuesta.Avisos, a => a.Contains("más que la OC"));
    }

    [Fact]
    public void OcConDiferenciaDentroDeLaTolerancia_Cuadra()
    {
        var r = Procesar([Xml("FE1", 100_000m, 19_000m)], [Rpj(4001, 100_000m, precioOc: 99_400m)]).Facturas.Single();
        Assert.Equal(EstadoFacturaAutomatica.Lista, r.Estado);
        Assert.True(r.Propuesta!.CuadraOrdenCompra);
    }

    [Fact]
    public void MasCantidadQueLaPedida_QuedaParaRevisar()
    {
        var r = Procesar([Xml("FE1", 100_000m, 19_000m)], [Rpj(4001, 100_000m, cantidad: 10m, cantidadOc: 8m)]).Facturas.Single();
        Assert.Equal(EstadoFacturaAutomatica.RevisarRetenciones, r.Estado);
        Assert.Contains(r.Propuesta!.Avisos, a => a.Contains("más cantidad que la pedida"));
    }

    [Fact]
    public void RemisionSinOc_QuedaParaRevisar()
    {
        var r = Procesar([Xml("FE1", 100_000m, 19_000m)], [Rpj(4001, 100_000m, oc: null)]).Facturas.Single();
        Assert.Equal(EstadoFacturaAutomatica.RevisarRetenciones, r.Estado);
        Assert.Contains(r.Propuesta!.Avisos, a => a.Contains("no cruzan con ninguna OC"));
    }

    [Fact]
    public void IvaPorTarifa_SeRedondeaAlPeso_Y5PorCientoVaASuCuenta()
    {
        var rpj = new RemisionProveedor(1, 4001, Hoy, Nit, "X", false, 0m, false,
        [
            new RenglonRemision(1, "A", "A", 3m, 10_333.33m, 19m, "14350203", "24080201", 20000, null, null, 3m, 10_333.33m),
            new RenglonRemision(2, "B", "B", 1m, 50_000m, 5m, "14350602", "24080221", 20000, null, null, 1m, 50_000m),
        ]);
        var r = Procesar([Xml("FE1", 80_999.99m, 8_390m)], [rpj]).Facturas.Single();

        Assert.Equal(EstadoFacturaAutomatica.Lista, r.Estado);
        Assert.Contains(r.Propuesta!.Asiento, l => l.Cuenta == "24080201" && l.Debito == 5_890m);
        Assert.Contains(r.Propuesta.Asiento, l => l.Cuenta == "24080221" && l.Debito == 2_500m);
        Assert.Equal(r.Propuesta.Asiento.Sum(l => l.Debito), r.Propuesta.Asiento.Sum(l => l.Credito));
    }
}
