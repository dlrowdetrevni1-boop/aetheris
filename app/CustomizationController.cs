using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace DlrowOptimizer;

public sealed record CustomizationOption(string Key, string Title, string Detail, bool IsSecurity, bool IsSupported);
public sealed record CustomizationStatus(string Key, bool Enabled, bool Available, string Detail);
public sealed record CustomizationResult(bool Success, CustomizationStatus Status, string Message);

/// <summary>Controla as opções de personalização expostas pela interface.</summary>
public sealed class CustomizationController
{
    private const string PushNotificationsPath = @"Software\Microsoft\Windows\CurrentVersion\PushNotifications";
    private const string NoToastApplicationNotificationValue = "NoToastApplicationNotification";
    private const string ServicesPath = @"SYSTEM\CurrentControlSet\Services\";
    private const string DiagTrackServiceName = "DiagTrack";
    private const string DmwappushserviceName = "dmwappushservice";
    private const string LocationConsentPath = @"Software\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\location";
    private const string AdvertisingInfoPath = @"Software\Microsoft\Windows\CurrentVersion\AdvertisingInfo";
    private const string SiufRulesPath = @"Software\Microsoft\Siuf\Rules";
    private const string ContentDeliveryManagerPath = @"Software\Microsoft\Windows\CurrentVersion\ContentDeliveryManager";
    private const string FeedsPath = @"Software\Microsoft\Windows\CurrentVersion\Feeds";
    private const string ExplorerAdvancedPath = @"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced";
    private const string KeyboardPath = @"Control Panel\Keyboard";
    private const string KeyboardDelayValue = "KeyboardDelay";
    private const string KeyboardSpeedValue = "KeyboardSpeed";
    private const string TcpipInterfacesPath = @"SYSTEM\CurrentControlSet\Services\Tcpip\Parameters\Interfaces";
    private const string TcpAckFrequencyValue = "TcpAckFrequency";
    private const string TcpNoDelayValue = "TCPNoDelay";
    private const string PriorityControlPath = @"SYSTEM\CurrentControlSet\Control\PriorityControl";

    public static IReadOnlyList<CustomizationOption> SecurityOptions { get; } = new CustomizationOption[]
    {
        new("Defender", "Desativar proteção em tempo real", "Permite alternar a proteção em tempo real do Microsoft Defender. Requer Administrador e confirmação; desativar reduz a proteção do sistema.", true, true),
        new("Firewall", "Desativar Firewall do Windows", "Permite alternar o Firewall nos perfis Domain, Private e Public. Requer Administrador e confirmação; desativar reduz a proteção de rede.", true, true),
    };

    public static IReadOnlyList<CustomizationOption> PrivacyOptions { get; } = new CustomizationOption[]
    {
        new("WindowsTelemetry", "Desativar Telemetria do Windows", "DiagTrack e dmwappushservice; ambos precisam existir para a ação ser aplicada.", true, true),
        new("LocationTracking", "Desativar rastreamento de localização", "ConsentStore\\location\\Value em HKCU; somente o valor existente é alterado.", false, true),
        new("AdvertisingId", "Desativar identificador de anúncios", "AdvertisingInfo\\Enabled em HKCU.", false, true),
        new("DiagnosticFeedback", "Desativar diagnóstico e feedback", "NumberOfSIUFInPeriod em HKCU; valor padrão é usado quando a regra não existe.", false, true)
    };

    public static IReadOnlyList<CustomizationOption> TweaksOptions { get; } = new CustomizationOption[]
    {
        new("MmcssGaming", "Agendador Multimídia MMCSS para Jogos", "NetworkThrottlingIndex=0xFFFFFFFF e SystemResponsiveness=0 em HKLM Multimedia SystemProfile.", false, true),
        new("KernelMemoryPaging", "Retenção de Kernel na RAM (DisablePagingExecutive)", "DisablePagingExecutive=1 em Session Manager Memory Management; elimina stutter de paginação.", false, true),
        new("Win32PrioritySeparation", "Prioridade de processamento para jogos", "Win32PrioritySeparation em HKLM\\SYSTEM\\CurrentControlSet\\Control\\PriorityControl.", false, true),
        new("DynamicTick", "Desativar Dynamic Tick", "Configuração BCD do carregador atual; exige reinicialização para produzir efeito completo.", false, true)
    };

    public static IReadOnlyList<CustomizationOption> PersonalizationOptions { get; } = new CustomizationOption[]
    {
        new("VisualEffects", "Reduzir efeitos visuais", "VisualFXSetting em HKCU; restauração usa o valor padrão existente.", false, true),
        new("Transparency", "Transparência do Windows", "EnableTransparency em HKCU\\Software\\Microsoft\\Windows\\CurrentVersion\\Themes\\Personalize.", false, true),
        new("WebSearch", "Resultados da internet na Pesquisa", "BingSearchEnabled quando a política já existe no Windows.", false, true),
        new("CustomerExperience", "Experiência do Cliente", "NumberOfSIUFInPeriod em HKCU; o estado é compartilhado com diagnóstico/feedback.", false, true),
        new("RecommendedApps", "Aplicativos recomendados no menu Iniciar", "ContentDeliveryManager: sugestões e instalações silenciosas já existentes.", false, true),
        new("NewsInterests", "Notícias e Interesses", "Feeds\\ShellFeedsTaskbarViewMode, quando exposto pela versão do Windows.", false, true),
        new("TaskbarIcons", "Mostrar todos os ícones na barra de tarefas", "EnableAutoTray em Explorer\\Advanced.", false, true),
        new("FastStartup", "Inicialização rápida do Windows", "HiberbootEnabled em HKLM; a alteração pode afetar desligamento híbrido.", false, true),
        new("RecentItems", "Exibir itens recentes e frequentemente usados", "Start_TrackDocs em Explorer\\Advanced.", false, true),
        new("ContextMenuDelay", "Atraso do menu de contexto", "MenuShowDelay em milissegundos; use o seletor de valor.", false, true),
        new("TaskView", "Mostrar Visão de Tarefas", "ShowTaskViewButton em Explorer\\Advanced.", false, true),
        new("Spotlight", "Spotlight", "ContentDeliveryManager: conteúdo rotativo quando os valores existem.", false, true),
    };

    /// <summary>Lê os estados das opções informadas sem bloquear a interface.</summary>
    public Task<IReadOnlyList<CustomizationStatus>> ReadAsync(IEnumerable<CustomizationOption> options, CancellationToken cancellationToken = default) =>
        Task.Run<IReadOnlyList<CustomizationStatus>>(() => options.Select(ReadCore).ToList(), cancellationToken);

    /// <summary>Aplica ou restaura uma opção de personalização.</summary>
    public Task<CustomizationResult> ApplyAsync(string key, bool enabled, int? contextMenuDelay = null, CancellationToken cancellationToken = default) =>
        Task.Run(() => ApplyCore(key, enabled, contextMenuDelay), cancellationToken);

    private static CustomizationStatus ReadCore(CustomizationOption option)
    {
        try
        {
            return option.Key switch
            {
                "SecurityNotifications" => Status(option, RegistryService.ReadDword(Registry.CurrentUser, PushNotificationsPath, NoToastApplicationNotificationValue) == 1, true, "NoToastApplicationNotification lido de HKCU."),
                "Defender" => ReadDefenderState(option),
                "Firewall" => ReadFirewallState(option),
                "WindowsTelemetry" => Status(option, ServiceDisabled(DiagTrackServiceName) && ServiceDisabled(DmwappushserviceName), ServiceExists(DiagTrackServiceName) && ServiceExists(DmwappushserviceName), "DiagTrack e dmwappushservice lidos do SCM."),
                "LocationTracking" => Status(option, string.Equals(RegistryService.ReadString(Registry.CurrentUser, LocationConsentPath, "Value"), "Deny", StringComparison.OrdinalIgnoreCase), true, "ConsentStore\\location\\Value lido de HKCU; ausência usa Allow como padrão do Windows."),
                "AdvertisingId" => Status(option, RegistryService.ReadDwordOrDefault(Registry.CurrentUser, AdvertisingInfoPath, "Enabled", 1) == 0, true, "AdvertisingInfo\\Enabled lido de HKCU."),
                "DiagnosticFeedback" => Status(option, RegistryService.ReadDwordOrDefault(Registry.CurrentUser, SiufRulesPath, "NumberOfSIUFInPeriod", 1) == 0, true, "NumberOfSIUFInPeriod lido de HKCU."),
                "RecommendedApps" => Status(option, RegistryService.ReadDwordOrDefault(Registry.CurrentUser, ContentDeliveryManagerPath, "SystemPaneSuggestionsEnabled", 1) == 0 && RegistryService.ReadDwordOrDefault(Registry.CurrentUser, ContentDeliveryManagerPath, "SilentInstalledAppsEnabled", 1) == 0, true, "Sugestões do ContentDeliveryManager lidas de HKCU; ausência usa o padrão ativo."),
                "NewsInterests" => Status(option, RegistryService.ReadDwordOrDefault(Registry.CurrentUser, FeedsPath, "ShellFeedsTaskbarViewMode", 0) == 2, true, "ShellFeedsTaskbarViewMode lido de HKCU; ausência usa o padrão ativo."),
                "TaskbarIcons" => Status(option, RegistryService.ReadDwordOrDefault(Registry.CurrentUser, ExplorerAdvancedPath, "EnableAutoTray", 1) == 0, true, "EnableAutoTray lido de Explorer\\Advanced; ausência usa o padrão do Windows."),
                "FastStartup" => Status(option, RegistryService.ReadDwordOrDefault(Registry.LocalMachine, @"SYSTEM\CurrentControlSet\Control\Session Manager\Power", "HiberbootEnabled", 1) == 1, true, "HiberbootEnabled lido de HKLM; ausência usa o padrão habilitado do Windows."),
                "TaskView" => Status(option, RegistryService.ReadDwordOrDefault(Registry.CurrentUser, ExplorerAdvancedPath, "ShowTaskViewButton", 1) == 1, true, "ShowTaskViewButton lido de Explorer\\Advanced; ausência usa o padrão ativo."),
                "Spotlight" => Status(option, RegistryService.ReadDwordOrDefault(Registry.CurrentUser, ContentDeliveryManagerPath, "RotatingLockScreenEnabled", 1) == 0 && RegistryService.ReadDwordOrDefault(Registry.CurrentUser, ContentDeliveryManagerPath, "SubscribedContent-338387Enabled", 1) == 0, true, "ContentDeliveryManager lido de HKCU; ausência usa o padrão ativo."),
                "MmcssGaming" => Status(option, RegistryService.ReadDword(Registry.LocalMachine, @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile", "SystemResponsiveness") == 0, true, "MMCSS SystemResponsiveness lido de HKLM."),
                "KernelMemoryPaging" => Status(option, RegistryService.ReadDword(Registry.LocalMachine, @"SYSTEM\CurrentControlSet\Control\Session Manager\Memory Management", "DisablePagingExecutive") == 1, true, "DisablePagingExecutive lido de HKLM."),
                "Win32PrioritySeparation" => Status(option, RegistryService.ReadDword(Registry.LocalMachine, PriorityControlPath, "Win32PrioritySeparation") == 38, RegistryService.ValueExists(Registry.LocalMachine, PriorityControlPath, "Win32PrioritySeparation"), "Win32PrioritySeparation lido de HKLM."),
                "DynamicTick" => ReadDynamicTick(option),
                "VisualEffects" => Status(option, RegistryService.ReadDword(Registry.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\Explorer\VisualEffects", "VisualFXSetting") == 2, true, "VisualFXSetting lido de HKCU."),
                "Transparency" => Status(option, RegistryService.ReadDword(Registry.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "EnableTransparency") == 0, true, "EnableTransparency lido de HKCU."),
                "WebSearch" => Status(option, RegistryService.ReadDwordOrDefault(Registry.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\Search", "BingSearchEnabled", 1) == 0, true, "BingSearchEnabled lido de HKCU; valor ausente usa o padrão do Windows."),
                "CustomerExperience" => Status(option, RegistryService.ReadDwordOrDefault(Registry.CurrentUser, SiufRulesPath, "NumberOfSIUFInPeriod", 1) == 0, true, "Regra SIUF lida de HKCU; valor ausente usa o padrão do Windows."),
                "RecentItems" => Status(option, RegistryService.ReadString(Registry.CurrentUser, ExplorerAdvancedPath, "Start_TrackDocs") != "0", true, "Start_TrackDocs lido de Explorer\\Advanced."),
                "ContextMenuDelay" => Status(option, RegistryService.ReadString(Registry.CurrentUser, @"Control Panel\Desktop", "MenuShowDelay") == "0", true, "MenuShowDelay lido de HKCU."),
                _ => new CustomizationStatus(option.Key, false, option.IsSupported, option.Detail + (option.IsSupported ? " Estado não exposto nesta edição." : " Não suportado com segurança."))
            };
        }
        catch (Exception exception)
        {
            Trace.WriteLine($"[dlrow] Falha ao ler personalização {option.Key}: {exception}");
            return new CustomizationStatus(option.Key, false, false, exception.Message);
        }
    }

    private static CustomizationResult ApplyCore(string key, bool enabled, int? contextMenuDelay)
    {
        var option = SecurityOptions.Concat(PersonalizationOptions).Concat(PrivacyOptions).Concat(TweaksOptions).FirstOrDefault(item => item.Key.Equals(key, StringComparison.OrdinalIgnoreCase));
        if (option is null) return Result(key, false, false, false, "Opção desconhecida.");
        if (!option.IsSupported) return Result(key, false, false, false, option.Detail + " Nenhuma alteração foi feita.");
        if (key.Equals("WindowsTelemetry", StringComparison.OrdinalIgnoreCase) && enabled)
            return Result(key, false, false, true, "Operação bloqueada: DiagTrack é preservado pela política de segurança do Dlrow. Nenhum serviço foi alterado.");
        try
        {
            var before = ReadCore(option);
            if (before.Available && before.Enabled == enabled && key != "ContextMenuDelay")
                return new CustomizationResult(true, before, $"{option.Title}: o Windows já está neste estado; nenhuma alteração redundante foi aplicada.");

            if (key is ("Defender" or "Firewall" or "WindowsTelemetry" or "MmcssGaming" or "KernelMemoryPaging" or "FastStartup" or "NagleAlgorithm" or "Win32PrioritySeparation" or "DynamicTick") && !IsAdministrator()) throw new UnauthorizedAccessException("Esta opção requer privilégios de Administrador.");
            switch (key)
            {
                case "SecurityNotifications":
                    RegistryService.SetDwordOrThrow(Registry.CurrentUser, PushNotificationsPath, NoToastApplicationNotificationValue, enabled ? 1 : 0);
                    break;
                case "Defender":
                    var defenderScript = $"Set-MpPreference -DisableRealtimeMonitoring:${(enabled ? "true" : "false")}";
                    EnsureCommandSucceeded(ProcessRunner.RunPowerShell(defenderScript, elevated: false, timeoutMs: 15000));
                    break;
                case "Firewall":
                    EnsureCommandSucceeded(ProcessRunner.RunCommand("netsh.exe", $"advfirewall set allprofiles state {(enabled ? "off" : "on")}", elevated: false, timeoutMs: 10000));
                    break;
                case "WindowsTelemetry":
                {
                    if (enabled) SystemSafeguard.EnsureServiceDisableAllowed(DiagTrackServiceName);
                    var diagTrackWasDisabled = ServiceDisabled(DiagTrackServiceName);
                    var pushServiceWasDisabled = ServiceDisabled(DmwappushserviceName);
                    SetService(DiagTrackServiceName, enabled);
                    try { SetService(DmwappushserviceName, enabled); }
                    catch { SetService(DiagTrackServiceName, diagTrackWasDisabled); SetService(DmwappushserviceName, pushServiceWasDisabled); throw; }
                    break;
                }
                case "LocationTracking":
                    RegistryService.SetStringOrThrow(Registry.CurrentUser, LocationConsentPath, "Value", enabled ? "Deny" : "Allow");
                    break;
                case "AdvertisingId":
                    RegistryService.SetDwordOrThrow(Registry.CurrentUser, AdvertisingInfoPath, "Enabled", enabled ? 0 : 1);
                    break;
                case "DiagnosticFeedback":
                    RegistryService.SetDwordOrThrow(Registry.CurrentUser, SiufRulesPath, "NumberOfSIUFInPeriod", enabled ? 0 : 1);
                    break;
                case "RecommendedApps":
                    ApplyRecommendedApps(enabled);
                    break;
                case "NewsInterests":
                    RegistryService.SetDwordOrThrow(Registry.CurrentUser, FeedsPath, "ShellFeedsTaskbarViewMode", enabled ? 2 : 0);
                    break;
                case "TaskbarIcons":
                    RegistryService.SetDwordOrThrow(Registry.CurrentUser, ExplorerAdvancedPath, "EnableAutoTray", enabled ? 0 : 1);
                    break;
                case "FastStartup":
                    RegistryService.SetDwordOrThrow(Registry.LocalMachine, @"SYSTEM\CurrentControlSet\Control\Session Manager\Power", "HiberbootEnabled", enabled ? 1 : 0);
                    break;
                case "TaskView":
                    RegistryService.SetDwordOrThrow(Registry.CurrentUser, ExplorerAdvancedPath, "ShowTaskViewButton", enabled ? 1 : 0);
                    break;
                case "Spotlight":
                    ApplySpotlight(enabled);
                    break;
                case "MmcssGaming":
                    RegistryService.SetDwordOrThrow(Registry.LocalMachine, @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile", "NetworkThrottlingIndex", enabled ? unchecked((int)0xFFFFFFFF) : 10);
                    RegistryService.SetDwordOrThrow(Registry.LocalMachine, @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile", "SystemResponsiveness", enabled ? 0 : 20);
                    break;
                case "KernelMemoryPaging":
                    RegistryService.SetDwordOrThrow(Registry.LocalMachine, @"SYSTEM\CurrentControlSet\Control\Session Manager\Memory Management", "DisablePagingExecutive", enabled ? 1 : 0);
                    break;
                case "Win32PrioritySeparation":
                    RegistryService.SetDwordOrThrow(Registry.LocalMachine, PriorityControlPath, "Win32PrioritySeparation", enabled ? 38 : 2);
                    break;
                case "DynamicTick":
                    SetDynamicTick(enabled);
                    break;
                case "VisualEffects":
                    RegistryService.SetDwordOrThrow(Registry.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\Explorer\VisualEffects", "VisualFXSetting", enabled ? 2 : 0);
                    break;
                case "Transparency":
                    RegistryService.SetDwordOrThrow(Registry.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "EnableTransparency", enabled ? 0 : 1);
                    break;
                case "WebSearch":
                    RegistryService.SetDwordOrThrow(Registry.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\Search", "BingSearchEnabled", enabled ? 0 : 1);
                    break;
                case "CustomerExperience":
                    RegistryService.SetDwordOrThrow(Registry.CurrentUser, SiufRulesPath, "NumberOfSIUFInPeriod", enabled ? 0 : 1);
                    break;
                case "RecentItems":
                case "RecentDocsTracking":
                    RegistryService.SetDwordOrThrow(Registry.CurrentUser, ExplorerAdvancedPath, "Start_TrackDocs", enabled ? 1 : 0);
                    break;
                case "ContextMenuDelay":
                    RegistryService.SetStringOrThrow(Registry.CurrentUser, @"Control Panel\Desktop", "MenuShowDelay", Math.Max(0, contextMenuDelay ?? (enabled ? 0 : 400)).ToString());
                    break;
                default:
                    return Result(key, false, false, false, "Nenhuma alteração foi feita.");
            }
            var status = ReadCore(option);
            if (!status.Available)
                return new CustomizationResult(false, status, $"{option.Title}: a chamada terminou, mas o estado final não pôde ser confirmado.");

            if (key.Equals("ContextMenuDelay", StringComparison.OrdinalIgnoreCase))
            {
                var expectedDelay = Math.Max(0, contextMenuDelay ?? (enabled ? 0 : 400)).ToString();
                var actualDelay = RegistryService.ReadString(Registry.CurrentUser, @"Control Panel\Desktop", "MenuShowDelay");
                if (!string.Equals(actualDelay, expectedDelay, StringComparison.Ordinal))
                    return new CustomizationResult(false, status, $"{option.Title}: valor solicitado ({expectedDelay}) não foi confirmado; valor lido: {actualDelay ?? "ausente"}.");
            }
            else if (status.Enabled != enabled)
            {
                return new CustomizationResult(false, status, $"{option.Title}: estado final divergente. Solicitado={enabled}; lido={status.Enabled}. {status.Detail}");
            }

            return new CustomizationResult(true, status, $"{option.Title}: alteração verificada no estado atual do Windows.");
        }
        catch (UnauthorizedAccessException exception)
        {
            Trace.WriteLine($"[dlrow] UAC recusou personalização {key}: {exception}");
            return Result(key, false, false, true, "Permissão insuficiente: " + exception.Message);
        }
        catch (Exception exception)
        {
            Trace.WriteLine($"[dlrow] Falha ao aplicar personalização {key}: {exception}");
            return Result(key, false, false, true, exception.Message);
        }
    }

    private static void ApplyRecommendedApps(bool enabled)
    {
        var suggestionsBefore = RegistryService.ReadDword(Registry.CurrentUser, ContentDeliveryManagerPath, "SystemPaneSuggestionsEnabled");
        var silentAppsBefore = RegistryService.ReadDword(Registry.CurrentUser, ContentDeliveryManagerPath, "SilentInstalledAppsEnabled");
        try
        {
            RegistryService.SetDwordOrThrow(Registry.CurrentUser, ContentDeliveryManagerPath, "SystemPaneSuggestionsEnabled", enabled ? 0 : 1);
            RegistryService.SetDwordOrThrow(Registry.CurrentUser, ContentDeliveryManagerPath, "SilentInstalledAppsEnabled", enabled ? 0 : 1);
        }
        catch
        {
            RegistryService.RestoreDword(Registry.CurrentUser, ContentDeliveryManagerPath, "SystemPaneSuggestionsEnabled", suggestionsBefore);
            RegistryService.RestoreDword(Registry.CurrentUser, ContentDeliveryManagerPath, "SilentInstalledAppsEnabled", silentAppsBefore);
            throw;
        }
    }

    private static void ApplySpotlight(bool enabled)
    {
        var rotatingBefore = RegistryService.ReadDword(Registry.CurrentUser, ContentDeliveryManagerPath, "RotatingLockScreenEnabled");
        var subscribedBefore = RegistryService.ReadDword(Registry.CurrentUser, ContentDeliveryManagerPath, "SubscribedContent-338387Enabled");
        try
        {
            RegistryService.SetDwordOrThrow(Registry.CurrentUser, ContentDeliveryManagerPath, "RotatingLockScreenEnabled", enabled ? 0 : 1);
            RegistryService.SetDwordOrThrow(Registry.CurrentUser, ContentDeliveryManagerPath, "SubscribedContent-338387Enabled", enabled ? 0 : 1);
        }
        catch
        {
            RegistryService.RestoreDword(Registry.CurrentUser, ContentDeliveryManagerPath, "RotatingLockScreenEnabled", rotatingBefore);
            RegistryService.RestoreDword(Registry.CurrentUser, ContentDeliveryManagerPath, "SubscribedContent-338387Enabled", subscribedBefore);
            throw;
        }
    }

    private static void ApplyKeyboardResponse(bool enabled)
    {
        var keyboardDelayBefore = RegistryService.ReadString(Registry.CurrentUser, KeyboardPath, KeyboardDelayValue);
        var keyboardSpeedBefore = RegistryService.ReadString(Registry.CurrentUser, KeyboardPath, KeyboardSpeedValue);
        try
        {
            RegistryService.SetStringOrThrow(Registry.CurrentUser, KeyboardPath, KeyboardDelayValue, enabled ? "0" : "1");
            RegistryService.SetStringOrThrow(Registry.CurrentUser, KeyboardPath, KeyboardSpeedValue, "31");
        }
        catch
        {
            if (!string.IsNullOrEmpty(keyboardDelayBefore)) RegistryService.SetStringOrThrow(Registry.CurrentUser, KeyboardPath, KeyboardDelayValue, keyboardDelayBefore);
            if (!string.IsNullOrEmpty(keyboardSpeedBefore)) RegistryService.SetStringOrThrow(Registry.CurrentUser, KeyboardPath, KeyboardSpeedValue, keyboardSpeedBefore);
            throw;
        }
    }

    private static CustomizationStatus ReadDefenderState(CustomizationOption option)
    {
        var command = ProcessRunner.RunCommand("powershell.exe", "-NoProfile -NonInteractive -Command \"(Get-MpComputerStatus).RealTimeProtectionEnabled\"", elevated: false, timeoutMs: 10000);
        if (!command.Success) return Status(option, false, false, "O estado do Microsoft Defender não pôde ser consultado: " + command.Error);
        var value = command.Output.Trim();
        if (value.Equals("True", StringComparison.OrdinalIgnoreCase)) return Status(option, false, true, "Proteção em tempo real está ativa.");
        if (value.Equals("False", StringComparison.OrdinalIgnoreCase)) return Status(option, true, true, "Proteção em tempo real está desativada.");
        return Status(option, false, false, "O Windows não retornou um estado confiável do Microsoft Defender.");
    }

    private static CustomizationStatus ReadFirewallState(CustomizationOption option)
    {
        var command = ProcessRunner.RunCommand("netsh.exe", "advfirewall show allprofiles state", elevated: false, timeoutMs: 10000);
        if (!command.Success) return Status(option, false, false, "O estado do Firewall não pôde ser consultado: " + command.Error);
        var lines = command.Output.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
        var states = lines.Where(line => line.Contains("State", StringComparison.OrdinalIgnoreCase) || line.Contains("Estado", StringComparison.OrdinalIgnoreCase)).Select(line => line.Trim()).ToArray();
        // netsh respeita o idioma do Windows: "Ligado/Desligado" em pt-BR,
        // "Ativado/Desativado" em algumas traduções e "ON/OFF" em inglês.
        var hasOff = states.Any(line => Regex.IsMatch(line, @"\b(?:OFF|DESATIVADO|DESLIGADO|DISABLED)\s*$", RegexOptions.IgnoreCase));
        var hasOn = states.Any(line => Regex.IsMatch(line, @"\b(?:ON|ATIVADO|LIGADO|ENABLED)\s*$", RegexOptions.IgnoreCase));
        if (hasOff && !hasOn) return Status(option, true, true, "Firewall desativado em todos os perfis.");
        if (hasOn) return Status(option, false, true, "Firewall ativo em pelo menos um perfil.");
        return Status(option, false, false, "O Windows não retornou um estado confiável dos perfis do Firewall.");
    }

    private static CustomizationStatus Status(CustomizationOption option, bool enabled, bool available, string detail) => new(option.Key, enabled, available, detail);
    private static bool ServiceExists(string name) => RegistryService.KeyExists(Registry.LocalMachine, ServicesPath + name);

    private static IReadOnlyList<string> GetValidInterfaceSubKeys()
    {
        try
        {
            var installedIds = new HashSet<string>(NetworkInterface.GetAllNetworkInterfaces().Select(item => item.Id.Trim('{', '}')), StringComparer.OrdinalIgnoreCase);
            return RegistryService.EnumerateSubKeyNames(Registry.LocalMachine, TcpipInterfacesPath)
                .Where(name => Guid.TryParse(name.Trim('{', '}'), out _) && (installedIds.Count == 0 || installedIds.Contains(name.Trim('{', '}'))))
                .ToArray();
        }
        catch { return Array.Empty<string>(); }
    }

    private static bool ReadNagleState()
    {
        try
        {
            var interfaces = GetValidInterfaceSubKeys();
            return interfaces.Count > 0 && interfaces.All(name =>
                RegistryService.ReadDword(Registry.LocalMachine, $"{TcpipInterfacesPath}\\{name}", TcpAckFrequencyValue) == 1 &&
                RegistryService.ReadDword(Registry.LocalMachine, $"{TcpipInterfacesPath}\\{name}", TcpNoDelayValue) == 1);
        }
        catch { return false; }
    }

    private static void ApplyNagleValues(bool enabled)
    {
        var interfaces = GetValidInterfaceSubKeys();
        if (interfaces.Count == 0) throw new InvalidOperationException("Nenhuma interface TCP/IP válida foi encontrada.");
        var backups = new List<(string Name, int? AckFrequency, int? NoDelay)>();
        try
        {
            var updated = 0;
            foreach (var name in interfaces)
            {
                var path = $"{TcpipInterfacesPath}\\{name}";
                if (!RegistryService.KeyExists(Registry.LocalMachine, path)) continue;
                backups.Add((name, RegistryService.ReadDword(Registry.LocalMachine, path, TcpAckFrequencyValue), RegistryService.ReadDword(Registry.LocalMachine, path, TcpNoDelayValue)));
                if (enabled)
                {
                    RegistryService.SetDwordOrThrow(Registry.LocalMachine, path, TcpAckFrequencyValue, 1);
                    RegistryService.SetDwordOrThrow(Registry.LocalMachine, path, TcpNoDelayValue, 1);
                }
                else
                {
                    RegistryService.DeleteValueOrThrow(Registry.LocalMachine, path, TcpAckFrequencyValue);
                    RegistryService.DeleteValueOrThrow(Registry.LocalMachine, path, TcpNoDelayValue);
                }
                updated++;
            }
            if (updated == 0) throw new InvalidOperationException("Nenhuma interface TCP/IP pôde ser atualizada.");
        }
        catch
        {
            foreach (var backup in backups)
            {
                var path = $"{TcpipInterfacesPath}\\{backup.Name}";
                RegistryService.RestoreDword(Registry.LocalMachine, path, TcpAckFrequencyValue, backup.AckFrequency);
                RegistryService.RestoreDword(Registry.LocalMachine, path, TcpNoDelayValue, backup.NoDelay);
            }
            throw;
        }
    }

    private static CustomizationStatus ReadDynamicTick(CustomizationOption option)
    {
        // Correção: ProcessRunner evita a espera síncrona dos pipes e encerra o processo no timeout.
        var command = ProcessRunner.RunCommand("bcdedit.exe", "/enum {current}", elevated: false, timeoutMs: 5000);
        if (!command.Success) return Status(option, false, false, "O BCD não pôde ser consultado: " + command.Error);
        var match = Regex.Match(command.Output, @"disabledynamictick\s+(Yes|No)", RegexOptions.IgnoreCase);
        return Status(option, match.Success && match.Groups[1].Value.Equals("Yes", StringComparison.OrdinalIgnoreCase), true, match.Success ? "disabledynamictick lido do BCD; reinicialização pode ser necessária." : "A entrada não está definida; o padrão do Windows está ativo.");
    }

    private static void SetDynamicTick(bool disabled)
    {
        // Correção: a string de argumentos preserva {current} e usa o timeout efetivo do ProcessRunner.
        var command = ProcessRunner.RunCommand("bcdedit.exe", $"/set {{current}} disabledynamictick {(disabled ? "yes" : "no")}", elevated: false, timeoutMs: 5000);
        EnsureCommandSucceeded(command);
    }

    private static bool ServiceDisabled(string name) => RegistryService.ReadDword(Registry.LocalMachine, ServicesPath + name, "Start") == 4;

    private static void SetService(string name, bool disabled)
    {
        if (!ServiceExists(name)) throw new InvalidOperationException($"Serviço {name} não encontrado.");
        var start = disabled ? "disabled" : "demand";
        // Correção: ProcessRunner substitui ReadToEnd antes do timeout e mata a árvore no limite.
        EnsureCommandSucceeded(ProcessRunner.RunCommand("sc.exe", $"config \"{name}\" start= {start}", elevated: false, timeoutMs: 5000));
        EnsureCommandSucceeded(ProcessRunner.RunCommand("sc.exe", disabled ? $"stop \"{name}\"" : $"start \"{name}\"", elevated: false, timeoutMs: 5000));
    }

    private static void EnsureCommandSucceeded(ProcessRunResult result)
    {
        if (result.Success) return;
        throw new InvalidOperationException(string.IsNullOrWhiteSpace(result.Error) ? result.Output.Trim() : result.Error.Trim());
    }

    private static CustomizationResult Result(string key, bool success, bool enabled, bool available, string message) => new(success, new CustomizationStatus(key, enabled, available, message), message);

    /// <summary>Indica se o processo atual está elevado como Administrador.</summary>
    public static bool IsAdministrator() => ProcessRunner.IsAdministrator();
}
