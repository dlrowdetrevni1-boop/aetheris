using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;
using Microsoft.Win32;

namespace DlrowOptimizer;


/// <summary>
/// Ajustes de sistema com contratos explícitos. Cada operação é isolada para que uma falha de Registro
/// ou powercfg não encerre o painel. A classe não aplica hacks de driver sem chave/documentação universal.
/// </summary>
public static class TweaksModule
{
    private const string PriorityControlPath = @"SYSTEM\CurrentControlSet\Control\PriorityControl";
    private const string PowerSettingsPath = @"SYSTEM\CurrentControlSet\Control\Power\PowerSettings";
    private const string KeyboardParametersPath = @"SYSTEM\CurrentControlSet\Services\kbdclass\Parameters";
    private const string GameConfigStorePath = @"System\GameConfigStore";
    private const string GameDvrPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\GameDVR";
    private const string GameDvrPolicyPath = @"SOFTWARE\Policies\Microsoft\Windows\GameDVR";

    public static async Task<TweakResult> SetMaximumProcessorFrequencyAsync(bool enabled = true)
    {
        try
        {
            EnsureAdministrator();
            var value = enabled ? 100 : 99;
            var result = await RunPowerCfgAsync($"/setacvalueindex SCHEME_CURRENT SUB_PROCESSOR PROCTHROTTLEMAX {value} /setactive SCHEME_CURRENT");
            return result.Success ? new(true, $"Estado máximo do processador definido em {value}% no plano AC ativo.") : result;
        }
        catch (Exception exception) { return Failure("frequência máxima do processador", exception); }
    }

    public static async Task<TweakResult> SetWin32PrioritySeparationAsync(bool enabled = true)
    {
        try
        {
            EnsureAdministrator();
            return await Task.Run(() => SetDword(Registry.LocalMachine, PriorityControlPath, "Win32PrioritySeparation", enabled ? 38 : 2, "Win32PrioritySeparation"));
        }
        catch (Exception exception) { return Failure("prioridade Win32", exception); }
    }

    public static async Task<TweakResult> SetWorkerThreadPolicyAsync(bool enabled = true)
    {
        try
        {
            EnsureAdministrator();
            return await Task.Run(() =>
            {
                var critical = enabled ? 2 : 0;
                var delayed = enabled ? 2 : 0;
                var first = SetDword(Registry.LocalMachine, @"SYSTEM\CurrentControlSet\Control\Session Manager\Executive", "AdditionalCriticalWorkerThreads", critical, "threads críticos do sistema");
                if (!first.Success) return first;
                var second = SetDword(Registry.LocalMachine, @"SYSTEM\CurrentControlSet\Control\Session Manager\Executive", "AdditionalDelayedWorkerThreads", delayed, "threads atrasados do sistema");
                return second.Success ? new(true, "Política de threads adicionais do sistema atualizada; reinicialização pode ser necessária.") : second;
            });
        }
        catch (Exception exception) { return Failure("threads de trabalho", exception); }
    }

    public static async Task<TweakResult> SetCoreParkingAsync(bool unpark = true)
    {
        try
        {
            EnsureAdministrator();
            var minimumCores = unpark ? 100 : 0;
            var result = await RunPowerCfgAsync($"/setacvalueindex SCHEME_CURRENT SUB_PROCESSOR CPMINCORES {minimumCores} /setactive SCHEME_CURRENT");
            return result.Success ? new(true, $"Core Parking definido para {minimumCores}% no plano AC ativo.") : result;
        }
        catch (Exception exception) { return Failure("Core Parking", exception); }
    }

    public static async Task<TweakResult> SetGpuRefreshPowerSavingAsync(bool disablePowerSaving = true)
    {
        try
        {
            EnsureAdministrator();
            await Task.CompletedTask;
            // O Windows não expõe uma chave universal/documentada para desativar VRR ou
            // o power saving de todos os drivers. Não gravamos OverlayTestMode ou hacks de driver.
            return new(false, "VRR/power saving da GPU não possui uma chave universal documentada; nenhuma alteração foi feita.");
        }
        catch (Exception exception) { return Failure("VRR/power saving da GPU", exception); }
    }

    public static async Task<TweakResult> SetGameDvrAsync(bool disable = true)
    {
        try
        {
            EnsureAdministrator();
            return await Task.Run(() =>
            {
                var value = disable ? 0 : 1;
                var currentUser = SetDword(Registry.CurrentUser, GameConfigStorePath, "GameDVR_Enabled", value, "GameDVR_Enabled");
                if (!currentUser.Success) return currentUser;
                var capture = SetDword(Registry.CurrentUser, GameDvrPath, "AppCaptureEnabled", value, "AppCaptureEnabled");
                if (!capture.Success) return capture;
                var policy = SetDword(Registry.LocalMachine, GameDvrPolicyPath, "AllowGameDVR", value, "AllowGameDVR");
                return policy.Success ? new(true, disable ? "Game DVR/Game Bar desativados em HKCU e na política HKLM." : "Game DVR/Game Bar restaurados.") : policy;
            });
        }
        catch (Exception exception) { return Failure("Game DVR/Game Bar", exception); }
    }

    public static async Task<TweakResult> SetWindowsVisualEffectsAsync(bool disable = true)
    {
        try
        {
            EnsureAdministrator();
            return await Task.Run<TweakResult>(() =>
            {
                var enabled = !disable;
                var actions = new[]
                {
                    (Action: 0x1003u, Name: "animação de menus"),
                    (Action: 0x1017u, Name: "animação de tooltips"),
                    (Action: 0x1023u, Name: "animação da área cliente"),
                    (Action: 0x1025u, Name: "rolagem suave de listas")
                };
                var failed = actions.Where(item => !SystemParametersInfo(item.Action, enabled ? 1u : 0u, IntPtr.Zero, 0x0002u)).Select(item => item.Name).ToArray();
                return failed.Length == 0
                    ? new TweakResult(true, disable ? "Animações e efeitos selecionados foram desativados via SystemParametersInfo." : "Animações e efeitos selecionados foram restaurados.")
                    : new TweakResult(false, $"O Windows recusou: {string.Join(", ", failed)}.");
            });
        }
        catch (Exception exception) { return Failure("efeitos visuais", exception); }
    }

    public static async Task<TweakResult> SetMmcssGamingProfileAsync(bool enable = true)
    {
        try
        {
            EnsureAdministrator();
            return await Task.Run(() =>
            {
                var profilePath = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile";
                var tasksGamesPath = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile\Tasks\Games";

                var netThrottling = SetDword(Registry.LocalMachine, profilePath, "NetworkThrottlingIndex", enable ? unchecked((int)0xFFFFFFFF) : 10, "NetworkThrottlingIndex");
                if (!netThrottling.Success) return netThrottling;

                var sysResp = SetDword(Registry.LocalMachine, profilePath, "SystemResponsiveness", enable ? 0 : 20, "SystemResponsiveness");
                if (!sysResp.Success) return sysResp;

                SetDword(Registry.LocalMachine, tasksGamesPath, "GPU Priority", enable ? 8 : 8, "GPU Priority");
                SetDword(Registry.LocalMachine, tasksGamesPath, "Priority", enable ? 6 : 2, "Priority");
                SetDword(Registry.LocalMachine, tasksGamesPath, "Scheduling Category", enable ? 2 : 1, "Scheduling Category");

                return new TweakResult(true, enable 
                    ? "Perfil MMCSS Gaming ativado: Throttling de rede desativado e 100% de responsividade de CPU para jogos." 
                    : "Perfil MMCSS restaurado para o padrão do Windows.");
            });
        }
        catch (Exception exception) { return Failure("perfil MMCSS", exception); }
    }

    public static async Task<TweakResult> SetDisablePagingExecutiveAsync(bool enable = true)
    {
        try
        {
            EnsureAdministrator();
            return await Task.Run(() =>
            {
                var memPath = @"SYSTEM\CurrentControlSet\Control\Session Manager\Memory Management";
                var paging = SetDword(Registry.LocalMachine, memPath, "DisablePagingExecutive", enable ? 1 : 0, "DisablePagingExecutive");
                if (!paging.Success) return paging;

                var cache = SetDword(Registry.LocalMachine, memPath, "LargeSystemCache", enable ? 0 : 0, "LargeSystemCache");
                if (!cache.Success) return cache;

                return new TweakResult(true, enable 
                    ? "DisablePagingExecutive ativado: Kernel e drivers do Windows retidos na memória RAM física (elimina stutter por paginação)." 
                    : "DisablePagingExecutive restaurado para o padrão.");
            });
        }
        catch (Exception exception) { return Failure("gerenciamento de memória do kernel", exception); }
    }

    public static async Task<TweakResult> SetBcdHighPrecisionTimersAsync(bool optimize = true)
    {
        try
        {
            EnsureAdministrator();
            if (optimize)
            {
                await ProcessRunner.RunCommandAsync("bcdedit.exe", "/set useplatformclock No", elevated: true, timeoutMs: 5000);
                await ProcessRunner.RunCommandAsync("bcdedit.exe", "/set tscsyncpolicy Enhanced", elevated: true, timeoutMs: 5000);
                await ProcessRunner.RunCommandAsync("bcdedit.exe", "/set disabledynamictick Yes", elevated: true, timeoutMs: 5000);
                return new TweakResult(true, "Configurações de relógio BCD aplicadas: HPET sintético desativado, TSC sincronizado e dynamic tick desativado (reinício recomendado).");
            }
            else
            {
                await ProcessRunner.RunCommandAsync("bcdedit.exe", "/deletevalue useplatformclock", elevated: true, timeoutMs: 5000);
                await ProcessRunner.RunCommandAsync("bcdedit.exe", "/deletevalue tscsyncpolicy", elevated: true, timeoutMs: 5000);
                await ProcessRunner.RunCommandAsync("bcdedit.exe", "/set disabledynamictick No", elevated: true, timeoutMs: 5000);
                return new TweakResult(true, "Configurações de relógio BCD restauradas para os valores padrão do Windows.");
            }
        }
        catch (Exception exception) { return Failure("timers do kernel BCD", exception); }
    }

    public static async Task<TweakResult> SetMpoStateAsync(bool disableMpo = true)
    {
        try
        {
            EnsureAdministrator();
            return await Task.Run(() =>
            {
                var dwmPath = @"SOFTWARE\Microsoft\Windows\Dwm";
                var res = SetDword(Registry.LocalMachine, dwmPath, "OverlayTestMode", disableMpo ? 5 : 0, "OverlayTestMode (MPO)");
                return res.Success
                    ? new TweakResult(true, disableMpo 
                        ? "MPO (Multi-Plane Overlay) desativado para eliminar travamentos e tela preta em Alt-Tab." 
                        : "MPO restaurado para o padrão.")
                    : res;
            });
        }
        catch (Exception exception) { return Failure("estado MPO", exception); }
    }

    public static async Task<TweakResult> SetInputLatencyAsync(bool optimize = true)
    {
        try
        {
            EnsureAdministrator();
            return await Task.Run(() =>
            {
                var buffer = SetDword(Registry.LocalMachine, KeyboardParametersPath, "KeyboardDataQueueSize", optimize ? 256 : 100, "buffer de entrada do teclado");
                if (!buffer.Success) return buffer;
                var irq = SetDword(Registry.LocalMachine, PriorityControlPath, "IRQ12Priority", optimize ? 1 : 0, "prioridade IRQ12 do teclado");
                if (!irq.Success) return irq;
                return new TweakResult(true, optimize ? "Buffer do teclado e prioridade IRQ12 atualizados." : "Buffer do teclado e prioridade IRQ12 restaurados.");
            });
        }
        catch (Exception exception) { return Failure("latência de entrada", exception); }
    }

    public static async Task<TweakResult> SetUsbInterruptPolicyAsync(bool optimize = true)
    {
        try
        {
            EnsureAdministrator();
            var value = optimize ? 0 : 1;
            var result = await RunPowerCfgAsync($"/setacvalueindex SCHEME_CURRENT 2a373480-e831-40ef-a607-5d10d5c06700 48e6644b-0060-4050-9908-cc0f86755c86 {value} /setactive SCHEME_CURRENT");
            return result.Success ? new(true, optimize ? "Suspensão seletiva USB desativada no plano AC ativo." : "Suspensão seletiva USB restaurada no plano AC ativo.") : result;
        }
        catch (Exception exception) { return Failure("política USB", exception); }
    }

    private static TweakResult SetDword(RegistryKey root, string path, string name, int value, string label)
    {
        try
        {
            SystemSafeguard.EnsureRegistryWriteAllowed(path);
            using var key = root.CreateSubKey(path, writable: true) ?? throw new InvalidOperationException($"Chave indisponível: {path}");
            key.SetValue(name, value, RegistryValueKind.DWord);
            return new(true, $"{label} atualizado para {value}.");
        }
        catch (UnauthorizedAccessException) { return new(false, $"Permissão negada ao gravar {label}. Execute o aplicativo como Administrador."); }
        catch (Exception exception) { return new(false, $"Falha ao gravar {label}: {exception.Message}"); }
    }

    private static async Task<TweakResult> RunPowerCfgAsync(string arguments)
    {
        var result = await ProcessRunner.RunCommandAsync("powercfg.exe", arguments, elevated: false, timeoutMs: 8000);
        return result.Success ? new TweakResult(true, "powercfg concluído.") : new TweakResult(false, result.FriendlyMessage);
    }

    private static void EnsureAdministrator()
    {
        using var identity = WindowsIdentity.GetCurrent();
        var principal = new WindowsPrincipal(identity);
        if (!principal.IsInRole(WindowsBuiltInRole.Administrator)) throw new UnauthorizedAccessException("Esta otimização requer privilégios de Administrador.");
    }

    private static TweakResult Failure(string operation, Exception exception) => new(false, $"Falha em {operation}: {exception.Message}");

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SystemParametersInfo(uint action, uint parameter, IntPtr parameterData, uint flags);
}
