using System.Diagnostics;
using System.IO;
using System.Management;
using System.Reflection;
using System.Security.Principal;
using System.Text.Json;
using Microsoft.Win32;

namespace DlrowOptimizer;

public sealed class DlrowUserPreferences
{
    public bool ShowNotifications { get; set; } = true;
    public bool LaunchAtStartup { get; set; }
}

public static class UserPreferencesStore
{
    private static readonly object Sync = new();
    private static DlrowUserPreferences? _current;
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    public static string Folder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DlrowOptimizer");
    public static string FilePath => Path.Combine(Folder, "settings.json");
    public static DlrowUserPreferences Current { get { lock (Sync) return _current ??= LoadCore(); } }

    public static DlrowUserPreferences Load()
    {
        lock (Sync) return _current = LoadCore();
    }

    public static void Save(DlrowUserPreferences preferences)
    {
        ArgumentNullException.ThrowIfNull(preferences);
        lock (Sync)
        {
            Directory.CreateDirectory(Folder);
            var temp = FilePath + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(preferences, JsonOptions));
            File.Move(temp, FilePath, overwrite: true);
            _current = preferences;
        }
    }

    private static DlrowUserPreferences LoadCore()
    {
        try
        {
            if (!File.Exists(FilePath)) return new DlrowUserPreferences();
            return JsonSerializer.Deserialize<DlrowUserPreferences>(File.ReadAllText(FilePath)) ?? new DlrowUserPreferences();
        }
        catch (Exception ex)
        {
            AppLogger.Warning("Não foi possível carregar as preferências locais; usando padrões.", ex.Message);
            return new DlrowUserPreferences();
        }
    }
}

public partial class MainWindow
{
    private const string StartupRunPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string StartupValueName = "DlrowOptimizer";

    private void LoadUserSettingsUi()
    {
        var prefs = UserPreferencesStore.Load();
        SettingsProfileName.Text = Environment.UserName;
        SettingsProfileMachine.Text = Environment.MachineName;
        ShowNotificationsCheckBox.IsChecked = prefs.ShowNotifications;
        LaunchAtStartupCheckBox.IsChecked = IsStartupEnabled();
        SettingsAppVersionText.Text = $"Versão: {Assembly.GetExecutingAssembly().GetName().Version?.ToString() ?? "desconhecida"}";
        SettingsRuntimeText.Text = $".NET: {Environment.Version} | Processo: {(Environment.Is64BitProcess ? "64 bits" : "32 bits")}";
        SettingsAdminText.Text = $"Permissões: {(IsAdministrator() ? "Administrador" : "usuário padrão")}";
        SettingsDataPathText.Text = $"Preferências: {UserPreferencesStore.FilePath}\nLogs: {Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "dlrow Optimizer", "logs")}";
        SettingsSaveStatus.Text = "Preferências armazenadas localmente.";
    }

    private static bool IsStartupEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(StartupRunPath);
            var value = key?.GetValue(StartupValueName)?.ToString();
            return !string.IsNullOrWhiteSpace(value) &&
                   value.Contains(Environment.ProcessPath ?? "Aetheris.exe", StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    }

    private static bool IsAdministrator()
    {
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch { return false; }
    }

    private void SaveUserSettings_Click(object sender, System.Windows.RoutedEventArgs e)
    {
        try
        {
            var prefs = new DlrowUserPreferences
            {
                ShowNotifications = ShowNotificationsCheckBox.IsChecked == true,
                LaunchAtStartup = LaunchAtStartupCheckBox.IsChecked == true
            };
            SetStartupEnabled(prefs.LaunchAtStartup);
            UserPreferencesStore.Save(prefs);
            SettingsSaveStatus.Text = $"Preferências salvas em {UserPreferencesStore.FilePath}";
            _toastManager.Show("Preferências salvas.");
            AppLogger.Info("Preferências locais atualizadas.", new { prefs.ShowNotifications, prefs.LaunchAtStartup });
        }
        catch (Exception ex)
        {
            SettingsSaveStatus.Text = $"Não foi possível salvar: {ex.Message}";
            AppLogger.Error("Falha ao salvar preferências locais.", ex);
            _toastManager.Show("Não foi possível salvar as preferências.", true);
        }
    }

    private void ResetUserSettings_Click(object sender, System.Windows.RoutedEventArgs e)
    {
        ShowNotificationsCheckBox.IsChecked = true;
        LaunchAtStartupCheckBox.IsChecked = false;
        SaveUserSettings_Click(sender, e);
    }

    private static void SetStartupEnabled(bool enabled)
    {
        using var key = Registry.CurrentUser.CreateSubKey(StartupRunPath, writable: true)
            ?? throw new InvalidOperationException("Não foi possível acessar a inicialização do usuário.");
        if (enabled)
        {
            var executable = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(executable) || !File.Exists(executable))
                throw new InvalidOperationException("O caminho do executável não foi encontrado; a inicialização não foi alterada.");
            key.SetValue(StartupValueName, $"\"{executable}\"");
        }
        else
        {
            var existing = key.GetValue(StartupValueName)?.ToString();
            var executable = Environment.ProcessPath;
            if (!string.IsNullOrWhiteSpace(existing) &&
                !string.IsNullOrWhiteSpace(executable) &&
                existing.Contains(executable, StringComparison.OrdinalIgnoreCase))
                key.DeleteValue(StartupValueName, throwOnMissingValue: false);
        }
    }

    private void OpenWindowsActivation_Click(object sender, System.Windows.RoutedEventArgs e)
    {
        try { Process.Start(new ProcessStartInfo("ms-settings:activation") { UseShellExecute = true }); }
        catch (Exception ex) { _toastManager.Show($"Não foi possível abrir as configurações oficiais: {ex.Message}", true); }
    }

    private async void RefreshWindowsActivation_Click(object sender, System.Windows.RoutedEventArgs e) =>
        await RefreshWindowsActivationAsync();

    private async Task RefreshWindowsActivationAsync()
    {
        WindowsActivationStatusText.Text = "Status da ativação: consultando...";
        try
        {
            var result = await Task.Run(ReadWindowsLicense);
            WindowsActivationStatusText.Text = result.Status;
            WindowsEditionText.Text = $"Edição do Windows: {result.Edition}";
            WindowsLicenseChannelText.Text = $"Canal da licença: {result.Channel}";
            WindowsPartialKeyText.Text = $"Chave parcial: {result.PartialKey}";
            WindowsSupportStatusText.Text = result.SupportNote;
        }
        catch (Exception ex)
        {
            WindowsActivationStatusText.Text = "Status da ativação: não foi possível consultar";
            WindowsEditionText.Text = "Edição do Windows: indisponível";
            WindowsLicenseChannelText.Text = "Canal da licença: indisponível";
            WindowsPartialKeyText.Text = "Chave parcial: não exibida";
            WindowsSupportStatusText.Text = "Abra as configurações oficiais de ativação para conferir o estado. Nenhuma alteração foi realizada.";
            AppLogger.Warning("Consulta de licença do Windows falhou.", ex.Message);
        }
    }

    private static (string Status, string Edition, string Channel, string PartialKey, string SupportNote) ReadWindowsLicense()
    {
        var edition = "indisponível";
        var version = "";
        try
        {
            using var osSearcher = new ManagementObjectSearcher("SELECT Caption, Version FROM Win32_OperatingSystem");
            foreach (ManagementObject os in osSearcher.Get())
            {
                edition = Convert.ToString(os["Caption"]) ?? edition;
                version = Convert.ToString(os["Version"]) ?? "";
                os.Dispose();
                break;
            }
        }
        catch { }

        const string windowsApplicationId = "55c92734-d682-4d71-983e-d6ec3f16059f";
        var status = "Não foi possível determinar";
        var channel = "não identificado";
        var partialKey = "não disponível";
        try
        {
            using var searcher = new ManagementObjectSearcher(
                "SELECT Name, Description, LicenseStatus, PartialProductKey, ApplicationID FROM SoftwareLicensingProduct WHERE PartialProductKey IS NOT NULL");
            var licenses = new List<(int State, string Name, string Description, string Key)>();
            foreach (ManagementObject product in searcher.Get())
            {
                using (product)
                {
                    var appId = Convert.ToString(product["ApplicationID"]);
                    if (!string.Equals(appId, windowsApplicationId, StringComparison.OrdinalIgnoreCase)) continue;
                    licenses.Add((
                        Convert.ToInt32(product["LicenseStatus"] ?? 0),
                        Convert.ToString(product["Name"]) ?? "",
                        Convert.ToString(product["Description"]) ?? "",
                        Convert.ToString(product["PartialProductKey"]) ?? ""));
                }
            }
            var license = licenses.OrderByDescending(x => x.State == 1).FirstOrDefault();
            if (license != default)
            {
                status = license.State switch
                {
                    1 => "Ativado",
                    0 => "Não licenciado ou sem ativação confirmada",
                    2 => "Período de tolerância inicial",
                    3 => "Período de tolerância após expiração",
                    4 => "Estado de licença não genuína",
                    5 => "Ativação necessária / modo de notificação",
                    6 => "Período de tolerância estendido",
                    _ => $"Estado de licença não reconhecido ({license.State})"
                };
                channel = string.IsNullOrWhiteSpace(license.Description) ? license.Name : license.Description;
                partialKey = string.IsNullOrWhiteSpace(license.Key) ? "não disponível" : $"termina em {license.Key[^Math.Min(5, license.Key.Length)..]}";
            }
        }
        catch { status = "Consulta de licenciamento indisponível"; }

        var support = edition.Contains("Windows 10", StringComparison.OrdinalIgnoreCase)
            ? "O suporte padrão do Windows 10 terminou em 14/10/2025. LTSC e programas ESU podem ter ciclos diferentes; confira a elegibilidade oficial."
            : edition.Contains("Windows 11", StringComparison.OrdinalIgnoreCase)
                ? "O ciclo de suporte varia conforme a edição e a versão instalada. Confira o ciclo de vida oficial da Microsoft."
                : "Confira o ciclo de vida oficial da edição instalada.";
        if (string.IsNullOrWhiteSpace(version)) support += " A versão exata não foi confirmada.";
        return (status, edition, channel, partialKey, support);
    }

    private void OpenLogsFolder_Click(object sender, System.Windows.RoutedEventArgs e)
    {
        try
        {
            var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "dlrow Optimizer", "logs");
            Directory.CreateDirectory(folder);
            Process.Start(new ProcessStartInfo("explorer.exe", folder) { UseShellExecute = true });
        }
        catch (Exception ex) { _toastManager.Show($"Não foi possível abrir a pasta de logs: {ex.Message}", true); }
    }
}
