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
    public Task<PowerPlanActionResult> ApplyPresetAsync(string preset) => preset switch
    {
        "Balanced" => RunPowerCfgAsync(new[] { "/setactive", "SCHEME_BALANCED" }, "Esquema Equilibrado ativado."),
        "HighPerformance" => RunPowerCfgAsync(new[] { "/setactive", "SCHEME_MIN" }, "Esquema Alto desempenho ativado."),
        "PowerSaver" => RunPowerCfgAsync(new[] { "/setactive", "SCHEME_MAX" }, "Esquema Economia de energia ativado."),
        _ => Task.FromResult(new PowerPlanActionResult(false, "Preset de energia desconhecido."))
    };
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
