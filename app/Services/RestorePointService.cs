using System.Globalization;

namespace DlrowOptimizer;

/// <summary>O que aconteceu com o pedido de um ponto de restauração.</summary>
public enum RestorePointOutcome
{
    /// <summary>Um ponto novo apareceu na lista do Windows depois do pedido.</summary>
    Created,

    /// <summary>O Windows não criou outro, e o ponto mais novo da lista tem menos de 24 horas.</summary>
    AlreadyRecent,

    /// <summary>O Windows não informou erro, mas a lista de pontos não pôde ser lida para conferir.</summary>
    Unconfirmed,

    /// <summary>Não há ponto novo nem um recente.</summary>
    Failed
}

/// <summary>Resultado do pedido, com a frase que vai para a tela.</summary>
public sealed record RestorePointResult(RestorePointOutcome Outcome, string Message)
{
    /// <summary>O pedido não terminou em falha: há um ponto novo, um recente, ou o Windows aceitou sem erro.</summary>
    public bool Usable => Outcome != RestorePointOutcome.Failed;
}

/// <summary>
/// Pede ao Windows um ponto de restauração e confere, na lista de pontos, se ele foi criado.
/// O Windows aceita um ponto novo a cada 24 horas; dentro desse intervalo o pedido não cria
/// nada, e por isso a resposta do comando sozinha não serve de prova.
/// <para>
/// O serviço não liga a Proteção do Sistema nem muda o intervalo entre pontos: são escolhas
/// de quem usa o computador e não devem ser alteradas em silêncio.
/// </para>
/// </summary>
public sealed class RestorePointService
{
    private const string Marker = "AETHERIS-RP";
    private const int TimeoutMs = 180_000;

    /// <summary>Quanto da resposta do Windows cabe na frase da tela antes de ser cortada.</summary>
    private const int MaxAnswerLength = 220;

    /// <summary>
    /// Guarda o ponto mais novo antes e depois do pedido e escreve uma linha com o veredito.
    /// A recusa do Windows é capturada e devolvida nessa linha: o texto dela muda com o idioma
    /// do sistema e não serve para decidir nada, só para ser mostrado. Só aspas simples, porque
    /// o script viaja inteiro como um argumento do powershell.exe.
    /// </summary>
    private const string Script =
        "[Console]::OutputEncoding = [System.Text.Encoding]::UTF8; " +
        "$listed = $true; $before = $null; $after = $null; $refusal = $null; " +
        "try { $before = @(Get-ComputerRestorePoint -ErrorAction Stop | Sort-Object SequenceNumber)[-1] } catch { $listed = $false }; " +
        "try { Checkpoint-Computer -Description 'Aetheris' -RestorePointType 'MODIFY_SETTINGS' -WarningAction SilentlyContinue } catch { $refusal = [string]$_.Exception.Message }; " +
        "try { $after = @(Get-ComputerRestorePoint -ErrorAction Stop | Sort-Object SequenceNumber)[-1] } catch { $listed = $false }; " +
        "if ($listed -and $after -and (-not $before -or $after.SequenceNumber -gt $before.SequenceNumber)) { '" + Marker + " created' } " +
        "elseif ($listed -and $after -and ((Get-Date) - $after.ConvertToDateTime($after.CreationTime)).TotalMinutes -lt 1440) { '" + Marker + " existing ' + $after.ConvertToDateTime($after.CreationTime).ToString('o') } " +
        "elseif ($refusal) { '" + Marker + " refused ' + ($refusal -replace '\\s+', ' ') } " +
        "elseif ($listed) { '" + Marker + " missing' } " +
        "else { '" + Marker + " unconfirmed' }";

    private Task<RestorePointResult>? _request;

    /// <summary>
    /// Um pedido por vez: quem pede enquanto outro pedido corre recebe a resposta dele, em vez
    /// de disparar um segundo comando que o Windows recusaria. Chamado sempre pela thread da janela.
    /// </summary>
    public Task<RestorePointResult> CreateAsync() =>
        _request is { IsCompleted: false } running ? running : _request = RequestAsync();

    private static async Task<RestorePointResult> RequestAsync()
    {
        var run = await ProcessRunner.RunPowerShellAsync(Script, elevated: true, TimeoutMs).ConfigureAwait(false);
        var result = run switch
        {
            { Started: false } => new RestorePointResult(RestorePointOutcome.Failed, $"Ponto de restauração não criado. {run.FriendlyMessage}"),
            { TimedOut: true } => new RestorePointResult(RestorePointOutcome.Failed,
                $"Ponto de restauração não criado. O Windows não terminou o pedido em {TimeoutMs / 60_000} minutos."),
            _ => Interpret(run.ExitCode == 0, run.Output, run.Error, DateTime.Now)
        };

        if (result.Outcome != RestorePointOutcome.Created)
            AppLogger.Warning("O pedido do ponto de restauração não criou um ponto novo.", new { Outcome = result.Outcome.ToString(), run.ExitCode, run.Output, run.Error });
        return result;
    }

    /// <summary>Traduz a saída do comando no resultado que a tela mostra.</summary>
    /// <param name="succeeded">O comando rodou até o fim e saiu com código zero.</param>
    /// <param name="output">A saída padrão, onde fica a linha do veredito.</param>
    /// <param name="error">O que o PowerShell escreveu na saída de erro.</param>
    /// <param name="now">A hora local de agora, para dizer "hoje" ou "ontem".</param>
    public static RestorePointResult Interpret(bool succeeded, string output, string error, DateTime now)
    {
        var verdict = output
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .LastOrDefault(line => line.StartsWith(Marker + " ", StringComparison.Ordinal));
        if (!succeeded || verdict is null) return Refused(error);

        var parts = verdict[(Marker.Length + 1)..].Split(' ', 2, StringSplitOptions.TrimEntries);
        var argument = parts.Length == 2 ? parts[1] : string.Empty;
        switch (parts[0])
        {
            case "created":
                return new RestorePointResult(RestorePointOutcome.Created, "Ponto de restauração criado pelo Windows.");
            case "existing":
                // O PowerShell escreve a hora local do ponto, sem fuso; só uma hora marcada como UTC é convertida.
                var existing = DateTime.TryParse(argument, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var created)
                    ? $"já existe um de {DescribeMoment(created.Kind == DateTimeKind.Utc ? created.ToLocalTime() : created, now)}"
                    : "já existe um das últimas 24 horas";
                return new RestorePointResult(RestorePointOutcome.AlreadyRecent,
                    $"O Windows não criou outro ponto de restauração: {existing}, e ele aceita um novo a cada 24 horas.");
            case "unconfirmed":
                return new RestorePointResult(RestorePointOutcome.Unconfirmed,
                    "O Windows aceitou o pedido do ponto de restauração, mas a lista de pontos não pôde ser lida para conferir.");
            case "missing":
                return new RestorePointResult(RestorePointOutcome.Failed,
                    "O Windows não informou erro, mas nenhum ponto de restauração novo apareceu na lista.");
            case "refused":
                return Refused(argument);
            default:
                return Refused(error);
        }
    }

    /// <summary>
    /// A recusa, com a resposta do próprio Windows e o que conferir em seguida: a Proteção do
    /// Sistema desligada no disco do Windows é o motivo mais comum.
    /// </summary>
    private static RestorePointResult Refused(string windowsAnswer)
    {
        const string next = "Confira se a Proteção do Sistema está ligada no disco do Windows.";
        var answer = string.Join(' ', windowsAnswer.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (answer.Length == 0)
            return new RestorePointResult(RestorePointOutcome.Failed, $"Ponto de restauração não criado. O Windows não disse o motivo. {next}");

        if (answer.Length > MaxAnswerLength)
        {
            // Corta no fim de uma palavra, a não ser que a resposta seja um bloco sem espaços.
            var wordEnd = answer.LastIndexOf(' ', MaxAnswerLength);
            answer = answer[..(wordEnd > MaxAnswerLength / 2 ? wordEnd : MaxAnswerLength)].TrimEnd(' ', ',', ';', ':') + "…";
        }
        else if (!".!?".Contains(answer[^1])) answer += ".";
        return new RestorePointResult(RestorePointOutcome.Failed, $"Ponto de restauração não criado. O Windows respondeu: {answer} {next}");
    }

    private static string DescribeMoment(DateTime moment, DateTime now)
    {
        var time = moment.ToString("HH:mm", CultureInfo.InvariantCulture);
        if (moment.Date == now.Date) return $"hoje às {time}";
        if (moment.Date == now.Date.AddDays(-1)) return $"ontem às {time}";
        return $"{moment.ToString("dd/MM", CultureInfo.InvariantCulture)} às {time}";
    }
}
