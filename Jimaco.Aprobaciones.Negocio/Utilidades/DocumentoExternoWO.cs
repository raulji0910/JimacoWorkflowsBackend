using System.Globalization;

namespace Jimaco.Aprobaciones.Negocio.Utilidades;

/// <summary>
/// Separa el <c>NúmDocumentoExterno</c> de una OC de World Office en los números de Cotización que
/// trae. La convención es guión ("15864 - 15777"), pero el 2026-12-03 llegó la OC 20339 con
/// "15945 16796" (espacio) y quedó sin Hoja de Alistamiento.
///
/// Regla, pensada para no cambiar nada de lo que ya funcionaba:
/// 1. Se parte por guión, igual que antes.
/// 2. Un pedazo que ya se leía como número se deja tal cual.
/// 3. Solo si NO se leía, y está hecho únicamente de números separados por espacio, coma, punto y
///    coma o "/", se toma cada número por separado ("15945 16796" → 15945 y 16796).
/// 4. Cualquier otro pedazo (con letras: "IMP 35", "inventario") se devuelve igual que antes, para
///    que se siga ignorando — así nunca se liga por error la Cotización 35.
/// </summary>
public static class DocumentoExternoWO
{
    private static readonly char[] SeparadoresExtra = [' ', '\t', ',', ';', '/'];

    public static IReadOnlyList<string> Partes(string? numDocumentoExterno)
    {
        var resultado = new List<string>();
        if (string.IsNullOrWhiteSpace(numDocumentoExterno)) return resultado;

        foreach (var parte in numDocumentoExterno.Split('-', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            if (decimal.TryParse(parte, CultureInfo.InvariantCulture, out _))
            {
                resultado.Add(parte);
                continue;
            }

            var numeros = parte.Split(SeparadoresExtra, StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            if (numeros.Length >= 2 && numeros.All(n => n.All(char.IsAsciiDigit)))
                resultado.AddRange(numeros);
            else
                resultado.Add(parte);
        }

        return resultado;
    }
}
