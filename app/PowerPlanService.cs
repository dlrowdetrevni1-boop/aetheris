using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace DlrowOptimizer;

public sealed record PowerPlanEntry(string Guid, string Name, bool IsActive);
public sealed record PowerPlanActionResult(bool Success, string Message);

public sealed class PowerPlanService
{
    public Task<string> ReadActivePlanAsync() => Task.Run(ReadActivePlan);
    public Task<IReadOnlyList<PowerPlanEntry>> ReadPlansAsync() => Task.Run(ReadPlans);
    public Task<PowerPlanActionResult> SetActiveAsync(string guid)
    {
        if (Guid.TryParse(guid, out var schemeGuid))
        {
            if (NativeWin32.SetActivePowerSchemeNative(schemeGuid))
            {
                return Task.FromResult(new PowerPlanActionResult(true, "Esquema de energia ativado instantaneamente via Win32 Powrprof."));
            }
        }
        return RunPowerCfgAsync(new[] { "/setactive", guid }, "Esquema de energia ativado.");
    }
    public Task<PowerPlanActionResult> DeleteAsync(string guid) => RunPowerCfgAsync(new[] { "/delete", guid }, "Esquema de energia excluído.");
    public Task<PowerPlanActionResult> SetHibernateAsync(bool enabled) => RunPowerCfgAsync(enabled ? new[] { "/h", "on" } : new[] { "/h", "off" }, enabled ? "Hibernação ativada." : "Hibernação desativada.");
    /// <summary>
    /// Ativa um dos três planos padrão do Windows. Quando o plano não existe mais (foi apagado,
    /// ou o fabricante só deixou o Equilibrado), uma cópia do original é criada e ativada.
    /// A cópia tem um GUID fixo, então aplicar de novo reativa a mesma cópia em vez de criar outra.
    /// </summary>
    public async Task<PowerPlanActionResult> ApplyPresetAsync(string preset)
    {
        var (alias, original, copy, success) = preset switch
        {
            "Balanced" => ("SCHEME_BALANCED", "381b4222-f694-41f0-9685-ff5bb260df2e", "da5d70e5-8b39-4da5-a274-4e59cb27ec3f", "Plano Equilibrado ativado."),
            "HighPerformance" => ("SCHEME_MIN", "8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c", "7735a7cc-fb1f-4ce3-a67e-e4435a42d0fa", "Plano Alto desempenho ativado."),
            "PowerSaver" => ("SCHEME_MAX", "a1841308-3541-4fab-bc81-f71556f20b4a", "c05e091f-5400-4e57-8985-011200af8297", "Plano Economia de energia ativado."),
            _ => (string.Empty, string.Empty, string.Empty, string.Empty)
        };
        if (alias.Length == 0) return new PowerPlanActionResult(false, "Plano de energia desconhecido.");

        var direct = await RunPowerCfgAsync(new[] { "/setactive", alias }, success).ConfigureAwait(false);
        if (direct.Success) return direct;

        var existing = await RunPowerCfgAsync(new[] { "/setactive", copy }, success).ConfigureAwait(false);
        if (existing.Success) return existing;

        var duplicated = await RunPowerCfgAsync(new[] { "/duplicatescheme", original, copy }, string.Empty).ConfigureAwait(false);
        if (!duplicated.Success) return direct;
        return await RunPowerCfgAsync(new[] { "/setactive", copy }, success).ConfigureAwait(false);
    }
    public Task<bool?> ReadHibernateEnabledAsync() => Task.Run(ReadHibernateEnabled);

    private static bool? ReadHibernateEnabled()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Power", writable: false);
            if (key?.GetValue("HibernateEnabled") is null) return null;
            return Convert.ToInt32(key.GetValue("HibernateEnabled")) != 0;
        }
        catch { return null; }
    }

    private static string ReadActivePlan()
    {
        var output = RunCapture(new[] { "/getactivescheme" });
        var match = Regex.Match(output, @"\(([^)]+)\)");
        return match.Success ? match.Groups[1].Value.Trim() : "Plano ativo não identificado";
    }

    private static IReadOnlyList<PowerPlanEntry> ReadPlans()
    {
        var output = RunCapture(new[] { "/list" });
        var result = new List<PowerPlanEntry>();

        // powercfg traduz o cabeçalho conforme o idioma do Windows.
        // Processar linha a linha evita que \s* atravesse linhas quando um plano não tem nome.
        foreach (var line in output.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
        {
            var match = Regex.Match(
                line,
                @"(?:Power Scheme GUID|GUID do Esquema de Energia):\s*\{?([0-9a-fA-F-]{36})\}?\s*(?:\(([^)]*)\))?\s*(\*)?",
                RegexOptions.IgnoreCase);
            if (!match.Success) continue;

            var guid = match.Groups[1].Value;
            var name = match.Groups[2].Success && !string.IsNullOrWhiteSpace(match.Groups[2].Value)
                ? match.Groups[2].Value.Trim()
                : "Plano sem nome";
            var isActive = line.TrimEnd().EndsWith('*');
            result.Add(new PowerPlanEntry(guid, name, isActive));
        }

        return result;
    }

    private static async Task<PowerPlanActionResult> RunPowerCfgAsync(IReadOnlyList<string> arguments, string success)
    {
        var result = await ProcessRunner.RunCommandAsync("powercfg.exe", arguments, elevated: false, timeoutMs: 8000, encoding: ProcessRunner.ConsoleEncoding);
        return result.Success ? new(true, success) : new(false, result.FriendlyMessage);
    }

    private static string RunCapture(IReadOnlyList<string> arguments)
    {
        var commandLine = string.Join(" ", arguments.Select(argument => argument.Contains(' ') ? $"\"{argument.Replace("\"", "\\\"")}\"" : argument));
        var result = ProcessRunner.RunCommand("powercfg.exe", commandLine, elevated: false, timeoutMs: 5000, encoding: ProcessRunner.ConsoleEncoding);
        return result.Started ? result.Combined : string.Empty;
    }
}
