using System.Diagnostics;
using System.Globalization;
using System.Net.NetworkInformation;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace DlrowOptimizer;

public sealed record CustomizationOption(string Key, string Title, string Detail, bool IsSecurity, bool IsSupported);
/// <summary>
/// O estado de um ajuste lido do Windows. <paramref name="Value"/> só existe nos ajustes que são um
/// número e não um liga e desliga: hoje, o atraso dos menus em milissegundos.
/// </summary>
public sealed record CustomizationStatus(string Key, bool Enabled, bool Available, string Detail, int? Value = null);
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
    private const string DesktopPath = @"Control Panel\Desktop";
    private const string MenuDelayValue = "MenuShowDelay";

    /// <summary>O atraso que o Windows usa quando o valor não está no Registro.</summary>
    public const int DefaultMenuDelay = 400;

    // O título diz o que acontece ao ligar o interruptor; o detalhe, o que muda para quem usa o PC.
    // A chave de Registro ou o serviço lido aparece no estado devolvido por ReadCore.
    public static IReadOnlyList<CustomizationOption> PrivacyOptions { get; } = new CustomizationOption[]
    {
        new("WindowsTelemetry", "Desativar telemetria do Windows", "O Aetheris não para os serviços de telemetria. Se outro programa parou, desligue aqui para restaurar.", true, true),
        new("LocationTracking", "Negar acesso à localização", "Aplicativos e sites deixam de receber a posição deste PC.", false, true),
        new("AdvertisingId", "Desativar identificador de anúncios", "Aplicativos deixam de usar um identificador único para personalizar anúncios.", false, true),
        new("DiagnosticFeedback", "Desativar pedidos de feedback", "O Windows para de pedir avaliações e opiniões.", false, true)
    };

    public static IReadOnlyList<CustomizationOption> TweaksOptions { get; } = new CustomizationOption[]
    {
        new("MmcssGaming", "Priorizar jogos no agendador multimídia", "O Windows deixa de reservar CPU para tarefas de fundo e de limitar a rede enquanto há áudio ou vídeo tocando.", false, true),
        new("KernelMemoryPaging", "Manter o núcleo do Windows na RAM", "Drivers e o núcleo do sistema ficam sempre na memória, sem ir para o arquivo de paginação.", false, true),
        new("Win32PrioritySeparation", "Priorizar o programa em primeiro plano", "O jogo ou aplicativo em foco recebe mais tempo de CPU que os de fundo.", false, true),
        new("DynamicTick", "Desativar dynamic tick", "O relógio do sistema passa a bater em intervalo fixo. Só vale depois de reiniciar.", false, true)
    };

    public static IReadOnlyList<CustomizationOption> PersonalizationOptions { get; } = new CustomizationOption[]
    {
        new("VisualEffects", "Reduzir efeitos visuais", "Troca animações e sombras do Windows pelo modo de melhor desempenho.", false, true),
        new("Transparency", "Desativar transparência", "Barra de tarefas, menu Iniciar e janelas ficam com fundo sólido.", false, true),
        new("WebSearch", "Tirar resultados da web da pesquisa", "A pesquisa do menu Iniciar mostra só o que está neste PC.", false, true),
        new("RecommendedApps", "Tirar aplicativos sugeridos do menu Iniciar", "O Windows para de sugerir e de instalar aplicativos por conta própria.", false, true),
        new("NewsInterests", "Ocultar Notícias e interesses", "Remove o painel de notícias da barra de tarefas.", false, true),
        new("TaskbarIcons", "Mostrar todos os ícones da bandeja", "Nenhum ícone fica escondido atrás da seta da barra de tarefas.", false, true),
        new("FastStartup", "Inicialização rápida do Windows", "O Windows guarda parte da sessão ao desligar para ligar mais depressa. É o padrão do sistema.", false, true),
        new("RecentItems", "Mostrar itens recentes", "Arquivos e pastas usados há pouco aparecem no menu Iniciar e no Explorador.", false, true),
        new("ContextMenuDelay", "Atraso dos menus", "Tempo que um submenu leva para abrir depois que o ponteiro para sobre ele.", false, true),
        new("TaskView", "Mostrar o botão Visão de Tarefas", "Mantém o botão de áreas de trabalho na barra de tarefas.", false, true),
        new("Spotlight", "Desativar Windows Spotlight", "A tela de bloqueio para de trocar imagens e de mostrar dicas.", false, true),
    };

    private readonly WriteCounter _writes = new();

    /// <summary>
    /// Lê os estados das opções informadas sem bloquear a interface. A leitura que cruza uma
    /// gravação deste controlador é refeita, então o que volta nunca é de antes de uma gravação já
    /// terminada.
    /// </summary>
    public Task<IReadOnlyList<CustomizationStatus>> ReadAsync(IEnumerable<CustomizationOption> options, CancellationToken cancellationToken = default) =>
        _writes.ReadAsync(() => Task.Run<IReadOnlyList<CustomizationStatus>>(() => options.Select(ReadCore).ToList(), cancellationToken));

    /// <summary>Aplica ou restaura uma opção de personalização.</summary>
    public Task<CustomizationResult> ApplyAsync(string key, bool enabled, int? contextMenuDelay = null, CancellationToken cancellationToken = default) =>
        Task.Run(() => _writes.Track(() => ApplyCore(key, enabled, contextMenuDelay)), cancellationToken);

    private static CustomizationStatus ReadCore(CustomizationOption option)
    {
        try
        {
            return option.Key switch
            {
                "SecurityNotifications" => Status(option, RegistryService.ReadDword(Registry.CurrentUser, PushNotificationsPath, NoToastApplicationNotificationValue) == 1, true, "NoToastApplicationNotification lido de HKCU."),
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
                "RecentItems" => Status(option, RegistryService.ReadString(Registry.CurrentUser, ExplorerAdvancedPath, "Start_TrackDocs") != "0", true, "Start_TrackDocs lido de Explorer\\Advanced."),
                "ContextMenuDelay" => ReadMenuDelay(option),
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
        var option = PersonalizationOptions.Concat(PrivacyOptions).Concat(TweaksOptions).FirstOrDefault(item => item.Key.Equals(key, StringComparison.OrdinalIgnoreCase));
        if (option is null) return Result(key, false, false, false, "Opção desconhecida.");
        if (!option.IsSupported) return Result(key, false, false, false, "Este ajuste não está disponível neste Windows. Nada foi alterado.");
        if (key.Equals("WindowsTelemetry", StringComparison.OrdinalIgnoreCase) && enabled)
            return Result(key, false, false, true, "O Aetheris não para os serviços de telemetria do Windows. Nada foi alterado.");
        try
        {
            var before = ReadCore(option);
            if (before.Available && before.Enabled == enabled && key != "ContextMenuDelay")
                return new CustomizationResult(true, before, Confirmed(option, before.Enabled));

            if (key is ("WindowsTelemetry" or "MmcssGaming" or "KernelMemoryPaging" or "FastStartup" or "NagleAlgorithm" or "Win32PrioritySeparation" or "DynamicTick") && !IsAdministrator()) throw new UnauthorizedAccessException("O Aetheris não está aberto como administrador.");
            switch (key)
            {
                case "SecurityNotifications":
                    RegistryService.SetDwordOrThrow(Registry.CurrentUser, PushNotificationsPath, NoToastApplicationNotificationValue, enabled ? 1 : 0);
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
                case "RecentItems":
                case "RecentDocsTracking":
                    RegistryService.SetDwordOrThrow(Registry.CurrentUser, ExplorerAdvancedPath, "Start_TrackDocs", enabled ? 1 : 0);
                    break;
                case "ContextMenuDelay":
                    RegistryService.SetStringOrThrow(Registry.CurrentUser, DesktopPath, MenuDelayValue, Math.Max(0, contextMenuDelay ?? (enabled ? 0 : DefaultMenuDelay)).ToString(CultureInfo.InvariantCulture));
                    break;
                default:
                    return Result(key, false, false, false, "Nenhuma alteração foi feita.");
            }
            // Uma falha devolve só o motivo: quem mostra a frase já sabe de que linha ela fala.
            var status = ReadCore(option);
            if (!status.Available)
                return new CustomizationResult(false, status, "A gravação terminou, mas o estado não pôde ser lido de volta.");

            if (key.Equals("ContextMenuDelay", StringComparison.OrdinalIgnoreCase))
            {
                var expectedDelay = Math.Max(0, contextMenuDelay ?? (enabled ? 0 : DefaultMenuDelay)).ToString(CultureInfo.InvariantCulture);
                var actualDelay = RegistryService.ReadString(Registry.CurrentUser, DesktopPath, MenuDelayValue);
                return string.Equals(actualDelay, expectedDelay, StringComparison.Ordinal)
                    ? new CustomizationResult(true, status, $"{option.Title}: {expectedDelay} ms, confirmado pelo Windows.")
                    : new CustomizationResult(false, status, $"O valor pedido, {expectedDelay} ms, não ficou gravado. O Windows mostra {(actualDelay is null ? "nenhum valor" : actualDelay + " ms")}.");
            }

            return status.Enabled == enabled
                ? new CustomizationResult(true, status, Confirmed(option, status.Enabled))
                : new CustomizationResult(false, status, "A gravação terminou, mas o Windows continua mostrando o estado anterior.");
        }
        catch (UnauthorizedAccessException exception)
        {
            Trace.WriteLine($"[dlrow] UAC recusou personalização {key}: {exception}");
            // O estado que acompanha a falha é o lido do Windows, não um palpite: é ele que a tela mostra.
            return new CustomizationResult(false, ReadCore(option), "O Windows negou a permissão. " + exception.Message);
        }
        catch (Exception exception)
        {
            Trace.WriteLine($"[dlrow] Falha ao aplicar personalização {key}: {exception}");
            return new CustomizationResult(false, ReadCore(option), exception.Message);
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

    /// <summary>
    /// O atraso dos menus em vigor. Sem o valor no Registro vale o padrão do Windows; um valor que
    /// não é um número fica sem leitura, para a tela não afirmar um tempo que ninguém leu.
    /// </summary>
    private static CustomizationStatus ReadMenuDelay(CustomizationOption option)
    {
        var text = RegistryService.ReadString(Registry.CurrentUser, DesktopPath, MenuDelayValue);
        int? delay = text is null
            ? DefaultMenuDelay
            : int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed) ? parsed : null;
        return Status(option, delay == 0, true, "MenuShowDelay lido de HKCU.") with { Value = delay };
    }

    /// <summary>A frase de um ajuste que ficou como pedido, com a palavra de estado que a linha mostra na tela.</summary>
    private static string Confirmed(CustomizationOption option, bool enabled) =>
        $"{option.Title}: {(enabled ? "ativado" : "desativado")} e confirmado pelo Windows.";

    private static CustomizationResult Result(string key, bool success, bool enabled, bool available, string message) => new(success, new CustomizationStatus(key, enabled, available, message), message);

    /// <summary>Indica se o processo atual está elevado como Administrador.</summary>
    public static bool IsAdministrator() => ProcessRunner.IsAdministrator();
}
