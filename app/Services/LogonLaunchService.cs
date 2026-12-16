using System.IO;
using Microsoft.Win32;

namespace DlrowOptimizer;

/// <summary><see cref="Enabled"/> é nulo quando o Agendador de Tarefas não respondeu à releitura.</summary>
public sealed record LogonLaunchResult(bool Success, bool? Enabled, string Message);

/// <summary>
/// Abrir o Aetheris quando a pessoa entra no Windows.
///
/// O Aetheris pede elevação, e o Windows não inicia pelo valor Run do Registro um programa
/// que pede elevação. Por isso o início usa uma tarefa do Agendador de Tarefas, que roda com
/// os privilégios mais altos na sessão da própria pessoa, sem a pergunta do UAC.
/// </summary>
public static class LogonLaunchService
{
    public const string TaskName = "Aetheris - Abrir ao entrar";

    private const string LegacyRunPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string LegacyRunValue = "DlrowOptimizer";

    private const int TimeoutMs = 30_000;

    /// <summary>
    /// Diz se a tarefa existe, está habilitada e aponta para este executável. Nulo quando a
    /// consulta falhou: uma leitura que não aconteceu não vale como "desativado".
    /// </summary>
    public static async Task<bool?> IsEnabledAsync(CancellationToken cancellationToken = default)
    {
        if (Environment.ProcessPath is not { Length: > 0 } executable) return null;
        var result = await ProcessRunner.RunPowerShellAsync(BuildQueryScript(executable), elevated: false, TimeoutMs, cancellationToken).ConfigureAwait(false);
        if (result.Success && result.Output.Contains("logon-task:on", StringComparison.Ordinal)) return true;
        if (result.Success && result.Output.Contains("logon-task:off", StringComparison.Ordinal)) return false;
        AppLogger.Warning("O Agendador de Tarefas não informou se o Aetheris abre ao entrar no Windows", result.FriendlyMessage);
        return null;
    }

    /// <summary>
    /// Cria ou remove a tarefa e confere o resultado relendo o Agendador. O valor Run que versões
    /// anteriores gravavam é apagado nos dois casos, para o Aetheris não abrir duas vezes.
    /// </summary>
    public static async Task<LogonLaunchResult> SetEnabledAsync(bool enabled, CancellationToken cancellationToken = default)
    {
        if (!ProcessRunner.IsAdministrator())
            return new LogonLaunchResult(false, false, "Esta opção precisa do Aetheris aberto como administrador.");
        if (Environment.ProcessPath is not { Length: > 0 } executable || !File.Exists(executable))
            return new LogonLaunchResult(false, false, "O caminho do executável do Aetheris não foi encontrado.");

        var script = enabled ? BuildRegisterScript(executable) : BuildUnregisterScript();
        var result = await ProcessRunner.RunPowerShellAsync(script, elevated: true, TimeoutMs, cancellationToken).ConfigureAwait(false);
        if (!result.Success) AppLogger.Warning("O Agendador de Tarefas recusou a alteração do início com o Windows", result.FriendlyMessage);

        var now = await IsEnabledAsync(cancellationToken).ConfigureAwait(false);
        if (now is null)
            return new LogonLaunchResult(false, null, "O Agendador de Tarefas do Windows não respondeu. A alteração não foi confirmada.");
        if (now != enabled)
        {
            return new LogonLaunchResult(false, now, enabled
                ? "O Agendador de Tarefas do Windows não criou a tarefa."
                : "O Agendador de Tarefas do Windows não removeu a tarefa.");
        }

        RemoveLegacyRunValue(executable);
        return new LogonLaunchResult(true, now, enabled
            ? "O Aetheris vai abrir quando você entrar no Windows."
            : "O Aetheris não abre mais sozinho ao entrar no Windows.");
    }

    /// <summary>
    /// Versões anteriores gravavam o início no valor Run, que o Windows ignora para um programa
    /// elevado. Verdadeiro quando esse valor ainda aponta para este executável.
    /// </summary>
    public static bool HasLegacyRunValue()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(LegacyRunPath);
            return Environment.ProcessPath is { Length: > 0 } executable &&
                   key?.GetValue(LegacyRunValue)?.ToString() is { } value &&
                   value.Contains(executable, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception exception) when (exception is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            return false;
        }
    }

    private static void RemoveLegacyRunValue(string executable)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(LegacyRunPath, writable: true);
            if (key?.GetValue(LegacyRunValue)?.ToString() is { } value && value.Contains(executable, StringComparison.OrdinalIgnoreCase))
                key.DeleteValue(LegacyRunValue, throwOnMissingValue: false);
        }
        catch (Exception exception) when (exception is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            AppLogger.Warning("O valor Run antigo do Aetheris não foi apagado", exception.Message);
        }
    }

    // O caminho entra nos scripts como literal de aspas simples do PowerShell. O Agendador
    // guarda o programa entre aspas duplas, que a comparação tira antes de comparar.
    private static string BuildQueryScript(string executable) =>
        $"$task = Get-ScheduledTask -TaskName {Quote(TaskName)} -ErrorAction SilentlyContinue; " +
        $"if ($task -and $task.Settings.Enabled -and @($task.Actions | Where-Object {{ $_.Execute -and $_.Execute.Trim([char]34) -ieq {Quote(executable)} }}).Count -gt 0) {{ 'logon-task:on' }} else {{ 'logon-task:off' }}";

    private static string BuildRegisterScript(string executable)
    {
        var folder = Path.GetDirectoryName(executable) ?? string.Empty;
        var action = folder.Length == 0
            ? $"New-ScheduledTaskAction -Execute {Quote($"\"{executable}\"")}"
            : $"New-ScheduledTaskAction -Execute {Quote($"\"{executable}\"")} -WorkingDirectory {Quote(folder)}";

        // Sem limite de tempo e sem depender da tomada: os padrões do Agendador encerram a
        // tarefa depois de três dias e não a iniciam num notebook na bateria.
        return
            "$user = [System.Security.Principal.WindowsIdentity]::GetCurrent().Name; " +
            $"$action = {action}; " +
            "$trigger = New-ScheduledTaskTrigger -AtLogOn -User $user; " +
            "$principal = New-ScheduledTaskPrincipal -UserId $user -LogonType Interactive -RunLevel Highest; " +
            "$settings = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -ExecutionTimeLimit ([TimeSpan]::Zero); " +
            $"Register-ScheduledTask -TaskName {Quote(TaskName)} -Action $action -Trigger $trigger -Principal $principal -Settings $settings " +
            $"-Description {Quote("Abre o Aetheris quando você entra no Windows. Criada pela opção em Perfil e ajustes.")} -Force | Out-Null";
    }

    private static string BuildUnregisterScript() =>
        $"if (Get-ScheduledTask -TaskName {Quote(TaskName)} -ErrorAction SilentlyContinue) {{ Unregister-ScheduledTask -TaskName {Quote(TaskName)} -Confirm:$false }}";

    private static string Quote(string value) => $"'{value.Replace("'", "''")}'";
}
