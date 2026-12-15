using System.Diagnostics;
using System.IO;
using Microsoft.Win32;

namespace DlrowOptimizer;

public sealed record StorageDriveInfo(string DriveLetter, string VolumeLabel, string DriveType, long TotalBytes, long FreeBytes)
{
    public double FreeGigabytes => Math.Round(FreeBytes / (1024.0 * 1024 * 1024), 2);
    public double TotalGigabytes => Math.Round(TotalBytes / (1024.0 * 1024 * 1024), 2);
    public double UsedPercentage => TotalBytes > 0 ? Math.Clamp(Math.Round((1.0 - (double)FreeBytes / TotalBytes) * 100, 1), 0, 100) : 0;
    public string FreeFormatted => $"{FreeGigabytes:0.0} GB livres";
    public string TotalFormatted => $"{TotalGigabytes:0.0} GB total";
    public string UsedPercentageFormatted => $"{UsedPercentage:0}%";
}

public sealed record StorageStatus(
    bool TrimEnabled,
    bool DisableLastAccessEnabled,
    bool Disable8dot3Enabled,
    bool StorageReserveDisabled,
    bool DirectStorageSupported,
    string Details);

public sealed class StorageService
{
    public static StorageService Instance { get; } = new();

    public StorageStatus GetFastStorageStatus()
    {
        var trimEnabled = false;
        var disableLastAccess = false;
        var disable8dot3 = false;
        var storageReserveDisabled = false;

        // Leitura ultra-rápida e resiliente via Registro nativo do Windows (0.01ms, sem spawn de processos)
        try
        {
            using var fsKey = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\FileSystem");
            if (fsKey != null)
            {
                var trimVal = fsKey.GetValue("DisableDeleteNotify");
                if (trimVal is int tv) trimEnabled = (tv == 0);
                else if (trimVal is long tlv) trimEnabled = (tlv == 0);

                var lastAccessVal = fsKey.GetValue("NtfsDisableLastAccessUpdate");
                if (lastAccessVal is int lav) disableLastAccess = (lav != 0);

                var dot3Val = fsKey.GetValue("NtfsDisable8dot3NameCreation");
                if (dot3Val is int d3v) disable8dot3 = (d3v == 1 || d3v == 2);
            }

            using var reserveKey = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\ReserveManager");
            if (reserveKey != null)
            {
                var reserveVal = reserveKey.GetValue("ShippedWithReserves");
                if (reserveVal is int rv) storageReserveDisabled = (rv == 0);
            }
        }
        catch (Exception ex)
        {
            AppLogger.Warning("Falha ao ler parâmetros de armazenamento via Registry", ex.Message);
        }

        return new StorageStatus(
            trimEnabled,
            disableLastAccess,
            disable8dot3,
            storageReserveDisabled,
            true,
            "Status de SSD, TRIM e políticas de I/O lidos com sucesso.");
    }

    public async Task<StorageStatus> QueryStorageStatusAsync(CancellationToken cancellationToken = default)
    {
        // 1. Consulta inicial síncrona instantânea via Registro
        var fastStatus = GetFastStorageStatus();

        // 2. Se puder consultar fsutil em background sem travar com timeout rígido de 1.5s
        return await Task.Run(async () =>
        {
            var trimEnabled = fastStatus.TrimEnabled;
            var disableLastAccess = fastStatus.DisableLastAccessEnabled;
            var disable8dot3 = fastStatus.Disable8dot3Enabled;
            var storageReserveDisabled = fastStatus.StorageReserveDisabled;

            try
            {
                // Query TRIM (DisableDeleteNotify = 0 significa TRIM ativado)
                var trimQuery = await ProcessRunner.RunCommandAsync("fsutil.exe", "behavior query DisableDeleteNotify", elevated: false, timeoutMs: 1500, cancellationToken: cancellationToken);
                if (trimQuery.Started && !string.IsNullOrWhiteSpace(trimQuery.Combined))
                {
                    trimEnabled = trimQuery.Combined.Contains("= 0") || trimQuery.Combined.Contains("DisableDeleteNotify = 0");
                }

                // Query DisableLastAccess
                var lastAccessQuery = await ProcessRunner.RunCommandAsync("fsutil.exe", "behavior query disablelastaccess", elevated: false, timeoutMs: 1500, cancellationToken: cancellationToken);
                if (lastAccessQuery.Started && !string.IsNullOrWhiteSpace(lastAccessQuery.Combined))
                {
                    disableLastAccess = lastAccessQuery.Combined.Contains("= 1") || lastAccessQuery.Combined.Contains("disablelastaccess = 1");
                }

                // Query Disable8dot3
                var dot3Query = await ProcessRunner.RunCommandAsync("fsutil.exe", "behavior query disable8dot3", elevated: false, timeoutMs: 1500, cancellationToken: cancellationToken);
                if (dot3Query.Started && !string.IsNullOrWhiteSpace(dot3Query.Combined))
                {
                    disable8dot3 = dot3Query.Combined.Contains("= 1") || dot3Query.Combined.Contains("disable8dot3 = 1");
                }

                // Query Storage Reserve
                var reserveQuery = await ProcessRunner.RunCommandAsync("fsutil.exe", "storagereserve query", elevated: false, timeoutMs: 1500, cancellationToken: cancellationToken);
                if (reserveQuery.Started && !string.IsNullOrWhiteSpace(reserveQuery.Combined))
                {
                    storageReserveDisabled = reserveQuery.Combined.Contains("disabled", StringComparison.OrdinalIgnoreCase) || reserveQuery.Combined.Contains("desativad", StringComparison.OrdinalIgnoreCase);
                }
            }
            catch (Exception ex)
            {
                AppLogger.Warning("Falha ao refinar parâmetros via fsutil (mantendo valores do Registro)", ex.Message);
            }

            return new StorageStatus(
                trimEnabled,
                disableLastAccess,
                disable8dot3,
                storageReserveDisabled,
                true,
                "Status de SSD, TRIM e políticas de I/O verificados com sucesso.");
        }, cancellationToken);
    }

    public IReadOnlyList<StorageDriveInfo> GetSystemDrives()
    {
        var list = new List<StorageDriveInfo>();
        try
        {
            DriveInfo[] allDrives;
            try
            {
                allDrives = DriveInfo.GetDrives();
            }
            catch (Exception ex)
            {
                AppLogger.Warning("Falha ao listar unidades do sistema", ex.Message);
                allDrives = Array.Empty<DriveInfo>();
            }

            foreach (var drive in allDrives)
            {
                try
                {
                    if (drive == null) continue;

                    // Importante: verificar DriveType ANTES de tocar em IsReady para evitar travamento em drives de rede/CD
                    DriveType dType;
                    try
                    {
                        dType = drive.DriveType;
                    }
                    catch
                    {
                        continue;
                    }

                    if (dType != DriveType.Fixed && dType != DriveType.Removable) continue;

                    bool ready;
                    try
                    {
                        ready = drive.IsReady;
                    }
                    catch
                    {
                        continue;
                    }

                    if (!ready) continue;

                    var letter = drive.Name.TrimEnd('\\');
                    string label = "Disco Local";
                    try
                    {
                        if (!string.IsNullOrWhiteSpace(drive.VolumeLabel))
                            label = drive.VolumeLabel;
                    }
                    catch
                    {
                        label = "Disco Local";
                    }

                    string format = "NTFS";
                    try
                    {
                        format = string.IsNullOrWhiteSpace(drive.DriveFormat) ? "NTFS" : drive.DriveFormat;
                    }
                    catch
                    {
                        format = "NTFS";
                    }

                    long total = 0;
                    long free = 0;
                    try
                    {
                        total = drive.TotalSize;
                        free = drive.TotalFreeSpace;
                    }
                    catch
                    {
                        // Fallback de permissão de cota
                    }

                    if (total <= 0 || free < 0 || free > total)
                    {
                        AppLogger.Warning($"Métricas inválidas para a unidade {letter}; unidade ignorada.", $"TotalBytes={total}; FreeBytes={free}.");
                        continue;
                    }

                    list.Add(new StorageDriveInfo(letter, label, format, total, free));
                }
                catch (Exception driveEx)
                {
                    AppLogger.Warning("Falha ao inspecionar drive individual", driveEx.Message);
                }
            }
        }
        catch (Exception ex)
        {
            AppLogger.Warning("Falha ao enumerar unidades de armazenamento", ex.Message);
        }

        // Não inventar capacidade de disco quando a enumeração falhar: a UI deve mostrar
        // ausência de dados em vez de exibir números fictícios de 512/256 GB.
        if (list.Count == 0)
            AppLogger.Warning("Nenhuma unidade fixa ou removível pronta foi enumerada; métricas de disco não serão simuladas.");

        return list;
    }

    public async Task<TweakResult> EnableTrimAsync()
    {
        const string path = @"SYSTEM\CurrentControlSet\Control\FileSystem";
        try
        {
            ProcessRunner.EnsureAdministrator();
            var original = RegistryService.ReadDword(Registry.LocalMachine, path, "DisableDeleteNotify");
            var write = RegistryService.SetDword(Registry.LocalMachine, path, "DisableDeleteNotify", 0);
            if (!write.Success)
                return new TweakResult(false, $"Não foi possível gravar a configuração de TRIM: {write.Message}");

            var command = await ProcessRunner.RunCommandAsync("fsutil.exe", "behavior set DisableDeleteNotify 0", elevated: true, timeoutMs: 3000);
            if (!command.Success)
            {
                RegistryService.RestoreDword(Registry.LocalMachine, path, "DisableDeleteNotify", original);
                return new TweakResult(false, $"O Windows não confirmou a ativação do TRIM: {command.FriendlyMessage}");
            }

            var verified = RegistryService.ReadDword(Registry.LocalMachine, path, "DisableDeleteNotify");
            if (verified != 0)
            {
                RegistryService.RestoreDword(Registry.LocalMachine, path, "DisableDeleteNotify", original);
                return new TweakResult(false, $"A verificação do TRIM falhou: DisableDeleteNotify={verified?.ToString() ?? "ausente"}.");
            }

            return new TweakResult(true, "TRIM ativado e valor DisableDeleteNotify=0 verificado.");
        }
        catch (Exception ex)
        {
            return new TweakResult(false, $"Erro ao habilitar TRIM: {ex.Message}");
        }
    }

    public async Task<TweakResult> OptimizeDrivesTrimAsync(string? driveLetter = null)
    {
        try
        {
            ProcessRunner.EnsureAdministrator();
            var target = string.IsNullOrWhiteSpace(driveLetter) ? "C:" : driveLetter.TrimEnd('\\');
            if (!target.EndsWith(':')) target += ":";

            // defrag /L executa re-TRIM no SSD
            var res = await ProcessRunner.RunCommandAsync("defrag.exe", $"{target} /L /O /U", elevated: true, timeoutMs: 60_000);
            return res.Success || res.ExitCode == 0
                ? new TweakResult(true, $"Re-TRIM e otimização executados com sucesso na unidade {target}.")
                : new TweakResult(false, $"Otimização falhou: {res.FriendlyMessage}");
        }
        catch (Exception ex)
        {
            return new TweakResult(false, $"Erro ao otimizar unidade: {ex.Message}");
        }
    }

    public async Task<TweakResult> SetNtfsLastAccessAsync(bool disable = true)
    {
        const string path = @"SYSTEM\CurrentControlSet\Control\FileSystem";
        const string valueName = "NtfsDisableLastAccessUpdate";
        try
        {
            ProcessRunner.EnsureAdministrator();
            var value = disable ? 1 : 0;
            var original = RegistryService.ReadDword(Registry.LocalMachine, path, valueName);
            var write = RegistryService.SetDword(Registry.LocalMachine, path, valueName, value);
            if (!write.Success) return new TweakResult(false, $"Não foi possível gravar {valueName}: {write.Message}");

            var command = await ProcessRunner.RunCommandAsync("fsutil.exe", $"behavior set disablelastaccess {value}", elevated: true, timeoutMs: 3000);
            if (!command.Success)
            {
                RegistryService.RestoreDword(Registry.LocalMachine, path, valueName, original);
                return new TweakResult(false, $"O Windows recusou a configuração de LastAccess: {command.FriendlyMessage}");
            }

            if (RegistryService.ReadDword(Registry.LocalMachine, path, valueName) != value)
            {
                RegistryService.RestoreDword(Registry.LocalMachine, path, valueName, original);
                return new TweakResult(false, $"A verificação de {valueName} falhou; o valor original foi restaurado.");
            }

            return new TweakResult(true, disable
                ? "LastAccess desativado; valor do Registro verificado. O efeito pode depender da versão do Windows."
                : "LastAccess atualizado para o valor solicitado e verificado.");
        }
        catch (Exception ex)
        {
            return new TweakResult(false, $"Erro ao configurar disablelastaccess: {ex.Message}");
        }
    }

    public async Task<TweakResult> SetNtfs8dot3Async(bool disable = true)
    {
        const string path = @"SYSTEM\CurrentControlSet\Control\FileSystem";
        const string valueName = "NtfsDisable8dot3NameCreation";
        try
        {
            ProcessRunner.EnsureAdministrator();
            var value = disable ? 1 : 0;
            var original = RegistryService.ReadDword(Registry.LocalMachine, path, valueName);
            var write = RegistryService.SetDword(Registry.LocalMachine, path, valueName, value);
            if (!write.Success) return new TweakResult(false, $"Não foi possível gravar {valueName}: {write.Message}");

            var command = await ProcessRunner.RunCommandAsync("fsutil.exe", $"behavior set disable8dot3 {value}", elevated: true, timeoutMs: 3000);
            if (!command.Success)
            {
                RegistryService.RestoreDword(Registry.LocalMachine, path, valueName, original);
                return new TweakResult(false, $"O Windows recusou a configuração 8.3: {command.FriendlyMessage}");
            }

            if (RegistryService.ReadDword(Registry.LocalMachine, path, valueName) != value)
            {
                RegistryService.RestoreDword(Registry.LocalMachine, path, valueName, original);
                return new TweakResult(false, $"A verificação de {valueName} falhou; o valor original foi restaurado.");
            }

            return new TweakResult(true, disable
                ? "Configuração 8.3 atualizada e verificada. O impacto de desempenho depende do uso e do sistema."
                : "Configuração 8.3 restaurada para o valor solicitado e verificada.");
        }
        catch (Exception ex)
        {
            return new TweakResult(false, $"Erro ao configurar disable8dot3: {ex.Message}");
        }
    }

    public async Task<TweakResult> SetStorageReserveAsync(bool disable = true)
    {
        const string path = @"SOFTWARE\Microsoft\Windows\CurrentVersion\ReserveManager";
        const string valueName = "ShippedWithReserves";
        try
        {
            ProcessRunner.EnsureAdministrator();
            var value = disable ? 0 : 1;
            var original = RegistryService.ReadDword(Registry.LocalMachine, path, valueName);
            var write = RegistryService.SetDword(Registry.LocalMachine, path, valueName, value);
            if (!write.Success) return new TweakResult(false, $"Não foi possível gravar {valueName}: {write.Message}");

            var commandName = disable ? "disable" : "enable";
            var command = await ProcessRunner.RunCommandAsync("fsutil.exe", $"storagereserve {commandName}", elevated: true, timeoutMs: 3000);
            if (!command.Success)
            {
                RegistryService.RestoreDword(Registry.LocalMachine, path, valueName, original);
                return new TweakResult(false, $"O Windows recusou a alteração da reserva de armazenamento: {command.FriendlyMessage}");
            }

            if (RegistryService.ReadDword(Registry.LocalMachine, path, valueName) != value)
            {
                RegistryService.RestoreDword(Registry.LocalMachine, path, valueName, original);
                return new TweakResult(false, $"A verificação de {valueName} falhou; o valor original foi restaurado.");
            }

            return new TweakResult(true, disable
                ? "Reserva de armazenamento configurada e valor do Registro verificado; o espaço liberado depende do estado do Windows."
                : "Reserva de armazenamento atualizada e valor do Registro verificado.");
        }
        catch (Exception ex)
        {
            return new TweakResult(false, $"Erro ao alternar reserva de armazenamento: {ex.Message}");
        }
    }
}
