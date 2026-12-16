using System;
using System.Collections.Generic;
using System.IO;
using System.Management;
using System.Text.Json;
using Microsoft.Win32;

namespace DlrowOptimizer;

/// <summary>
/// Informações de um dispositivo PCI compatível com MSI (Message Signaled Interrupts).
/// </summary>
public sealed record PciMsiDevice(
    string DeviceId,
    string DeviceDesc,
    string DeviceClass,
    bool MsiSupported,
    int DevicePriority,
    string RegistryPath);

/// <summary>
/// Como um dispositivo PCI presente entrega interrupções, para leitura na tela.
/// <see cref="State"/> é "Ativado", "Desativado" ou "Definido pelo driver".
/// </summary>
public sealed record MsiDeviceReading(string Name, string Kind, string State);

/// <summary>
/// Serviço de Gerenciamento de Interrupções de Hardware (MSI Mode & IRQ Priority).
/// Converte placas de vídeo e rede de interrupções clássicas (Line-based IRQ) para MSI-X de baixa latência
/// e calibra a prioridade de fila de interrupção (DevicePriority: High).
/// </summary>
public sealed class MsiInterruptService
{
    private const string PciEnumPath = @"SYSTEM\CurrentControlSet\Enum\PCI";

    private static string BackupFilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "DlrowOptimizer",
        "msi-interrupt-backup.json");

    /// <summary>
    /// Lê as placas de vídeo e de rede PCI que estão no computador agora e o que o Registro
    /// declara sobre MSI em cada uma. O valor MSISupported fica em
    /// <c>Device Parameters\Interrupt Management\MessageSignaledInterruptProperties</c>; quando
    /// a chave não existe, quem decide é o arquivo INF do driver. Só leitura.
    /// </summary>
    public static IReadOnlyList<MsiDeviceReading> ReadPresentDevices()
    {
        var readings = new List<MsiDeviceReading>();

        // O WMI lista só o que está presente; o Registro guarda também o que já foi removido.
        using var searcher = new ManagementObjectSearcher(
            "SELECT Name, PNPDeviceID, PNPClass FROM Win32_PnPEntity WHERE PNPClass = 'Display' OR PNPClass = 'Net'");
        foreach (ManagementObject device in searcher.Get())
        {
            using (device)
            {
                var id = Convert.ToString(device["PNPDeviceID"]) ?? string.Empty;
                if (!id.StartsWith(@"PCI\", StringComparison.OrdinalIgnoreCase)) continue;

                var name = Convert.ToString(device["Name"]);
                var kind = string.Equals(Convert.ToString(device["PNPClass"]), "Display", StringComparison.OrdinalIgnoreCase)
                    ? "Placa de vídeo"
                    : "Placa de rede";
                readings.Add(new MsiDeviceReading(string.IsNullOrWhiteSpace(name) ? id : name.Trim(), kind, ReadMsiState(id)));
            }
        }

        return readings
            .OrderBy(reading => reading.Kind == "Placa de vídeo" ? 0 : 1)
            .ThenBy(reading => reading.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    private static string ReadMsiState(string pnpDeviceId)
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(
                $@"SYSTEM\CurrentControlSet\Enum\{pnpDeviceId}\Device Parameters\Interrupt Management\MessageSignaledInterruptProperties",
                writable: false);
            return key?.GetValue("MSISupported") switch
            {
                int value => value == 1 ? "Ativado" : "Desativado",
                _ => "Definido pelo driver"
            };
        }
        catch (Exception exception) when (exception is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            return "Sem acesso à chave";
        }
    }

    /// <summary>
    /// Enumera dispositivos PCI essenciais para jogos (GPU e Placas de Rede).
    /// </summary>
    public static List<PciMsiDevice> ScanPciDevices()
    {
        var devices = new List<PciMsiDevice>();

        try
        {
            using var pciKey = Registry.LocalMachine.OpenSubKey(PciEnumPath, writable: false);
            if (pciKey == null) return devices;

            foreach (var hardwareKeyName in pciKey.GetSubKeyNames())
            {
                using var hardwareKey = pciKey.OpenSubKey(hardwareKeyName, writable: false);
                if (hardwareKey == null) continue;

                foreach (var instanceKeyName in hardwareKey.GetSubKeyNames())
                {
                    using var instanceKey = hardwareKey.OpenSubKey(instanceKeyName, writable: false);
                    if (instanceKey == null) continue;

                    string deviceDesc = instanceKey.GetValue("DeviceDesc")?.ToString() ?? "";
                    string deviceClass = instanceKey.GetValue("Class")?.ToString() ?? "";

                    // Limpar strings como "@oem.inf,%nvidia%;NVIDIA GeForce..."
                    if (deviceDesc.Contains(';'))
                        deviceDesc = deviceDesc.Substring(deviceDesc.LastIndexOf(';') + 1);

                    // Filtrar apenas adaptadores de vídeo (Display) e rede (Net)
                    bool isGpu = deviceClass.Equals("Display", StringComparison.OrdinalIgnoreCase);
                    bool isNet = deviceClass.Equals("Net", StringComparison.OrdinalIgnoreCase);

                    if (!isGpu && !isNet) continue;

                    string subPath = $@"SYSTEM\CurrentControlSet\Enum\PCI\{hardwareKeyName}\{instanceKeyName}\Device Parameters\Interrupt Management\MessageSignaledInterruptProperties";

                    bool msiSupported = false;
                    int priority = 0; // 0 = Undefined, 1 = Low, 2 = Normal, 3 = High

                    using var msiKey = Registry.LocalMachine.OpenSubKey(subPath, writable: false);
                    if (msiKey != null)
                    {
                        var msiVal = msiKey.GetValue("MSISupported");
                        if (msiVal != null && int.TryParse(msiVal.ToString(), out int val))
                            msiSupported = val == 1;

                        var prioVal = msiKey.GetValue("DevicePriority");
                        if (prioVal != null && int.TryParse(prioVal.ToString(), out int p))
                            priority = p;
                    }

                    devices.Add(new PciMsiDevice(
                        DeviceId: $"{hardwareKeyName}\\{instanceKeyName}",
                        DeviceDesc: string.IsNullOrWhiteSpace(deviceDesc) ? hardwareKeyName : deviceDesc,
                        DeviceClass: isGpu ? "GPU (Vídeo)" : "NIC (Rede)",
                        MsiSupported: msiSupported,
                        DevicePriority: priority,
                        RegistryPath: subPath
                    ));
                }
            }
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"Erro ao varrer dispositivos PCI para MSI: {ex.Message}");
        }

        return devices;
    }

    /// <summary>
    /// Ativa o modo MSI e define a prioridade de interrupção (High) com backup automático de segurança.
    /// </summary>
    public static (bool Success, string Message) EnableMsiMode(PciMsiDevice device, bool enableMsi, int priority = 3)
    {
        try
        {
            ProcessRunner.EnsureAdministrator();

            // Salvar estado original para rollback
            SaveBackup(device);

            using var subKey = Registry.LocalMachine.CreateSubKey(device.RegistryPath, writable: true);
            if (subKey == null)
            {
                return (false, "Não foi possível abrir a chave do registro do dispositivo. Requer permissão de Administrador.");
            }

            subKey.SetValue("MSISupported", enableMsi ? 1 : 0, RegistryValueKind.DWord);

            if (enableMsi && priority > 0)
            {
                subKey.SetValue("DevicePriority", priority, RegistryValueKind.DWord);
            }
            else if (!enableMsi)
            {
                // Se desativar, remover a prioridade ou resetar
                try { subKey.DeleteValue("DevicePriority", throwOnMissingValue: false); } catch { }
            }

            string prioName = priority == 3 ? "Alta (High)" : priority == 2 ? "Normal" : "Padrão";
            return (true, $"Modo MSI {(enableMsi ? "ativado com prioridade " + prioName : "desativado")} para {device.DeviceDesc}.");
        }
        catch (Exception ex)
        {
            return (false, $"Falha ao configurar modo MSI: {ex.Message}");
        }
    }

    private static void SaveBackup(PciMsiDevice device)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(BackupFilePath)!);
            var backupData = new Dictionary<string, (bool Msi, int Priority)>();

            if (File.Exists(BackupFilePath))
            {
                var existing = File.ReadAllText(BackupFilePath);
                var loaded = JsonSerializer.Deserialize<Dictionary<string, (bool Msi, int Priority)>>(existing);
                if (loaded != null) backupData = loaded;
            }

            if (!backupData.ContainsKey(device.DeviceId))
            {
                backupData[device.DeviceId] = (device.MsiSupported, device.DevicePriority);
                File.WriteAllText(BackupFilePath, JsonSerializer.Serialize(backupData, new JsonSerializerOptions { WriteIndented = true }));
            }
        }
        catch { }
    }
}
