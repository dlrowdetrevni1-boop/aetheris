using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Win32;

namespace DlrowOptimizer;

public sealed record OptimizationToggleStatus(string OptionKey, bool Enabled, bool Available, string Detail)
{
    public string State => !Available ? "Oculto" : Enabled ? "Ativado" : "Desativado";
}

/// <param name="Note">O que ainda falta para o ajuste valer, quando o Windows gravou e não aplicou na hora.</param>
public sealed record OptimizationToggleResult(bool Success, OptimizationToggleStatus Status, string Message, string Json, string? Note = null)
{
    /// <summary>Cria o resultado e a representação JSON do estado informado.</summary>
    public static OptimizationToggleResult From(string optionKey, bool success, bool enabled, bool available, string detail, string message, string? note = null)
    {
        var status = new OptimizationToggleStatus(optionKey, enabled, available, detail);
        return new OptimizationToggleResult(success, status, message, JsonSerializer.Serialize(status), note);
    }
}

/// <summary>
/// Controlador único para os toggles da aba Otimização. Cada chave é lida antes de ser escrita,
/// cada falha é isolada e o estado devolvido pode ser consumido diretamente pela UI/IPC.
/// </summary>
public sealed class OptimizationController
{
    public static readonly IReadOnlyList<string> OptionKeys = new[]
    {
        "MouseAcceleration", "DriverUpdates", "GlobalNotifications", "UwpBackground",
        "MapsAutoUpdate", "StoreAutoDownload", "FullscreenOptimizations", "GameBar",
        "WindowsSearch", "SysMain", "PrintSpooler", "DiagnosticServices", "WindowsUpdatePause",
        "DeliveryOptimization", "EdgeBackground", "Hags"
    };

    private const string MousePath = @"Control Panel\Mouse";
    private const uint SpiGetMouse = 0x0003;
    private const uint SpiSetMouse = 0x0004;
    private const uint SpifSendChange = 0x0002;
    private const string BackgroundAppsPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\BackgroundAccessApplications";
    private const string GameConfigStorePath = @"System\GameConfigStore";
    private const string GameDvrPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\GameDVR";
    private const string GameDvrPolicyPath = @"SOFTWARE\Policies\Microsoft\Windows\GameDVR";
    private const string StorePolicyPath = @"SOFTWARE\Policies\Microsoft\WindowsStore";
    private const string EdgePolicyPath = @"SOFTWARE\Policies\Microsoft\Edge";
    private const string WindowsUpdatePolicyPath = @"SOFTWARE\Policies\Microsoft\Windows\WindowsUpdate";
    private const string GraphicsDriversPath = @"SYSTEM\CurrentControlSet\Control\GraphicsDrivers";
    private const string PrefetchPath = @"SYSTEM\CurrentControlSet\Control\Session Manager\Memory Management\PrefetchParameters";
    private const string PushNotificationsPolicyPath = @"SOFTWARE\Policies\Microsoft\Windows\CurrentVersion\PushNotifications";
    private const string ServicesPath = @"SYSTEM\CurrentControlSet\Services\";

    private sealed record ServiceStartupBackup(int StartType, int? DelayedAutoStart, bool WasRunning);

    private static string ServiceBackupPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Aetheris",
        "optimization-service-backup.json");

    private readonly WriteCounter _writes = new();

    /// <summary>
    /// Obtém o estado de todas as otimizações disponíveis. A leitura que cruza uma gravação deste
    /// controlador é refeita, então o que volta nunca é de antes de uma gravação já terminada.
    /// </summary>
    public Task<IReadOnlyList<OptimizationToggleStatus>> GetAllOptimizationStatusAsync(CancellationToken cancellationToken = default) =>
        _writes.ReadAsync(() => Task.Run<IReadOnlyList<OptimizationToggleStatus>>(() =>
        {
            var statuses = new List<OptimizationToggleStatus>(OptionKeys.Count);
            foreach (var optionKey in OptionKeys)
            {
                cancellationToken.ThrowIfCancellationRequested();
                statuses.Add(GetStatusCore(optionKey, cancellationToken));
            }
            return statuses;
        }, cancellationToken));

    /// <summary>Obtém o estado atual de uma otimização.</summary>
    public Task<OptimizationToggleStatus> GetOptimizationStatus(string optionKey, CancellationToken cancellationToken = default) =>
        Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            return GetStatusCore(optionKey, cancellationToken);
        }, cancellationToken);

    /// <summary>Aplica ou restaura uma otimização.</summary>
    public Task<OptimizationToggleResult> ApplyOptimization(string optionKey, bool state, CancellationToken cancellationToken = default) =>
        Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            return _writes.Track(() => ApplyCore(optionKey, state, cancellationToken));
        }, cancellationToken);

    /// <summary>Obtém em JSON o estado de todas as otimizações.</summary>
    public Task<string> GetOptimizationStatusJsonAsync(CancellationToken cancellationToken = default) =>
        Task.Run(() =>
        {
            var statuses = new List<OptimizationToggleStatus>(OptionKeys.Count);
            foreach (var optionKey in OptionKeys)
            {
                cancellationToken.ThrowIfCancellationRequested();
                statuses.Add(GetStatusCore(optionKey, cancellationToken));
            }
            return JsonSerializer.Serialize(statuses);
        }, cancellationToken);

    private static OptimizationToggleStatus GetStatusCore(string optionKey, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            return optionKey switch
            {
                "MouseAcceleration" => Status(optionKey, RegistryService.ReadString(Registry.CurrentUser, MousePath, "MouseSpeed") == "0" && RegistryService.ReadString(Registry.CurrentUser, MousePath, "MouseThreshold1") == "0" && RegistryService.ReadString(Registry.CurrentUser, MousePath, "MouseThreshold2") == "0", true, "MouseSpeed/Thresholds lidos de HKCU."),
                "DriverUpdates" => Status(optionKey, RegistryService.ReadDword(Registry.LocalMachine, WindowsUpdatePolicyPath, "ExcludeWODriversInQualityUpdate") == 1, true, "ExcludeWODriversInQualityUpdate lido de HKLM; ausência usa atualização automática padrão."),
                "GlobalNotifications" => Status(optionKey, RegistryService.ReadDword(Registry.CurrentUser, PushNotificationsPolicyPath, "NoToastApplicationNotification") == 1, true, "Política NoToastApplicationNotification lida de HKCU."),
                "UwpBackground" => Status(optionKey, RegistryService.ReadDword(Registry.LocalMachine, BackgroundAppsPath, "GlobalUserDisabled") == 1, true, "GlobalUserDisabled lido de HKLM; ausência usa aplicativos em segundo plano padrão."),
                "MapsAutoUpdate" => ServiceStatus(optionKey, "mapsvc", "mapsvc", cancellationToken),
                "StoreAutoDownload" => Status(optionKey, RegistryService.ReadDword(Registry.LocalMachine, StorePolicyPath, "AutoDownload") == 2, true, "AutoDownload lido da política da Microsoft Store."),
                "FullscreenOptimizations" => Status(optionKey, RegistryService.ReadDword(Registry.CurrentUser, GameConfigStorePath, "GameDVR_FSEBehaviorMode") == 2 && RegistryService.ReadDword(Registry.CurrentUser, GameConfigStorePath, "DisabledDXMAXAptitudes") == 1, true, "GameDVR_FSEBehaviorMode e DisabledDXMAXAptitudes lidos de HKCU."),
                "GameBar" => Status(optionKey, RegistryService.ReadDword(Registry.CurrentUser, GameConfigStorePath, "GameDVR_Enabled") == 0 && RegistryService.ReadDword(Registry.CurrentUser, GameDvrPath, "AppCaptureEnabled") == 0 && RegistryService.ReadDword(Registry.LocalMachine, GameDvrPolicyPath, "AllowGameDVR") == 0, true, "AppCaptureEnabled, GameDVR_Enabled e AllowGameDVR lidos."),
                "WindowsSearch" => ServiceStatus(optionKey, "WSearch", "WSearch", cancellationToken),
                "SysMain" => ServiceStatus(optionKey, "SysMain", "SysMain + EnableSuperfetch", cancellationToken),
                "PrintSpooler" => ServiceStatus(optionKey, "Spooler", "Spooler", cancellationToken),
                "DiagnosticServices" => DiagnosticStatus(optionKey, cancellationToken),
                "WindowsUpdatePause" => ServiceStatus(optionKey, "wuauserv", "wuauserv", cancellationToken),
                "DeliveryOptimization" => ServiceStatus(optionKey, "DoSvc", "DoSvc", cancellationToken),
                "EdgeBackground" => Status(optionKey, RegistryService.ReadDword(Registry.LocalMachine, EdgePolicyPath, "StartupBoostEnabled") == 0 && RegistryService.ReadDword(Registry.LocalMachine, EdgePolicyPath, "BackgroundModeEnabled") == 0, true, "StartupBoostEnabled e BackgroundModeEnabled lidos de HKLM."),
                "Hags" => Status(optionKey, RegistryService.ReadDword(Registry.LocalMachine, GraphicsDriversPath, "HwSchMode") == 2, true, "HwSchMode lido de HKLM; ausência usa o padrão do Windows."),
                _ => new OptimizationToggleStatus(optionKey, false, false, "Opção não reconhecida.")
            };
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception exception)
        {
            System.Diagnostics.Trace.WriteLine($"[dlrow] Falha ao ler otimização {optionKey}: {exception}");
            return new OptimizationToggleStatus(optionKey, false, false, exception.Message);
        }
    }

    private static OptimizationToggleResult ApplyCore(string optionKey, bool state, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (state && optionKey is "SysMain" or "DiagnosticServices")
            return OptimizationToggleResult.From(optionKey, false, false, true,
                "Serviço protegido pelo Aetheris.",
                "O Aetheris não desativa o SysMain nem o DiagTrack. Nada foi alterado.");
        try
        {
            var before = GetStatusCore(optionKey, cancellationToken);
            if (!before.Available && RequiresExistingState(optionKey)) return OptimizationToggleResult.From(optionKey, false, before.Enabled, false, before.Detail, "Este ajuste não existe neste Windows ou neste hardware. Nada foi alterado.");
            if (before.Available && before.Enabled == state)
                return OptimizationToggleResult.From(optionKey, true, before.Enabled, true, before.Detail, "O Windows já estava neste estado.");
            if (NeedsAdministrator(optionKey)) ProcessRunner.EnsureAdministrator();

            var operation = optionKey switch
            {
                "MouseAcceleration" => ApplyMouseAcceleration(state, cancellationToken),
                "DriverUpdates" => WriteDwordResult(() => RegistryService.SetDword(Registry.LocalMachine, WindowsUpdatePolicyPath, "ExcludeWODriversInQualityUpdate", state ? 1 : 0), "atualização automática de drivers", "ExcludeWODriversInQualityUpdate", state ? 1 : 0, cancellationToken),
                "GlobalNotifications" => WriteDwordResult(() => RegistryService.SetDword(Registry.CurrentUser, PushNotificationsPolicyPath, "NoToastApplicationNotification", state ? 1 : 0), "notificações globais", "NoToastApplicationNotification", state ? 1 : 0, cancellationToken),
                "UwpBackground" => WriteDwordResult(() => RegistryService.SetDword(Registry.LocalMachine, BackgroundAppsPath, "GlobalUserDisabled", state ? 1 : 0), "apps UWP em segundo plano", "GlobalUserDisabled", state ? 1 : 0, cancellationToken),
                "MapsAutoUpdate" => SetServiceState("mapsvc", state, cancellationToken),
                "StoreAutoDownload" => WriteDwordResult(() => RegistryService.SetDword(Registry.LocalMachine, StorePolicyPath, "AutoDownload", state ? 2 : 0), "atualização automática da Store", "AutoDownload", state ? 2 : 0, cancellationToken),
                "FullscreenOptimizations" => ApplyFso(state, cancellationToken),
                "GameBar" => ApplyGameBar(state, cancellationToken),
                "WindowsSearch" => SetServiceState("WSearch", state, cancellationToken),
                "SysMain" => ApplySysMain(state, cancellationToken),
                "PrintSpooler" => SetServiceState("Spooler", state, cancellationToken),
                "DiagnosticServices" => ApplyDiagnostics(state, cancellationToken),
                "WindowsUpdatePause" => SetServiceState("wuauserv", state, cancellationToken),
                "DeliveryOptimization" => SetServiceState("DoSvc", state, cancellationToken),
                "EdgeBackground" => ApplyEdge(state, cancellationToken),
                "Hags" => WriteDwordResult(() => RegistryService.SetDword(Registry.LocalMachine, GraphicsDriversPath, "HwSchMode", state ? 2 : 1), "HAGS", "HwSchMode", state ? 2 : 1, cancellationToken),
                _ => OptimizationToggleResult.From(optionKey, false, false, false, "Opção não reconhecida.", "Opção não reconhecida.")
            };
            var after = GetStatusCore(optionKey, cancellationToken);
            var afterJson = JsonSerializer.Serialize(after);
            if (operation.Success && (!after.Available || after.Enabled != state))
            {
                // O que foi lido de volta segue em Status.Detail, para o registro; a frase é a da tela.
                var verificationMessage = !after.Available
                    ? "A gravação terminou, mas o estado não pôde ser lido de volta."
                    : "A gravação terminou, mas o Windows continua mostrando o estado anterior.";
                return operation with { Success = false, Status = after, Message = verificationMessage, Json = afterJson };
            }
            return operation with { Status = after, Json = afterJson };
        }
        catch (OperationCanceledException) { throw; }
        catch (UnauthorizedAccessException exception)
        {
            System.Diagnostics.Trace.WriteLine($"[dlrow] UAC recusou otimização {optionKey}: {exception}");
            return OptimizationToggleResult.From(optionKey, false, false, true, exception.Message, "Permissão de Administrador necessária.");
        }
        catch (Exception exception)
        {
            System.Diagnostics.Trace.WriteLine($"[dlrow] Falha ao aplicar otimização {optionKey}: {exception}");
            return OptimizationToggleResult.From(optionKey, false, false, true, exception.Message, exception.Message);
        }
    }

    /// <summary>
    /// Grava os três valores no perfil do usuário e os aplica na sessão aberta. O Windows guarda
    /// limite 1, limite 2 e aceleração; 6, 10 e 1 são o padrão dele, com a precisão aprimorada ligada.
    /// Sem a sessão, o Registro só vale a partir da próxima entrada no Windows, e a mensagem diz isso.
    /// </summary>
    private static OptimizationToggleResult ApplyMouseAcceleration(bool state, CancellationToken cancellationToken)
    {
        var values = state ? new[] { 0, 0, 0 } : new[] { 6, 10, 1 };
        cancellationToken.ThrowIfCancellationRequested();
        RegistryService.SetStringOrThrow(Registry.CurrentUser, MousePath, "MouseSpeed", values[2].ToString(CultureInfo.InvariantCulture));
        cancellationToken.ThrowIfCancellationRequested();
        RegistryService.SetStringOrThrow(Registry.CurrentUser, MousePath, "MouseThreshold1", values[0].ToString(CultureInfo.InvariantCulture));
        cancellationToken.ThrowIfCancellationRequested();
        RegistryService.SetStringOrThrow(Registry.CurrentUser, MousePath, "MouseThreshold2", values[1].ToString(CultureInfo.InvariantCulture));
        var done = state ? "Aceleração do mouse desativada" : "Aceleração do mouse restaurada";
        var session = ApplyMouseToSession(values);
        if (session is null)
            return OptimizationToggleResult.From("MouseAcceleration", true, state, true, "Registro gravado e valores aplicados na sessão aberta.", done + ".");
        System.Diagnostics.Trace.WriteLine($"[dlrow] Aceleração do mouse gravada só no Registro: {session}");
        return OptimizationToggleResult.From("MouseAcceleration", true, state, true, "Registro gravado; " + session, done + ".",
            "A aceleração do mouse muda depois que você sair e entrar de novo no Windows.");
    }

    /// <summary>Aplica os valores na sessão e confere a resposta do Windows. Devolve null quando valeu, ou o motivo.</summary>
    private static string? ApplyMouseToSession(int[] values)
    {
        if (!SystemParametersInfo(SpiSetMouse, 0, (int[])values.Clone(), SpifSendChange))
            return $"SPI_SETMOUSE recusado ({Marshal.GetLastWin32Error()}).";
        var current = new int[3];
        if (!SystemParametersInfo(SpiGetMouse, 0, current, 0))
            return $"SPI_GETMOUSE recusado ({Marshal.GetLastWin32Error()}).";
        return current.SequenceEqual(values) ? null : $"a sessão ficou com {string.Join(",", current)}.";
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SystemParametersInfo(uint action, uint param, int[] value, uint flags);

    private static OptimizationToggleResult ApplyFso(bool state, CancellationToken cancellationToken)
    {
        var originalFso = RegistryService.ReadDword(Registry.CurrentUser, GameConfigStorePath, "GameDVR_FSEBehaviorMode");
        cancellationToken.ThrowIfCancellationRequested();
        var first = WriteDwordResult(() => RegistryService.SetDword(Registry.CurrentUser, GameConfigStorePath, "GameDVR_FSEBehaviorMode", state ? 2 : 0), "FSO", "GameDVR_FSEBehaviorMode", state ? 2 : 0, cancellationToken);
        if (!first.Success) return first;
        cancellationToken.ThrowIfCancellationRequested();
        var second = WriteDwordResult(() => RegistryService.SetDword(Registry.CurrentUser, GameConfigStorePath, "DisabledDXMAXAptitudes", state ? 1 : 0), "DisabledDXMAXAptitudes", "DisabledDXMAXAptitudes", state ? 1 : 0, cancellationToken);
        if (!second.Success)
        {
            cancellationToken.ThrowIfCancellationRequested();
            RegistryService.RestoreDword(Registry.CurrentUser, GameConfigStorePath, "GameDVR_FSEBehaviorMode", originalFso);
            return second;
        }
        return second;
    }

    private static OptimizationToggleResult ApplyGameBar(bool state, CancellationToken cancellationToken)
    {
        var value = state ? 0 : 1;
        var originalGameDvr = RegistryService.ReadDword(Registry.CurrentUser, GameConfigStorePath, "GameDVR_Enabled");
        var originalCapture = RegistryService.ReadDword(Registry.CurrentUser, GameDvrPath, "AppCaptureEnabled");
        var originalPolicy = RegistryService.ReadDword(Registry.LocalMachine, GameDvrPolicyPath, "AllowGameDVR");
        cancellationToken.ThrowIfCancellationRequested();
        var first = WriteDwordResult(() => RegistryService.SetDword(Registry.CurrentUser, GameConfigStorePath, "GameDVR_Enabled", value), "GameDVR_Enabled", "GameDVR_Enabled", value, cancellationToken);
        if (!first.Success) return first;
        cancellationToken.ThrowIfCancellationRequested();
        var second = WriteDwordResult(() => RegistryService.SetDword(Registry.CurrentUser, GameDvrPath, "AppCaptureEnabled", value), "AppCaptureEnabled", "AppCaptureEnabled", value, cancellationToken);
        if (!second.Success)
        {
            cancellationToken.ThrowIfCancellationRequested();
            RegistryService.RestoreDword(Registry.CurrentUser, GameConfigStorePath, "GameDVR_Enabled", originalGameDvr);
            return second;
        }
        cancellationToken.ThrowIfCancellationRequested();
        var third = WriteDwordResult(() => RegistryService.SetDword(Registry.LocalMachine, GameDvrPolicyPath, "AllowGameDVR", value), "AllowGameDVR", "AllowGameDVR", value, cancellationToken);
        if (!third.Success)
        {
            cancellationToken.ThrowIfCancellationRequested();
            RegistryService.RestoreDword(Registry.CurrentUser, GameConfigStorePath, "GameDVR_Enabled", originalGameDvr);
            cancellationToken.ThrowIfCancellationRequested();
            RegistryService.RestoreDword(Registry.CurrentUser, GameDvrPath, "AppCaptureEnabled", originalCapture);
            cancellationToken.ThrowIfCancellationRequested();
            RegistryService.RestoreDword(Registry.LocalMachine, GameDvrPolicyPath, "AllowGameDVR", originalPolicy);
        }
        return third;
    }

    private static OptimizationToggleResult ApplySysMain(bool state, CancellationToken cancellationToken)
    {
        var originalPrefetch = RegistryService.ReadDword(Registry.LocalMachine, PrefetchPath, "EnableSuperfetch");
        var service = SetServiceState("SysMain", state, cancellationToken);
        if (!service.Success) return service;
        cancellationToken.ThrowIfCancellationRequested();
        var prefetch = WriteDwordResult(() => RegistryService.SetDword(Registry.LocalMachine, PrefetchPath, "EnableSuperfetch", state ? 0 : 3), "EnableSuperfetch", "EnableSuperfetch", state ? 0 : 3, cancellationToken);
        if (!prefetch.Success)
        {
            SetServiceState("SysMain", !state, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            RegistryService.RestoreDword(Registry.LocalMachine, PrefetchPath, "EnableSuperfetch", originalPrefetch);
        }
        return prefetch;
    }

    private static OptimizationToggleResult ApplyDiagnostics(bool state, CancellationToken cancellationToken)
    {
        var first = SetServiceState("DiagTrack", state, cancellationToken);
        if (!first.Success) return first;
        var second = SetServiceState("diagnosticshub.standardcollector.service", state, cancellationToken);
        if (!second.Success) SetServiceState("DiagTrack", !state, cancellationToken);
        return second;
    }

    private static OptimizationToggleResult ApplyEdge(bool state, CancellationToken cancellationToken)
    {
        var originalStartup = RegistryService.ReadDword(Registry.LocalMachine, EdgePolicyPath, "StartupBoostEnabled");
        var originalBackground = RegistryService.ReadDword(Registry.LocalMachine, EdgePolicyPath, "BackgroundModeEnabled");
        cancellationToken.ThrowIfCancellationRequested();
        var first = WriteDwordResult(() => RegistryService.SetDword(Registry.LocalMachine, EdgePolicyPath, "StartupBoostEnabled", state ? 0 : 1), "StartupBoostEnabled", "StartupBoostEnabled", state ? 0 : 1, cancellationToken);
        if (!first.Success) return first;
        cancellationToken.ThrowIfCancellationRequested();
        var second = WriteDwordResult(() => RegistryService.SetDword(Registry.LocalMachine, EdgePolicyPath, "BackgroundModeEnabled", state ? 0 : 1), "BackgroundModeEnabled", "BackgroundModeEnabled", state ? 0 : 1, cancellationToken);
        if (!second.Success)
        {
            cancellationToken.ThrowIfCancellationRequested();
            RegistryService.RestoreDword(Registry.LocalMachine, EdgePolicyPath, "StartupBoostEnabled", originalStartup);
            cancellationToken.ThrowIfCancellationRequested();
            RegistryService.RestoreDword(Registry.LocalMachine, EdgePolicyPath, "BackgroundModeEnabled", originalBackground);
        }
        return second;
    }

    private static OptimizationToggleResult SetServiceState(string serviceName, bool state, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (SystemSafeguard.IsProtectedService(serviceName))
            return OptimizationToggleResult.From(serviceName, false, false, true,
                $"Serviço {serviceName} protegido pelo sistema.",
                "Operação bloqueada: esse serviço é essencial para a estabilidade do Windows.");
        if (state && SystemSafeguard.IsNeverDisableService(serviceName))
            return OptimizationToggleResult.From(serviceName, false, false, true,
                $"Serviço {serviceName} protegido pelo Aetheris.",
                "Operação bloqueada: o Aetheris não desativa este serviço. Nenhuma alteração foi feita.");

        var servicePath = ServicesPath + serviceName;
        var startType = RegistryService.ReadDword(Registry.LocalMachine, servicePath, "Start");
        if (!startType.HasValue)
            return OptimizationToggleResult.From(serviceName, false, false, false,
                $"Serviço {serviceName} não encontrado.", "Serviço não encontrado; nenhuma alteração foi feita.");

        var runningBefore = QueryServiceRunning(serviceName);
        if (!runningBefore.HasValue)
            return OptimizationToggleResult.From(serviceName, false, false, false,
                $"Não foi possível determinar o estado de {serviceName}.", "Estado do serviço não confiável; nenhuma alteração foi feita.");

        var backups = ReadServiceBackups();
        if (state)
        {
            if (!backups.ContainsKey(serviceName))
            {
                backups[serviceName] = new ServiceStartupBackup(
                    startType.Value,
                    RegistryService.ReadDword(Registry.LocalMachine, servicePath, "DelayedAutoStart"),
                    runningBefore.Value);
                if (!SaveServiceBackups(backups))
                    return OptimizationToggleResult.From(serviceName, false, false, true,
                        "Backup do serviço não pôde ser salvo.", "Operação cancelada antes de alterar o serviço.");
            }

            var configured = RunServiceConfig(serviceName, "disabled", cancellationToken);
            if (!configured.Success) return configured;
            if (runningBefore.Value)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var stopped = ToServiceCommandResult(ProcessRunner.RunCommand("sc.exe", $"stop \"{serviceName}\"", elevated: false, timeoutMs: 5000));
                if (!stopped.Success && QueryServiceRunning(serviceName) != false) return stopped;
            }

            var verifiedStart = RegistryService.ReadDword(Registry.LocalMachine, servicePath, "Start");
            var verifiedRunning = QueryServiceRunning(serviceName);
            if (verifiedStart != 4 || verifiedRunning != false)
                return OptimizationToggleResult.From(serviceName, false, false, true,
                    $"Verificação pós-alteração falhou: Start={verifiedStart}; Running={verifiedRunning}.",
                    "Desativação não confirmada. O backup foi mantido para recuperação.");

            return OptimizationToggleResult.From(serviceName, true, true, true,
                "Start=Disabled e serviço parado foram verificados; backup original preservado.",
                $"Serviço {serviceName} desativado e verificado.");
        }

        if (!backups.TryGetValue(serviceName, out var backup))
            return OptimizationToggleResult.From(serviceName, false, false, true,
                "Não existe backup do modo original.",
                "Não é seguro adivinhar a configuração anterior. Nenhuma alteração foi feita; use o gerenciamento de serviços do Windows.");

        var restoreMode = backup.StartType switch
        {
            2 when backup.DelayedAutoStart == 1 => "delayed-auto",
            2 => "auto",
            3 => "demand",
            4 => "disabled",
            _ => null
        };
        if (restoreMode is null)
            return OptimizationToggleResult.From(serviceName, false, false, false,
                $"Modo de inicialização original não suportado: {backup.StartType}.",
                "Restauração interrompida para não adivinhar o modo original.");

        var restoredConfig = RunServiceConfig(serviceName, restoreMode, cancellationToken);
        if (!restoredConfig.Success) return restoredConfig;
        cancellationToken.ThrowIfCancellationRequested();
        var delayedRestore = RegistryService.RestoreDword(Registry.LocalMachine, servicePath, "DelayedAutoStart", backup.DelayedAutoStart);
        if (!delayedRestore.Success)
            return OptimizationToggleResult.From(serviceName, false, false, true, delayedRestore.Message,
                "O modo de inicialização foi alterado, mas o estado de inicialização atrasada não foi restaurado. Backup mantido.");

        var runningNow = QueryServiceRunning(serviceName);
        var shouldRun = backup.WasRunning && backup.StartType != 4;
        if (shouldRun && runningNow == false)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var started = ToServiceCommandResult(ProcessRunner.RunCommand("sc.exe", $"start \"{serviceName}\"", elevated: false, timeoutMs: 5000));
            if (!started.Success && QueryServiceRunning(serviceName) != true) return started;
        }
        else if (!shouldRun && runningNow == true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var stopped = ToServiceCommandResult(ProcessRunner.RunCommand("sc.exe", $"stop \"{serviceName}\"", elevated: false, timeoutMs: 5000));
            if (!stopped.Success && QueryServiceRunning(serviceName) != false) return stopped;
        }

        var finalStart = RegistryService.ReadDword(Registry.LocalMachine, servicePath, "Start");
        var finalDelayed = RegistryService.ReadDword(Registry.LocalMachine, servicePath, "DelayedAutoStart");
        var finalRunning = QueryServiceRunning(serviceName);
        var shouldRunFinal = backup.WasRunning && backup.StartType != 4;
        if (finalStart != backup.StartType || finalDelayed != backup.DelayedAutoStart || finalRunning != shouldRunFinal)
            return OptimizationToggleResult.From(serviceName, false, false, true,
                $"Restauração divergente: Start={finalStart}/{backup.StartType}; DelayedAutoStart={finalDelayed}/{backup.DelayedAutoStart}; Running={finalRunning}/{shouldRunFinal}.",
                "Restauração não confirmada integralmente. O backup foi mantido para nova tentativa.");

        backups.Remove(serviceName);
        if (!SaveServiceBackups(backups))
            return OptimizationToggleResult.From(serviceName, false, false, true,
                "Estado restaurado, mas o arquivo de backup antigo não pôde ser atualizado.",
                "O serviço foi restaurado; o backup antigo permaneceu salvo.");

        return OptimizationToggleResult.From(serviceName, true, false, true,
            $"Modo original ({restoreMode}) e estado de execução restaurados e verificados.",
            $"Serviço {serviceName} restaurado ao estado anterior.");
    }

    private static OptimizationToggleResult RunServiceConfig(string serviceName, string startMode, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var result = ToServiceCommandResult(ProcessRunner.RunCommand("sc.exe", $"config \"{serviceName}\" start= {startMode}", elevated: false, timeoutMs: 5000));
        return result.Success
            ? OptimizationToggleResult.From(serviceName, true, startMode.Equals("disabled", StringComparison.OrdinalIgnoreCase), true, result.Message, $"Configuração de inicialização de {serviceName} atualizada.")
            : result;
    }

    private static bool? QueryServiceRunning(string serviceName)
    {
        var result = ProcessRunner.RunCommand("sc.exe", $"query \"{serviceName}\"", elevated: false, timeoutMs: 5000);
        if (!result.Success) return null;
        if (result.Combined.Contains("RUNNING", StringComparison.OrdinalIgnoreCase)) return true;
        if (result.Combined.Contains("STOPPED", StringComparison.OrdinalIgnoreCase)) return false;
        return null;
    }

    private static Dictionary<string, ServiceStartupBackup> ReadServiceBackups()
    {
        try
        {
            if (!File.Exists(ServiceBackupPath)) return new(StringComparer.OrdinalIgnoreCase);
            var loaded = JsonSerializer.Deserialize<Dictionary<string, ServiceStartupBackup>>(File.ReadAllText(ServiceBackupPath));
            return loaded is null ? new(StringComparer.OrdinalIgnoreCase) : new(loaded, StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception exception)
        {
            System.Diagnostics.Trace.WriteLine($"[dlrow] Leitura de backups de serviços falhou: {exception.Message}");
            return new(StringComparer.OrdinalIgnoreCase);
        }
    }

    private static bool SaveServiceBackups(Dictionary<string, ServiceStartupBackup> backups)
    {
        try
        {
            var directory = Path.GetDirectoryName(ServiceBackupPath)!;
            Directory.CreateDirectory(directory);
            var temporary = ServiceBackupPath + ".tmp-" + Guid.NewGuid().ToString("N");
            File.WriteAllText(temporary, JsonSerializer.Serialize(backups, new JsonSerializerOptions { WriteIndented = true }));
            File.Move(temporary, ServiceBackupPath, overwrite: true);
            return true;
        }
        catch (Exception exception)
        {
            System.Diagnostics.Trace.WriteLine($"[dlrow] Gravação de backups de serviços falhou: {exception.Message}");
            return false;
        }
    }

    private static OptimizationToggleStatus ServiceStatus(string optionKey, string serviceName, string detail, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var start = RegistryService.ReadDword(Registry.LocalMachine, ServicesPath + serviceName, "Start");
        if (!start.HasValue) return new OptimizationToggleStatus(optionKey, false, false, $"Serviço {serviceName} não encontrado.");
        // A saída do sc.exe é lida pela mesma consulta que a gravação usa. Um serviço cuja execução
        // não foi lida (consulta falhou ou estado intermediário) não conta como desativado.
        var running = QueryServiceRunning(serviceName);
        var execution = running switch { true => "em execução", false => "parado", null => "execução não lida" };
        return new OptimizationToggleStatus(optionKey, start == 4 && running == false, true, $"{detail}: tipo de inicialização {start}, {execution}.");
    }

    private static OptimizationToggleStatus DiagnosticStatus(string optionKey, CancellationToken cancellationToken)
    {
        var first = ServiceStatus(optionKey, "DiagTrack", "DiagTrack", cancellationToken);
        var second = ServiceStatus(optionKey, "diagnosticshub.standardcollector.service", "DiagnosticHub", cancellationToken);
        return new OptimizationToggleStatus(optionKey, first.Available && second.Available && first.Enabled && second.Enabled, first.Available && second.Available, $"{first.Detail} {second.Detail}");
    }

    private static OptimizationToggleResult ToServiceCommandResult(ProcessRunResult result)
    {
        if (result.TimedOut)
            return OptimizationToggleResult.From("service", false, false, true, "sc.exe excedeu o tempo limite.", "O comando de serviço excedeu o tempo limite.");
        if (!result.Started)
            return OptimizationToggleResult.From("service", false, false, false, result.Failure ?? "sc.exe não iniciou.", "O Windows não iniciou sc.exe.");

        var message = result.Combined.Trim();
        return OptimizationToggleResult.From("service", result.Success, result.Success, true, message, result.Success ? "Serviço atualizado." : message);
    }

    private static OptimizationToggleResult WriteDwordResult(Func<RegistryWriteResult> write, string label, string valueName, int value, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var result = write();
        if (result.Success) return OptimizationToggleResult.From(label, true, value != 0, true, $"{valueName}={value}.", $"{label} atualizado.");
        return result.Message.StartsWith("Permissão negada", StringComparison.OrdinalIgnoreCase)
            ? OptimizationToggleResult.From(label, false, false, true, result.Message, "Permissão de Administrador necessária.")
            : OptimizationToggleResult.From(label, false, false, false, result.Message, result.Message);
    }

    private static OptimizationToggleStatus Status(string key, bool enabled, bool available, string detail) => new(key, enabled, available, detail);
    private static bool RequiresExistingState(string key) => key is not "GlobalNotifications" and not "MapsAutoUpdate" and not "WindowsSearch" and not "SysMain" and not "PrintSpooler" and not "DiagnosticServices" and not "WindowsUpdatePause" and not "DeliveryOptimization";
    private static bool NeedsAdministrator(string key) => key is "DriverUpdates" or "UwpBackground" or "MapsAutoUpdate" or "StoreAutoDownload" or "WindowsSearch" or "SysMain" or "PrintSpooler" or "DiagnosticServices" or "WindowsUpdatePause" or "DeliveryOptimization" or "EdgeBackground" or "Hags" or "GameBar";
}
