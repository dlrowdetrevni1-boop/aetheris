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

    public static bool IsProtectedRegistryPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return true;
        var normalized = path.Replace('/', '\\').Trim();
        if (ProtectedRegistryFragments.Any(fragment => normalized.StartsWith(fragment, StringComparison.OrdinalIgnoreCase)))
            return true;

        const string servicesPrefix = @"SYSTEM\CurrentControlSet\Services\";
        if (normalized.StartsWith(servicesPrefix, StringComparison.OrdinalIgnoreCase))
        {
            var serviceName = normalized[servicesPrefix.Length..].Split('\\', 2)[0];
            return IsProtectedService(serviceName);
        }

        return false;
    }

    public static void EnsureRegistryWriteAllowed(string path)
    {
        if (IsProtectedRegistryPath(path))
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
