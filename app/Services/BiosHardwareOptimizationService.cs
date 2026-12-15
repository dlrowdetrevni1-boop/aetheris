using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Management;
using System.Text.Json;
using Microsoft.Win32;

namespace DlrowOptimizer;

/// <summary>
/// Informações de firmware, memória e processador. Estados booleanos são nullable quando
/// WMI/registro não fornecem evidência suficiente para afirmar ligado ou desligado.
/// </summary>
public sealed record BiosHardwareInfo(
    string MotherboardManufacturer,
    string MotherboardModel,
    string BiosVersion,
    string BiosReleaseDate,
    bool? IsUefiSecureBootActive,
    bool? IsHyperThreadingSupported,
    bool? IsHyperThreadingActive,
    int PhysicalCores,
    int LogicalCores,
    int RamConfiguredSpeedMhz,
    int RamRatedSpeedMhz,
    bool? IsXmpProfileActive,
    string RamTopology,
    bool? IsVbsActive,
    bool? IsGpuClockLocked);

/// <summary>
/// Serviço de consulta de hardware e operações de baixo nível com verificação e rollback quando suportados.
/// SMT não pode ser alternado pelo Windows; VBS/BCD exigem privilégios e podem exigir reinicialização.
/// </summary>
public sealed class BiosHardwareOptimizationService
{
    private const string BcdCurrent = "{current}";
    private const string DeviceGuardPath = @"SYSTEM\CurrentControlSet\Control\DeviceGuard";
    private const string HypervisorPath = @"SYSTEM\CurrentControlSet\Control\DeviceGuard\Scenarios\HypervisorEnforcedCodeIntegrity";

    private sealed record BcdClockBackup(string UsePlatformClock, string DynamicTick, string PlatformTick);

    private static string BcdClockBackupPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "DlrowOptimizer",
        "bcd-clock-backup.json");

    private sealed record VbsBackup(string HypervisorLaunchType, int? VbsEnabled, int? HvciEnabled);

    private static string VbsBackupPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "DlrowOptimizer",
        "vbs-backup.json");

    /// <summary>
    /// Consulta o estado completo de hardware, BIOS, XMP, SMT e VBS.
    /// </summary>
    public static BiosHardwareInfo GetHardwareAndBiosState()
    {
        string moboVendor = "Não detectado";
        string moboModel = "Não detectado";
        string biosVer = "Não detectado";
        string biosDate = "Não detectado";
        int physicalCores = 0;
        int logicalCores = 0;
        int ramSpeed = 0;
        int ramRated = 0;
        string ramTopology = "Não foi possível consultar a topologia da memória";

        try
        {
            // Consulta Placa-Mãe
            using var bbSearcher = new ManagementObjectSearcher("SELECT Manufacturer, Product FROM Win32_BaseBoard");
            foreach (ManagementObject obj in bbSearcher.Get())
            {
                moboVendor = obj["Manufacturer"]?.ToString()?.Trim() ?? moboVendor;
                moboModel = obj["Product"]?.ToString()?.Trim() ?? moboModel;
                break;
            }

            // Consulta BIOS
            using var biosSearcher = new ManagementObjectSearcher("SELECT SMBIOSBIOSVersion, ReleaseDate FROM Win32_BIOS");
            foreach (ManagementObject obj in biosSearcher.Get())
            {
                biosVer = obj["SMBIOSBIOSVersion"]?.ToString()?.Trim() ?? biosVer;
                biosDate = obj["ReleaseDate"]?.ToString()?.Trim() ?? biosDate;
                break;
            }

            // Consulta Processador e Cores
            using var cpuSearcher = new ManagementObjectSearcher("SELECT NumberOfCores, NumberOfLogicalProcessors FROM Win32_Processor");
            foreach (ManagementObject obj in cpuSearcher.Get())
            {
                if (int.TryParse(obj["NumberOfCores"]?.ToString(), out int cores)) physicalCores = cores;
                if (int.TryParse(obj["NumberOfLogicalProcessors"]?.ToString(), out int log)) logicalCores = log;
                break;
            }

            // Consulta Memória RAM e XMP
            using var memSearcher = new ManagementObjectSearcher("SELECT ConfiguredClockSpeed, Speed, Capacity, DeviceLocator FROM Win32_PhysicalMemory");
            int totalSticks = 0;
            long totalBytes = 0;
            foreach (ManagementObject obj in memSearcher.Get())
            {
                totalSticks++;
                if (int.TryParse(obj["ConfiguredClockSpeed"]?.ToString(), out int cfgSpeed) && cfgSpeed > 0)
                    ramSpeed = Math.Max(ramSpeed, cfgSpeed);
                if (int.TryParse(obj["Speed"]?.ToString(), out int spd) && spd > 0)
                    ramRated = Math.Max(ramRated, spd);
                if (long.TryParse(obj["Capacity"]?.ToString(), out long cap))
                    totalBytes += cap;
            }

            long totalGb = totalBytes / (1024 * 1024 * 1024);
            ramTopology = totalSticks > 1
                ? $"Múltiplos módulos ({totalSticks}x {totalGb / Math.Max(1, totalSticks)}GB @ {ramSpeed} MT/s; canal não confirmado pelo WMI)"
                : totalSticks == 1
                    ? $"Um módulo ({totalGb}GB @ {ramSpeed} MT/s)"
                    : "Topologia de memória não detectada";
        }
        catch (Exception exception)
        {
            AppLogger.Warn($"Falha ao consultar hardware via WMI; campos não detectados permanecerão como desconhecidos: {exception.Message}");
        }

        // Environment.ProcessorCount só informa a quantidade lógica visível ao processo.
        // Se o WMI falhou, não inventar quantidade física; marcar dados incompletos.
        if (logicalCores <= 0) logicalCores = Environment.ProcessorCount;
        bool? isHtSupported = physicalCores > 0 && logicalCores > 0
            ? logicalCores > physicalCores
            : null;
        bool? isHtActive = isHtSupported;

        // Verifica BCD numproc apenas quando a quantidade física foi detectada.
        var numproc = ReadBcdValue("numproc");
        if (physicalCores > 0 && int.TryParse(numproc, out int np) && np == physicalCores)
            isHtActive = false;

        // WMI não expõe os perfis XMP/SPD de forma confiável; não inferir XMP pela frequência.
        bool? isXmpActive = null;
        bool? isVbsActive = IsVbsMemoryIntegrityActive();
        bool? isSecureBoot = IsSecureBootActive();

        return new BiosHardwareInfo(
            moboVendor,
            moboModel,
            biosVer,
            biosDate,
            isSecureBoot,
            isHtSupported,
            isHtActive,
            physicalCores,
            logicalCores,
            ramSpeed,
            ramRated,
            isXmpActive,
            ramTopology,
            isVbsActive,
            null
        );
    }

    /// <summary>
    /// Compatibilidade legada: o Windows não consegue alternar SMT/Hyper-Threading de firmware com segurança.
    /// O método não aplica alterações e retorna false para evitar declarar sucesso incorretamente.
    /// </summary>
    public static bool SetHyperThreadingEnabled(bool enable, int physicalCores)
    {
        // O Windows não oferece uma API suportada para alternar SMT no firmware.
        // "bcdedit /set numproc" limita processadores lógicos e pode desativar CPUs erradas.
        // Não alteramos o BCD nem simulamos sucesso: essa opção exige BIOS/UEFI.
        AppLogger.Warn($"Alteração de Hyper-Threading/SMT solicitada ({(enable ? "ativar" : "desativar")}); operação não suportada pelo Windows em runtime. Nenhuma alteração aplicada.");
        return false;
    }

    /// <summary>
    /// Solicita limites de clock ao driver NVIDIA via nvidia-smi quando a GPU e o driver oferecem suporte.
    /// A operação retorna falha se o driver rejeitar qualquer comando ou se não houver GPU NVIDIA.
    /// </summary>
    public static bool LockGpuClocks(bool enable, int coreMhz = 2100, int memMhz = 7000)
    {
        try
        {
            string[] gpuNames;
            using (var searcher = new ManagementObjectSearcher("SELECT Name FROM Win32_VideoController"))
            {
                gpuNames = searcher.Get()
                    .Cast<ManagementObject>()
                    .Select(item => item["Name"]?.ToString() ?? string.Empty)
                    .Where(name => !string.IsNullOrWhiteSpace(name))
                    .ToArray();
            }

            if (!gpuNames.Any(name => name.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase)))
            {
                AppLogger.Warn("Bloqueio de clock recusado: não foi detectada GPU NVIDIA compatível; nenhuma alteração aplicada.");
                return false;
            }

            string nvidiaSmiPath = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                "NVIDIA Corporation", "NVSMI", "nvidia-smi.exe");
            if (!File.Exists(nvidiaSmiPath)) nvidiaSmiPath = "nvidia-smi.exe";

            if (enable)
            {
                var coreLock = ProcessRunner.RunCommand(nvidiaSmiPath, $"-lgc {coreMhz},{coreMhz}", timeoutMs: 5000);
                if (!coreLock.Success)
                {
                    AppLogger.Warn($"Driver NVIDIA não aceitou o bloqueio de clock de núcleo: {coreLock.FriendlyMessage}");
                    return false;
                }

                var memoryLock = ProcessRunner.RunCommand(nvidiaSmiPath, $"-lmc {memMhz}", timeoutMs: 5000);
                if (!memoryLock.Success)
                {
                    // Não deixar o clock do núcleo preso se o bloqueio de memória falhou.
                    _ = ProcessRunner.RunCommand(nvidiaSmiPath, "-rgc", timeoutMs: 5000);
                    _ = ProcessRunner.RunCommand(nvidiaSmiPath, "-rmc", timeoutMs: 5000);
                    AppLogger.Warn($"Driver NVIDIA não aceitou o bloqueio de clock da memória; tentativa de rollback executada: {memoryLock.FriendlyMessage}");
                    return false;
                }

                AppLogger.Info($"Driver NVIDIA aceitou os limites de clock solicitados: core={coreMhz} MHz, memória={memMhz} MHz.");
                return true;
            }

            var resetCore = ProcessRunner.RunCommand(nvidiaSmiPath, "-rgc", timeoutMs: 5000);
            var resetMemory = ProcessRunner.RunCommand(nvidiaSmiPath, "-rmc", timeoutMs: 5000);
            if (!resetCore.Success || !resetMemory.Success)
            {
                AppLogger.Warn($"Driver NVIDIA não confirmou a restauração de clocks. Core: {resetCore.FriendlyMessage}; memória: {resetMemory.FriendlyMessage}");
                return false;
            }

            AppLogger.Info("Driver NVIDIA aceitou a restauração dos limites de clock.");
            return true;
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"Não foi possível alterar clocks da GPU: {ex.Message}");
            return false;
        }
    }

    /// <summary>
    /// Altera VBS/HVCI preservando os valores anteriores e verificando os valores gravados.
    /// A mudança reduz proteções de segurança e pode exigir reinicialização; não promete ganho de FPS.
    /// </summary>
    public static bool SetVbsDisabled(bool disable)
    {
        try
        {
            VbsBackup backup;
            if (disable)
            {
                if (File.Exists(VbsBackupPath))
                {
                    backup = JsonSerializer.Deserialize<VbsBackup>(File.ReadAllText(VbsBackupPath))
                        ?? throw new InvalidDataException("Backup de VBS/HVCI inválido.");
                }
                else
                {
                    if (!TryReadBcdValue("hypervisorlaunchtype", out var originalBcd))
                    {
                        AppLogger.Warn("Não foi possível ler o BCD; nenhuma alteração de VBS/HVCI foi aplicada.");
                        return false;
                    }
                    backup = new VbsBackup(
                        originalBcd,
                        ReadRegistryDword(DeviceGuardPath, "EnableVirtualizationBasedSecurity"),
                        ReadRegistryDword(HypervisorPath, "Enabled"));
                    Directory.CreateDirectory(Path.GetDirectoryName(VbsBackupPath)!);
                    File.WriteAllText(VbsBackupPath, JsonSerializer.Serialize(backup, new JsonSerializerOptions { WriteIndented = true }));
                }

                var bcdApplied = SetBcdValue("hypervisorlaunchtype", "off");
                var registryApplied = SetRegistryDword(DeviceGuardPath, "EnableVirtualizationBasedSecurity", 0)
                    && SetRegistryDword(HypervisorPath, "Enabled", 0);
                if (!bcdApplied || !registryApplied)
                {
                    var rolledBack = RestoreVbsBackup(backup);
                    if (rolledBack && File.Exists(VbsBackupPath)) File.Delete(VbsBackupPath);
                    AppLogger.Warn($"Falha ao configurar VBS/HVCI; rollback {(rolledBack ? "concluído" : "não confirmado")}.");
                    return false;
                }

                AppLogger.Warn("Configuração de VBS/HVCI desativada e verificada; a mudança pode exigir reinicialização e reduz proteções de segurança.");
                return true;
            }

            if (File.Exists(VbsBackupPath))
            {
                backup = JsonSerializer.Deserialize<VbsBackup>(File.ReadAllText(VbsBackupPath))
                    ?? throw new InvalidDataException("Backup de VBS/HVCI inválido.");
            }
            else
            {
                // Recuperação para instalações antigas sem backup: restaura os valores padrão conhecidos.
                backup = new VbsBackup("auto", 1, 1);
            }

            if (!RestoreVbsBackup(backup))
            {
                AppLogger.Warn("O Windows não confirmou a restauração de VBS/HVCI; o backup foi preservado.");
                return false;
            }

            if (File.Exists(VbsBackupPath)) File.Delete(VbsBackupPath);
            AppLogger.Info("Configuração anterior de VBS/HVCI restaurada e verificada.");
            return true;
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"Erro ao configurar VBS/HVCI: {ex.Message}");
            return false;
        }
    }

    private static int? ReadRegistryDword(string path, string valueName)
    {
        using var key = Registry.LocalMachine.OpenSubKey(path);
        return key?.GetValue(valueName) is int value ? value : null;
    }

    private static bool SetRegistryDword(string path, string valueName, int? value)
    {
        using (var key = Registry.LocalMachine.CreateSubKey(path))
        {
            if (key is null) return false;
            if (value.HasValue) key.SetValue(valueName, value.Value, RegistryValueKind.DWord);
            else key.DeleteValue(valueName, false);
        }

        using var verifyKey = Registry.LocalMachine.OpenSubKey(path);
        var actual = verifyKey?.GetValue(valueName);
        return value.HasValue
            ? actual is int actualValue && actualValue == value.Value
            : actual is null;
    }

    private static bool RestoreVbsBackup(VbsBackup backup) =>
        SetBcdValue("hypervisorlaunchtype", backup.HypervisorLaunchType)
        && SetRegistryDword(DeviceGuardPath, "EnableVirtualizationBasedSecurity", backup.VbsEnabled)
        && SetRegistryDword(HypervisorPath, "Enabled", backup.HvciEnabled);

    /// <summary>
    /// Ajusta opções BCD de temporização com backup do estado original e rollback em caso de falha.
    /// Esses parâmetros não garantem redução de latência ou ganho de FPS.
    /// </summary>
    public static bool SetPlatformClockTweaks(bool optimize)
    {
        try
        {
            if (optimize)
            {
                BcdClockBackup backup;
                if (File.Exists(BcdClockBackupPath))
                {
                    backup = JsonSerializer.Deserialize<BcdClockBackup>(File.ReadAllText(BcdClockBackupPath))
                        ?? throw new InvalidDataException("Backup BCD vazio ou inválido.");
                }
                else
                {
                    if (!TryReadBcdClockBackup(out backup))
                    {
                        AppLogger.Warn("Não foi possível ler o BCD atual; nenhuma alteração de timer foi aplicada.");
                        return false;
                    }
                    Directory.CreateDirectory(Path.GetDirectoryName(BcdClockBackupPath)!);
                    File.WriteAllText(BcdClockBackupPath, JsonSerializer.Serialize(backup, new JsonSerializerOptions { WriteIndented = true }));
                }

                var applied = SetBcdValue("useplatformclock", string.Empty)
                    && SetBcdValue("disabledynamictick", "yes")
                    && SetBcdValue("useplatformtick", "yes");
                if (applied)
                {
                    AppLogger.Info("Parâmetros BCD de timer aplicados e consultados; backup original preservado.");
                    return true;
                }

                var rolledBack = RestoreBcdClockBackup(backup);
                if (rolledBack && File.Exists(BcdClockBackupPath)) File.Delete(BcdClockBackupPath);
                AppLogger.Warn($"Falha ao aplicar parâmetros BCD de timer; rollback {(rolledBack ? "concluído" : "não confirmado")}.");
                return false;
            }

            if (File.Exists(BcdClockBackupPath))
            {
                var backup = JsonSerializer.Deserialize<BcdClockBackup>(File.ReadAllText(BcdClockBackupPath));
                if (backup is null || !RestoreBcdClockBackup(backup))
                {
                    AppLogger.Warn("O backup BCD não pôde ser restaurado; ele foi preservado para recuperação manual.");
                    return false;
                }
                File.Delete(BcdClockBackupPath);
                AppLogger.Info("Parâmetros BCD de timer restaurados ao estado anterior e verificados.");
                return true;
            }

            // Sem backup (por exemplo, uma configuração aplicada por uma versão antiga),
            // remover os parâmetros de otimização conhecidos e verificar o estado final.
            var defaultsRestored = SetBcdValue("disabledynamictick", string.Empty)
                && SetBcdValue("useplatformtick", string.Empty)
                && SetBcdValue("useplatformclock", string.Empty);
            if (!defaultsRestored) AppLogger.Warn("Não foi possível confirmar a restauração dos parâmetros BCD para os padrões.");
            return defaultsRestored;
        }
        catch (Exception exception)
        {
            AppLogger.Warn($"Erro ao configurar timers BCD: {exception.Message}");
            return false;
        }
    }

    private static bool TryReadBcdClockBackup(out BcdClockBackup backup)
    {
        var result = ProcessRunner.RunCommand("bcdedit.exe", $"/enum {BcdCurrent}", timeoutMs: 5000);
        if (!result.Success)
        {
            backup = new BcdClockBackup(string.Empty, string.Empty, string.Empty);
            return false;
        }

        backup = new BcdClockBackup(
            ParseBcdValue(result.Combined, "useplatformclock"),
            ParseBcdValue(result.Combined, "disabledynamictick"),
            ParseBcdValue(result.Combined, "useplatformtick"));
        return true;
    }

    private static string ParseBcdValue(string output, string parameter)
    {
        foreach (var line in output.Split('\n'))
        {
            var trimmed = line.Trim();
            if (!trimmed.StartsWith(parameter, StringComparison.OrdinalIgnoreCase)) continue;
            var parts = trimmed.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length >= 2) return parts[1].Trim();
        }
        return string.Empty;
    }

    private static bool SetBcdValue(string parameter, string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            var delete = ProcessRunner.RunCommand("bcdedit.exe", $"/deletevalue {BcdCurrent} {parameter}", timeoutMs: 5000);
            if (!delete.Success && TryReadBcdValue(parameter, out var existing) && !string.IsNullOrWhiteSpace(existing))
                return false;
        }
        else
        {
            var set = ProcessRunner.RunCommand("bcdedit.exe", $"/set {BcdCurrent} {parameter} {value}", timeoutMs: 5000);
            if (!set.Success) return false;
        }

        return TryReadBcdValue(parameter, out var actual)
            && (string.IsNullOrWhiteSpace(value)
                ? string.IsNullOrWhiteSpace(actual)
                : actual.Equals(value, StringComparison.OrdinalIgnoreCase));
    }

    private static bool TryReadBcdValue(string parameter, out string value)
    {
        var result = ProcessRunner.RunCommand("bcdedit.exe", $"/enum {BcdCurrent}", timeoutMs: 5000);
        if (!result.Success)
        {
            value = string.Empty;
            return false;
        }
        value = ParseBcdValue(result.Combined, parameter);
        return true;
    }

    private static bool RestoreBcdClockBackup(BcdClockBackup backup) =>
        SetBcdValue("useplatformclock", backup.UsePlatformClock)
        && SetBcdValue("disabledynamictick", backup.DynamicTick)
        && SetBcdValue("useplatformtick", backup.PlatformTick);

    private static bool? IsVbsMemoryIntegrityActive()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(DeviceGuardPath);
            if (key is null) return null;
            var value = key.GetValue("EnableVirtualizationBasedSecurity");
            if (value is int enabled) return enabled == 1;

            if (!TryReadBcdValue("hypervisorlaunchtype", out var bcd)) return null;
            if (bcd.Equals("off", StringComparison.OrdinalIgnoreCase)) return false;
            return null; // BCD "auto" alone does not prove VBS is active.
        }
        catch { return null; }
    }

    private static bool? IsSecureBootActive()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\SecureBoot\State");
            if (key is null) return null;
            var value = key.GetValue("UEFISecureBootEnabled");
            return value is int enabled ? enabled == 1 : null;
        }
        catch { return null; }
    }

    private static string ReadBcdValue(string parameter)
    {
        try
        {
            var res = ProcessRunner.RunCommand("bcdedit.exe", $"/enum {BcdCurrent}", false, 5000);
            if (res.Success && !string.IsNullOrWhiteSpace(res.Output))
            {
                foreach (var line in res.Output.Split('\n'))
                {
                    var trimmed = line.Trim();
                    if (trimmed.StartsWith(parameter, StringComparison.OrdinalIgnoreCase))
                    {
                        var parts = trimmed.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                        if (parts.Length >= 2) return parts[1].Trim();
                    }
                }
            }
        }
        catch { }
        return string.Empty;
    }


}
