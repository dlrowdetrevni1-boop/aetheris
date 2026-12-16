using System.Globalization;
using System.Text.RegularExpressions;

namespace DlrowOptimizer;

/// <summary>Como um arquivo de configuração de jogo escreve uma chave e o valor dela.</summary>
public enum GameConfigFormat
{
    /// <summary><c>chave=valor</c>, em qualquer seção: o GameUserSettings.ini dos jogos em Unreal.</summary>
    Ini,

    /// <summary><c>"chave" "valor"</c>: os arquivos KeyValues da Valve e da Respawn.</summary>
    KeyValues,

    /// <summary><c>chave:valor</c>: o options.txt do Minecraft.</summary>
    Options
}

/// <summary>
/// Lê e troca o valor de uma chave no texto de um arquivo de configuração de jogo.
///
/// Só o trecho do valor é reescrito: comentários, espaços, ordem das linhas e quebras de linha
/// ficam como o jogo deixou. Uma chave que não está no texto nunca é acrescentada, porque o
/// Aetheris não sabe em que seção o jogo a leria.
/// </summary>
public static class GameConfigText
{
    /// <summary>O valor da primeira linha que tem a chave, ou nulo quando ela não está no texto.</summary>
    public static string? Read(GameConfigFormat format, string text, string key)
    {
        var match = Pattern(format, key).Match(text);
        return match.Success ? match.Groups["value"].Value : null;
    }

    /// <summary>
    /// Troca o valor em todas as linhas que têm a chave. <paramref name="replace"/> recebe o valor
    /// atual de cada linha e devolve o novo, ou nulo para deixar a linha como está.
    /// </summary>
    public static string Write(GameConfigFormat format, string text, string key, Func<string, string?> replace) =>
        Pattern(format, key).Replace(text, match =>
        {
            var replacement = replace(match.Groups["value"].Value);
            return replacement is null
                ? match.Value
                : match.Groups["head"].Value + replacement + match.Groups["tail"].Value;
        });

    // O "$" do modo Multiline só reconhece "\n"; o "\r" de um arquivo em CRLF fica no grupo tail.
    private static Regex Pattern(GameConfigFormat format, string key)
    {
        var name = Regex.Escape(key);
        return format switch
        {
            GameConfigFormat.Ini => new Regex(
                $@"^(?<head>[ \t]*{name}[ \t]*=[ \t]*)(?<value>[^\r\n]*?)(?<tail>[ \t]*\r?)$",
                RegexOptions.Multiline | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant),
            GameConfigFormat.KeyValues => new Regex(
                $@"^(?<head>[ \t]*""{name}""[ \t]+"")(?<value>[^""\r\n]*)(?<tail>""[^\r\n]*\r?)$",
                RegexOptions.Multiline | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant),
            GameConfigFormat.Options => new Regex(
                $@"^(?<head>{name}:)(?<value>[^\r\n]*?)(?<tail>\r?)$",
                RegexOptions.Multiline | RegexOptions.CultureInvariant),
            _ => throw new ArgumentOutOfRangeException(nameof(format))
        };
    }
}

/// <summary>
/// Interpreta e escreve valores no mesmo formato em que o jogo os gravou: <c>True</c> continua
/// com maiúscula, <c>1</c> continua número, <c>100.000000</c> continua com seis casas.
/// </summary>
public static class GameConfigValue
{
    /// <summary>Verdadeiro, falso ou nulo quando o texto não é um liga/desliga conhecido.</summary>
    public static bool? ReadToggle(string raw) => raw.Trim() switch
    {
        "1" => true,
        "0" => false,
        var text when text.Equals("true", StringComparison.OrdinalIgnoreCase) => true,
        var text when text.Equals("false", StringComparison.OrdinalIgnoreCase) => false,
        _ => null
    };

    /// <summary>O liga/desliga escrito como <paramref name="like"/> está escrito.</summary>
    public static string FormatToggle(string like, bool value)
    {
        var sample = like.Trim();
        if (sample is "1" or "0") return value ? "1" : "0";

        var word = value ? "true" : "false";
        if (sample.Length > 1 && sample.All(character => !char.IsLetter(character) || char.IsUpper(character)))
            return word.ToUpperInvariant();
        return sample.Length > 0 && char.IsUpper(sample[0])
            ? char.ToUpperInvariant(word[0]) + word[1..]
            : word;
    }

    /// <summary>Um nível inteiro, aceito também quando o jogo o gravou com casas decimais zeradas.</summary>
    public static bool TryReadLevel(string raw, out int level)
    {
        level = 0;
        if (!double.TryParse(raw.Trim(), NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var number))
            return false;
        if (number != Math.Floor(number) || number is < int.MinValue or > int.MaxValue) return false;
        level = (int)number;
        return true;
    }

    /// <summary>O nível com o mesmo número de casas decimais de <paramref name="like"/>.</summary>
    public static string FormatLevel(string like, int level)
    {
        var sample = like.Trim();
        var point = sample.IndexOf('.');
        var decimals = point < 0 ? 0 : sample.Length - point - 1;
        return level.ToString("F" + decimals.ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);
    }
}
