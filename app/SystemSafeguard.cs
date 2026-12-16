using System.Collections.Immutable;
using System.Diagnostics;

namespace DlrowOptimizer;

/// <summary>
/// Guarda central para operações que podem afetar a estabilidade do Windows.
/// Serviços protegidos e chaves de kernel não podem ser alterados pelo otimizador.
/// </summary>
public static class SystemSafeguard
{
    private static readonly HashSet<string> ProtectedServices = new(StringComparer.OrdinalIgnoreCase)
    {
        "Dwm", "DcomLaunch", "Explorer", "RpcSs", "PlugPlay", "SystemEventsBroker",
        "CoreMessagingRegistrar", "EventLog", "LanmanServer", "Dhcp", "Dnscache"
    };

    private static readonly ImmutableArray<string> ProtectedRegistryFragments =
    [
        @"SYSTEM\CurrentControlSet\Control\PriorityControl",
        @"SYSTEM\CurrentControlSet\Control\Session Manager\Executive"
    ];

    /// <summary>
    /// Valores que o Aetheris grava dentro de uma chave protegida, um a um. O resto da chave
    /// continua bloqueado: a exceção vale para o valor, não para a chave inteira.
    /// </summary>
    private static readonly ImmutableArray<(string Path, string ValueName)> AllowedProtectedValues =
    [
        (@"SYSTEM\CurrentControlSet\Control\PriorityControl", "Win32PrioritySeparation")
    ];

    private static readonly HashSet<string> NeverDisableServices = new(StringComparer.OrdinalIgnoreCase)
    {
        // User-requested safety policy: these diagnostic/compatibility services must never be disabled by Aetheris.
        "PcaSvc", "DPS", "DiagTrack", "SysMain", "Sysmon"
    };

    public static bool IsProtectedService(string? serviceName) =>
        !string.IsNullOrWhiteSpace(serviceName) && ProtectedServices.Contains(serviceName.Trim());

    public static bool IsNeverDisableService(string? serviceName) =>
        !string.IsNullOrWhiteSpace(serviceName) && NeverDisableServices.Contains(serviceName.Trim());

    public static void EnsureServiceDisableAllowed(string serviceName)
    {
        if (IsNeverDisableService(serviceName))
            throw new InvalidOperationException(
                $"Operação bloqueada por política de segurança: o serviço '{serviceName}' não será desativado pelo Aetheris.");
    }

    public static void EnsureServiceOperationAllowed(string serviceName)
    {
        if (IsProtectedService(serviceName))
        {
            throw new InvalidOperationException(
                $"Operação bloqueada por segurança: o serviço '{serviceName}' é essencial para a estabilidade do Windows.");
        }
    }

    /// <summary>
    /// Diz se gravar na chave é proibido. Com <paramref name="valueName"/>, um valor da lista de
    /// exceções, e só ele, pode ser gravado na própria chave protegida.
    /// </summary>
    public static bool IsProtectedRegistryPath(string? path, string? valueName = null)
    {
        if (string.IsNullOrWhiteSpace(path)) return true;
        var normalized = path.Replace('/', '\\').Trim();
        if (ProtectedRegistryFragments.Any(fragment => normalized.StartsWith(fragment, StringComparison.OrdinalIgnoreCase)))
            return !IsAllowedProtectedValue(normalized, valueName);

        const string servicesPrefix = @"SYSTEM\CurrentControlSet\Services\";
        if (normalized.StartsWith(servicesPrefix, StringComparison.OrdinalIgnoreCase))
        {
            var serviceName = normalized[servicesPrefix.Length..].Split('\\', 2)[0];
            return IsProtectedService(serviceName);
        }

        return false;
    }

    private static bool IsAllowedProtectedValue(string normalizedPath, string? valueName) =>
        !string.IsNullOrEmpty(valueName) && AllowedProtectedValues.Any(allowed =>
            normalizedPath.TrimEnd('\\').Equals(allowed.Path, StringComparison.OrdinalIgnoreCase)
            && valueName.Equals(allowed.ValueName, StringComparison.OrdinalIgnoreCase));

    public static void EnsureRegistryWriteAllowed(string path, string? valueName = null)
    {
        if (IsProtectedRegistryPath(path, valueName))
        {
            throw new InvalidOperationException(
                $"Alteração bloqueada por segurança: a chave '{path}' é crítica para o Windows.");
        }
    }

    /// <summary>Impede prioridade RealTime/High para evitar starvation da interface e dos serviços do sistema.</summary>
    public static ProcessPriorityClass ClampProcessPriority(ProcessPriorityClass requested) =>
        requested switch
        {
            ProcessPriorityClass.RealTime => ProcessPriorityClass.AboveNormal,
            ProcessPriorityClass.High => ProcessPriorityClass.AboveNormal,
            _ => requested
        };
}
