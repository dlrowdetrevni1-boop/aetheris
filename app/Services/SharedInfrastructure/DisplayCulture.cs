using System.Globalization;

namespace DlrowOptimizer;

/// <summary>
/// Cultura dos números mostrados na interface. O texto do aplicativo é em português em qualquer
/// Windows, então a vírgula decimal não pode depender do idioma do sistema.
/// </summary>
internal static class DisplayCulture
{
    public static readonly CultureInfo Portuguese = CultureInfo.GetCultureInfo("pt-BR");

    /// <summary>Formata um texto interpolado com a cultura da interface.</summary>
    public static string Format(FormattableString text) => text.ToString(Portuguese);
}
