using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace DlrowOptimizer;

/// <summary>
/// Tira o andamento e o veredito do que o SFC, o DISM e o CHKDSK escrevem.
///
/// As linhas com porcentagem movem a barra. O que a ferramenta escreve depois da última delas
/// é o resultado, que a tela mostra quando o processo sai. O que vem antes da primeira é
/// cabeçalho (versão da ferramenta, rótulo do volume) e não vira mensagem.
///
/// Recebe a saída de duas formas: a tela inteira do pseudoconsole a cada mudança
/// (<see cref="ReportScreen"/>) ou linha a linha quando a leitura é por pipe
/// (<see cref="ReportLine"/>). É thread-safe porque stdout e stderr chegam em threads diferentes.
/// </summary>
public sealed class RepairProgressTracker(IProgress<RepairProgressUpdate> progress)
{
    // Cobre "23%", "[  45,2% ]" e "[==== 45.2% ]".
    private static readonly Regex PercentPattern = new(
        @"(?<!\d)(\d{1,3}(?:[.,]\d+)?)\s*%",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private const int SummaryMaxLength = 260;

    private readonly object _gate = new();
    private readonly StringBuilder _afterProgress = new();
    private double _lastPercent;
    private int _lastReported = -1;
    private bool _sawPercent;

    /// <summary>
    /// A primeira frase que a ferramenta escreveu depois da última linha de andamento: é o
    /// veredito dela. Nulo quando ela terminou sem informar andamento, porque aí o que há
    /// no começo da saída é o cabeçalho, não o resultado.
    /// </summary>
    public string? Summary
    {
        get
        {
            string text;
            lock (_gate)
            {
                if (!_sawPercent) return null;
                text = _afterProgress.ToString().Trim();
            }

            if (text.Length == 0) return null;
            var end = text.IndexOf(". ", StringComparison.Ordinal);
            var sentence = end < 0 ? text : text[..(end + 1)];
            return sentence.Length <= SummaryMaxLength ? sentence : sentence[..SummaryMaxLength].TrimEnd() + "…";
        }
    }

    /// <summary>
    /// A tela do pseudoconsole, de cima para baixo. O andamento é a última porcentagem que
    /// aparece nela, e as linhas abaixo dessa são o resultado.
    /// </summary>
    public void ReportScreen(IReadOnlyList<string> lines)
    {
        for (var index = lines.Count - 1; index >= 0; index--)
        {
            if (!TryReadPercent(lines[index], out var value, out var afterBar)) continue;

            var result = new StringBuilder(afterBar);
            for (var below = index + 1; below < lines.Count; below++)
            {
                var text = lines[below].Trim();
                if (text.Length == 0) continue;
                if (result.Length > 0) result.Append(' ');
                result.Append(text);
            }

            Advance(value, result.ToString());
            return;
        }
    }

    /// <summary>Uma linha lida do pipe, quando não há pseudoconsole.</summary>
    public void ReportLine(string? line)
    {
        if (string.IsNullOrWhiteSpace(line)) return;

        // O sfc.exe repinta a barra na mesma linha com \b.
        var text = line.Replace("\b", string.Empty).Replace("\r", string.Empty).Trim();
        if (text.Length == 0) return;

        if (TryReadPercent(text, out var value, out var afterBar))
        {
            Advance(value, afterBar);
            return;
        }

        lock (_gate)
        {
            if (!_sawPercent) return;
            if (_afterProgress.Length > 0) _afterProgress.Append(' ');
            _afterProgress.Append(text);
        }
    }

    /// <summary>
    /// A porcentagem de uma linha de andamento. O CHKDSK escreve "Estágio: 32%; Total: 11%", e o
    /// total é a última da linha. O DISM escreve o veredito na mesma linha, depois de fechar a
    /// barra com "]": esse trecho volta em <paramref name="afterBar"/>.
    /// </summary>
    private static bool TryReadPercent(string line, out double value, out string afterBar)
    {
        value = 0;
        afterBar = string.Empty;

        var matches = PercentPattern.Matches(line);
        if (matches.Count == 0) return false;

        var last = matches[^1];
        if (!double.TryParse(last.Groups[1].Value.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out value))
            return false;

        var close = line.IndexOf(']', last.Index + last.Length);
        if (close >= 0) afterBar = line[(close + 1)..].Trim();
        return true;
    }

    private void Advance(double value, string result)
    {
        int whole;
        lock (_gate)
        {
            // A barra não volta: o DISM recomeça a contagem a cada fase.
            _lastPercent = Math.Max(_lastPercent, Math.Clamp(value, 0, 100));
            _sawPercent = true;
            _afterProgress.Clear().Append(result);

            // O CHKDSK escreve várias linhas por segundo; a tela só precisa de um aviso por ponto percentual.
            whole = (int)Math.Floor(_lastPercent);
            if (whole == _lastReported) return;
            _lastReported = whole;
        }

        progress.Report(new RepairProgressUpdate(DisplayCulture.Format($"{whole}%"), whole));
    }
}
