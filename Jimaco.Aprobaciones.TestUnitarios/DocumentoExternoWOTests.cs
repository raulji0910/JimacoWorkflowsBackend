using System.Globalization;
using Jimaco.Aprobaciones.Negocio.Utilidades;

namespace Jimaco.Aprobaciones.TestUnitarios;

/// <summary>
/// OC 20339 (2026-12-03): documento externo "15945 16796" (espacio en vez de guión) quedó sin Hoja de
/// Alistamiento. Se arregla sin cambiar lo que ya se leía bien: los valores de abajo son reales de prod.
/// </summary>
public class DocumentoExternoWOTests
{
    // Lo que hace el Sincronizador con cada pedazo: solo los que son número se buscan como COT.
    private static List<decimal> Numeros(IEnumerable<string> partes) =>
        partes.Select(p => decimal.TryParse(p, CultureInfo.InvariantCulture, out var n) ? (decimal?)n : null)
            .Where(n => n is not null).Select(n => n!.Value).ToList();

    // Comportamiento anterior, tal cual estaba en Program.cs.
    private static List<decimal> NumerosAntes(string? valor) =>
        string.IsNullOrWhiteSpace(valor) ? [] : Numeros(valor.Split('-', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries));

    [Theory]
    [InlineData("17033 - inventario")]
    [InlineData("946 - 945 - 933")]
    [InlineData("16656 - 16804")]
    [InlineData("16148 -")]
    [InlineData("16656- 16567")]
    [InlineData("15609 -15634")]
    [InlineData("PROMOCIONAL")]
    [InlineData("stock jimaco")]
    [InlineData("OBSEQUIO PROMOCIONAL")]
    [InlineData("16652-muestras cm &")]
    [InlineData("IMP 35")]
    [InlineData(" IMPJ 33")]
    [InlineData("EXPOSOLA-RM151")]
    [InlineData("GARANTÍA COTFJ-15129")]
    [InlineData("15097 - 834")]
    [InlineData("PRUEBAS  BOTAS QUIFA")]
    [InlineData("16179")]
    [InlineData("15945,16796")]
    [InlineData("")]
    [InlineData(null)]
    public void Lo_que_ya_se_leia_queda_igual(string? valor)
    {
        Assert.Equal(NumerosAntes(valor), Numeros(DocumentoExternoWO.Partes(valor)));
    }

    [Theory]
    [InlineData("15945 16796", new[] { 15945, 16796 })]
    [InlineData("15945  16796", new[] { 15945, 16796 })]
    [InlineData("15945, 16796", new[] { 15945, 16796 })]
    [InlineData("15945 / 16796", new[] { 15945, 16796 })]
    [InlineData("15945 16796 - 17000", new[] { 15945, 16796, 17000 })]
    [InlineData("15779-784 15097", new[] { 15779, 784, 15097 })]
    public void Numeros_separados_por_espacio_o_coma_se_leen_cada_uno(string valor, int[] esperado)
    {
        Assert.Equal(esperado.Select(n => (decimal)n).ToList(), Numeros(DocumentoExternoWO.Partes(valor)));
    }

    [Theory]
    [InlineData("IMP 35")]
    [InlineData("IMPJ 29")]
    [InlineData("OFICINA JIMACO")]
    [InlineData("COT 15945")]
    public void Texto_con_letras_no_liga_ninguna_cotizacion(string valor)
    {
        Assert.Empty(Numeros(DocumentoExternoWO.Partes(valor)));
    }
}
