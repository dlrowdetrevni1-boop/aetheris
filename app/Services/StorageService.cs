using System.IO;
using Microsoft.Win32;

namespace DlrowOptimizer;

public sealed record StorageDriveInfo(string DriveLetter, string VolumeLabel, string DriveType, long TotalBytes, long FreeBytes)
{
    public double FreeGigabytes => Math.Round(FreeBytes / (1024.0 * 1024 * 1024), 2);
    public double TotalGigabytes => Math.Round(TotalBytes / (1024.0 * 1024 * 1024), 2);
    public double UsedPercentage => TotalBytes > 0 ? Math.Clamp(Math.Round((1.0 - (double)FreeBytes / TotalBytes) * 100, 1), 0, 100) : 0;
    public string FreeFormatted => DisplayCulture.Format($"{FreeGigabytes:0.0} GB livres");
    public string TotalFormatted => DisplayCulture.Format($"{TotalGigabytes:0.0} GB total");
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

                // Desde o Windows 10 1803 o valor traz uma marca no bit alto (0x80000000 | n). No n,
                // o bit 1 diz que o Windows decide sozinho (o padrão) e o bit 0 que o registro de
                // acesso está desativado. O ajuste só conta como aplicado quando foi o usuário que
                // desativou: 1, com ou sem a marca.
                var lastAccessVal = fsKey.GetValue("NtfsDisableLastAccessUpdate");
                if (lastAccessVal is int lav) disableLastAccess = (lav & 3) == 1;

                // 1 desativa em todos os volumes. 2, o padrão, e 3 deixam a decisão por volume.
                var dot3Val = fsKey.GetValue("NtfsDisable8dot3NameCreation");
                if (dot3Val is int d3v) disable8dot3 = d3v == 1;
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

        // 2. Só a reserva de armazenamento é confirmada por uma ferramenta, em segundo plano.
        return await Task.Run(async () =>
        {
            var trimEnabled = fastStatus.TrimEnabled;
            var disableLastAccess = fastStatus.DisableLastAccessEnabled;
            var disable8dot3 = fastStatus.Disable8dot3Enabled;
            var storageReserveDisabled = fastStatus.StorageReserveDisabled;

            try
            {
                // TRIM, último acesso e nomes 8.3 ficam com a leitura do Registro, que é onde o fsutil
                // grava: o texto que ele imprime muda entre versões e idiomas do Windows, e a consulta
                // do TRIM mistura a linha do NTFS com a do ReFS.

                // Reserva de armazenamento: o DISM é a ferramenta documentada e /English fixa o
                // idioma da resposta. Sem resposta a tempo, vale o valor do Registro.
                var reserveQuery = await ProcessRunner.RunCommandAsync("DISM.exe", "/Online /English /Get-ReservedStorageState", elevated: false, timeoutMs: 8000, cancellationToken: cancellationToken);
                if (reserveQuery.Success)
                {
                    if (reserveQuery.Combined.Contains("Reserved storage is disabled", StringComparison.OrdinalIgnoreCase)) storageReserveDisabled = true;
                    else if (reserveQuery.Combined.Contains("Reserved storage is enabled", StringComparison.OrdinalIgnoreCase)) storageReserveDisabled = false;
                }
            }
            catch (Exception ex)
            {
                AppLogger.Warning("Falha ao confirmar a reserva de armazenamento via DISM (mantendo o valor do Registro)", ex.Message);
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
                    string label = "Disco local";
                    try
                    {
                        if (!string.IsNullOrWhiteSpace(drive.VolumeLabel))
                            label = drive.VolumeLabel;
                    }
                    catch
                    {
                        label = "Disco local";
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

    /// <summary>
    /// Devolve o valor que havia antes de uma alteração recusada ou não confirmada e diz, no fim da frase de
    /// falha, se a volta deu certo. Uma volta que falha fica no log.
    /// </summary>
    private static string RestoreAfterFailure(string path, string valueName, int? original)
    {
        var restore = RegistryService.RestoreDword(Registry.LocalMachine, path, valueName, original);
        if (restore.Success) return "; o valor anterior foi restaurado.";
        AppLogger.Warning($"O valor anterior de {valueName} não foi restaurado", restore.Message);
        return "; o valor anterior não pôde ser restaurado.";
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
            {
                AppLogger.Warning("Falha ao gravar DisableDeleteNotify", write.Message);
                return new TweakResult(false, "O TRIM não foi ativado: o Windows não aceitou a gravação da configuração.");
            }

            var command = await ProcessRunner.RunCommandAsync("fsutil.exe", "behavior set DisableDeleteNotify 0", elevated: true, timeoutMs: 3000);
            if (!command.Success)
            {
                var restored = RestoreAfterFailure(path, "DisableDeleteNotify", original);
                AppLogger.Warning("fsutil recusou DisableDeleteNotify 0", command.FriendlyMessage);
                return new TweakResult(false, "O Windows recusou a ativação do TRIM" + restored);
            }

            var verified = RegistryService.ReadDword(Registry.LocalMachine, path, "DisableDeleteNotify");
            if (verified != 0)
            {
                var restored = RestoreAfterFailure(path, "DisableDeleteNotify", original);
                AppLogger.Warning("Verificação do TRIM falhou", $"DisableDeleteNotify={verified?.ToString() ?? "ausente"}");
                return new TweakResult(false, "O Windows não confirmou a ativação do TRIM" + restored);
            }

            return new TweakResult(true, "TRIM ativado e conferido no Windows.");
        }
        catch (Exception ex)
        {
            return new TweakResult(false, $"O TRIM não foi ativado: {ex.Message}");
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
            if (res.Success) return new TweakResult(true, $"TRIM concluído na unidade {target}.");
            AppLogger.Warning($"defrag {target} /L falhou", res.FriendlyMessage);
            return new TweakResult(false, $"O TRIM da unidade {target} não foi concluído.");
        }
        catch (Exception ex)
        {
            return new TweakResult(false, $"A unidade não foi otimizada: {ex.Message}");
        }
    }

    public async Task<TweakResult> SetNtfsLastAccessAsync(bool disable = true)
    {
        const string path = @"SYSTEM\CurrentControlSet\Control\FileSystem";
        const string valueName = "NtfsDisableLastAccessUpdate";
        try
        {
            ProcessRunner.EnsureAdministrator();
            // 1 desativa o registro de acesso e deixa a decisão com o usuário. Ao desfazer volta o
            // padrão do Windows desde o 10 1803, 2, em que o próprio Windows decide por volume; 0
            // ligaria o registro em todos os volumes, o que não era o padrão.
            var value = disable ? 1 : 2;
            var original = RegistryService.ReadDword(Registry.LocalMachine, path, valueName);
            var write = RegistryService.SetDword(Registry.LocalMachine, path, valueName, value);
            if (!write.Success)
            {
                AppLogger.Warning($"Falha ao gravar {valueName}", write.Message);
                return new TweakResult(false, "O registro de último acesso não foi alterado: o Windows não aceitou a gravação.");
            }

            var command = await ProcessRunner.RunCommandAsync("fsutil.exe", $"behavior set disablelastaccess {value}", elevated: true, timeoutMs: 3000);
            if (!command.Success)
            {
                var restored = RestoreAfterFailure(path, valueName, original);
                AppLogger.Warning($"fsutil recusou disablelastaccess {value}", command.FriendlyMessage);
                return new TweakResult(false, "O Windows recusou a alteração do registro de último acesso" + restored);
            }

            // O fsutil regrava o valor com a marca no bit alto; a conferência olha só o modo e o estado.
            var verified = RegistryService.ReadDword(Registry.LocalMachine, path, valueName);
            if (verified is null || (verified.Value & 3) != value)
            {
                var restored = RestoreAfterFailure(path, valueName, original);
                AppLogger.Warning($"Verificação de {valueName} falhou", $"{valueName}={verified?.ToString() ?? "ausente"}");
                return new TweakResult(false, "O Windows não confirmou a alteração do registro de último acesso" + restored);
            }

            return new TweakResult(true, disable
                ? "Registro de último acesso desativado e conferido no Windows."
                : "Registro de último acesso de volta ao padrão do Windows.");
        }
        catch (Exception ex)
        {
            return new TweakResult(false, $"O registro de último acesso não foi alterado: {ex.Message}");
        }
    }

    public async Task<TweakResult> SetNtfs8dot3Async(bool disable = true)
    {
        const string path = @"SYSTEM\CurrentControlSet\Control\FileSystem";
        const string valueName = "NtfsDisable8dot3NameCreation";
        try
        {
            ProcessRunner.EnsureAdministrator();
            // 1 desativa em todos os volumes. Ao desfazer volta o padrão do Windows, 2, em que
            // cada volume decide; 0 forçaria os nomes curtos até onde o Windows não os cria.
            var value = disable ? 1 : 2;
            var original = RegistryService.ReadDword(Registry.LocalMachine, path, valueName);
            var write = RegistryService.SetDword(Registry.LocalMachine, path, valueName, value);
            if (!write.Success)
            {
                AppLogger.Warning($"Falha ao gravar {valueName}", write.Message);
                return new TweakResult(false, "Os nomes curtos 8.3 não foram alterados: o Windows não aceitou a gravação.");
            }

            var command = await ProcessRunner.RunCommandAsync("fsutil.exe", $"behavior set disable8dot3 {value}", elevated: true, timeoutMs: 3000);
            if (!command.Success)
            {
                var restored = RestoreAfterFailure(path, valueName, original);
                AppLogger.Warning($"fsutil recusou disable8dot3 {value}", command.FriendlyMessage);
                return new TweakResult(false, "O Windows recusou a alteração dos nomes curtos 8.3" + restored);
            }

            if (RegistryService.ReadDword(Registry.LocalMachine, path, valueName) != value)
            {
                var restored = RestoreAfterFailure(path, valueName, original);
                AppLogger.Warning($"Verificação de {valueName} falhou");
                return new TweakResult(false, "O Windows não confirmou a alteração dos nomes curtos 8.3" + restored);
            }

            return new TweakResult(true, disable
                ? "Nomes curtos 8.3 desativados e conferidos no Windows."
                : "Nomes curtos 8.3 de volta ao padrão do Windows.");
        }
        catch (Exception ex)
        {
            return new TweakResult(false, $"Os nomes curtos 8.3 não foram alterados: {ex.Message}");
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
            if (!write.Success)
            {
                AppLogger.Warning($"Falha ao gravar {valueName}", write.Message);
                return new TweakResult(false, "A reserva de armazenamento não foi alterada: o Windows não aceitou a gravação.");
            }

            // O DISM é o caminho documentado pela Microsoft, do Windows 10 2004 em diante.
            var state = disable ? "Disabled" : "Enabled";
            var command = await ProcessRunner.RunCommandAsync("DISM.exe", $"/Online /English /Set-ReservedStorageState /State:{state}", elevated: true, timeoutMs: 120_000);
            if (!command.Success)
            {
                var restored = RestoreAfterFailure(path, valueName, original);
                AppLogger.Warning($"DISM recusou /Set-ReservedStorageState /State:{state}", command.FriendlyMessage);
                return new TweakResult(false, command.Combined.Contains("reserved storage is in use", StringComparison.OrdinalIgnoreCase)
                    ? "O Windows está usando a reserva agora, em geral por causa de uma atualização. Tente de novo depois de reiniciar."
                    : "O Windows recusou a alteração da reserva de armazenamento" + restored);
            }

            if (RegistryService.ReadDword(Registry.LocalMachine, path, valueName) != value)
            {
                var restored = RestoreAfterFailure(path, valueName, original);
                AppLogger.Warning($"Verificação de {valueName} falhou");
                return new TweakResult(false, "O Windows não confirmou a alteração da reserva de armazenamento" + restored);
            }

            return new TweakResult(true, disable
                ? "Reserva de armazenamento desativada e conferida no Windows."
                : "Reserva de armazenamento reativada e conferida no Windows.");
        }
        catch (Exception ex)
        {
            return new TweakResult(false, $"A reserva de armazenamento não foi alterada: {ex.Message}");
        }
    }
}
