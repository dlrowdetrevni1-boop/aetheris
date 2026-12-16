using System.Globalization;
using System.Text;

namespace DlrowOptimizer;

/// <summary>Comparação de texto usada pela busca do topo e pelos filtros das listas.</summary>
internal static class SearchText
{
    /// <summary>Minúsculas e sem acentos, para "servico" achar "Serviço".</summary>
    public static string Fold(string text)
    {
        var decomposed = text.Normalize(NormalizationForm.FormD);
        var folded = new StringBuilder(decomposed.Length);
        foreach (var character in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(character) != UnicodeCategory.NonSpacingMark)
                folded.Append(char.ToLowerInvariant(character));
        }
        return folded.ToString();
    }

    /// <summary>Verdadeiro quando todas as palavras de <paramref name="foldedQuery"/> aparecem em <paramref name="foldedText"/>.</summary>
    public static bool ContainsAll(string foldedText, string foldedQuery)
    {
        foreach (var token in foldedQuery.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            if (!foldedText.Contains(token, StringComparison.Ordinal)) return false;
        }
        return true;
    }
}
