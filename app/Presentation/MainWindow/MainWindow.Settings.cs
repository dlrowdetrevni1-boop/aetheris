using System.IO;
using System.Management;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls.Primitives;

namespace DlrowOptimizer;

public sealed class DlrowUserPreferences
{
    public bool ShowNotifications { get; set; } = true;

    /// <summary>Retomar o acompanhamento de jogos (Engenharia Pro) quando o Aetheris abrir.</summary>
    public bool WatchGames { get; set; }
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

/// <summary>
/// Perfil e ajustes: as duas preferências do Aetheris, a leitura da ativação do Windows e os
/// dados do próprio aplicativo. As preferências valem assim que o interruptor muda.
/// </summary>
public partial class MainWindow
{
    private sealed record WindowsLicenseReading(string Status, string Edition, string Channel, string ProductKey, string? SupportNote);

    private bool _synchronizingSettingsUi;

    private bool _logonLaunchBusy;

    private static string AppDataFolder => UserPreferencesStore.Folder;

    /// <summary>Preenche a tela e relê do Windows o que depende dele.</summary>
    private async Task ShowSettingsPageAsync()
    {
        SettingsProfileName.Text = Environment.UserName;
        SettingsProfileMachine.Text = Environment.MachineName;
        SettingsAppVersionText.Text = typeof(MainWindow).Assembly.GetName().Version?.ToString(3) ?? "Desconhecida";
        SettingsAdminText.Text = ProcessRunner.IsAdministrator() ? "Administrador" : "Usuário padrão";
        SettingsRuntimeText.Text = $".NET {Environment.Version}, processo de {(Environment.Is64BitProcess ? "64" : "32")} bits";
        SettingsLogsPathText.Text = $"Um arquivo por dia com o que o Aetheris fez e os erros que encontrou. Fica em {AppLogger.FolderPath}";
        SettingsDataPathText.Text = $"Preferências, relatórios de diagnóstico e o registro de alterações no Registro. Fica em {AppDataFolder}";

        _synchronizingSettingsUi = true;
        SettingsNotificationsToggle.IsChecked = UserPreferencesStore.Load().ShowNotifications;
        _synchronizingSettingsUi = false;
        SetRowState(SettingsNotificationsState, SettingsNotificationsToggle.IsChecked == true);

        await Task.WhenAll(RefreshLogonLaunchAsync(), RefreshWindowsActivationAsync());
    }

    private async void RefreshSettings_Click(object sender, RoutedEventArgs e)
    {
        await ShowSettingsPageAsync();
        SetStatus("Perfil e ajustes atualizados");
    }

    private void SettingsNotifications_Changed(object sender, RoutedEventArgs e)
    {
        if (_synchronizingSettingsUi || sender is not ToggleButton toggle) return;
        var enabled = toggle.IsChecked == true;
        try
        {
            var preferences = UserPreferencesStore.Load();
            preferences.ShowNotifications = enabled;
            UserPreferencesStore.Save(preferences);
            SetRowState(SettingsNotificationsState, enabled);
            // Ao ligar, o próprio aviso aparece: é a amostra do que a opção controla.
            Notify(enabled ? "Avisos flutuantes ativados." : "Avisos flutuantes desativados.", floating: enabled);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            AppLogger.Error("Falha ao salvar as preferências.", exception);
            _synchronizingSettingsUi = true;
            toggle.IsChecked = !enabled;
            _synchronizingSettingsUi = false;
            SetRowState(SettingsNotificationsState, !enabled);
            SetStatus("A preferência não foi salva. O registro do Aetheris tem os detalhes.");
        }
    }

    /// <summary>
    /// Lê do Agendador de Tarefas se o Aetheris abre ao entrar no Windows. Uma escolha feita
    /// numa versão anterior, gravada onde o Windows a ignorava, é levada para a tarefa.
    /// </summary>
    private async Task RefreshLogonLaunchAsync()
    {
        // Uma alteração em andamento termina mostrando o estado que ela mesma conferiu.
        if (_logonLaunchBusy) return;
        _logonLaunchBusy = true;
        try
        {
            SettingsLogonToggle.IsEnabled = false;
            SettingsLogonState.Text = "Verificando";
            AutomationProperties.SetName(SettingsLogonState, "Verificando");
            var enabled = await LogonLaunchService.IsEnabledAsync();
            // Só uma leitura que respondeu "desativado" leva a escolha antiga para a tarefa.
            if (enabled == false && LogonLaunchService.HasLegacyRunValue())
                enabled = (await LogonLaunchService.SetEnabledAsync(true)).Enabled;
            ShowLogonLaunchState(enabled);
        }
        finally
        {
            _logonLaunchBusy = false;
        }
    }

    /// <summary>Sem leitura, o interruptor fica onde está e continua usável; a palavra ao lado não afirma nada.</summary>
    private void ShowLogonLaunchState(bool? enabled)
    {
        SettingsLogonToggle.IsEnabled = true;
        if (enabled is not { } value)
        {
            SettingsLogonState.Text = "Estado não lido";
            AutomationProperties.SetName(SettingsLogonState, SettingsLogonState.Text);
            return;
        }
        _synchronizingSettingsUi = true;
        SettingsLogonToggle.IsChecked = value;
        _synchronizingSettingsUi = false;
        SetRowState(SettingsLogonState, value);
    }

    private void ShowLogonLaunchUnconfirmed(ToggleButton toggle, bool requested)
    {
        _synchronizingSettingsUi = true;
        toggle.IsChecked = !requested;
        _synchronizingSettingsUi = false;
        ShowLogonLaunchState(null);
    }

    private async void SettingsLogonLaunch_Changed(object sender, RoutedEventArgs e)
    {
        if (_synchronizingSettingsUi || sender is not ToggleButton toggle) return;
        var enable = toggle.IsChecked == true;
        _logonLaunchBusy = true;
        toggle.IsEnabled = false;
        SetRowBusy(SettingsLogonState, enable);
        try
        {
            var result = await LogonLaunchService.SetEnabledAsync(enable);
            // Sem releitura, o interruptor volta para o último estado lido: a alteração não foi confirmada.
            if (result.Enabled is null) ShowLogonLaunchUnconfirmed(toggle, enable);
            else ShowLogonLaunchState(result.Enabled);
            Notify(result.Message, !result.Success);
            if (result.Success) AppLogger.Info("Início com o Windows alterado.", new { result.Enabled });
        }
        catch (Exception exception)
        {
            AppLogger.Error("Falha ao alterar o início com o Windows.", exception);
            ShowLogonLaunchUnconfirmed(toggle, enable);
            Notify("A alteração do início com o Windows não foi concluída.", true);
        }
        finally
        {
            _logonLaunchBusy = false;
        }
    }

    private async Task RefreshWindowsActivationAsync()
    {
        WindowsActivationStatusText.Text = "Lendo";
        try
        {
            var reading = await Task.Run(ReadWindowsLicense);
            WindowsActivationStatusText.Text = reading.Status;
            WindowsEditionText.Text = reading.Edition;
            WindowsLicenseChannelText.Text = reading.Channel;
            WindowsPartialKeyText.Text = reading.ProductKey;
            WindowsSupportStatusText.Text = reading.SupportNote ?? string.Empty;
            WindowsSupportNotice.Visibility = reading.SupportNote is null ? Visibility.Collapsed : Visibility.Visible;
        }
        catch (Exception exception)
        {
            AppLogger.Warning("A leitura da licença do Windows falhou.", exception.Message);
            WindowsActivationStatusText.Text = "O Windows não informou";
            WindowsEditionText.Text = "Indisponível";
            WindowsLicenseChannelText.Text = "Indisponível";
            WindowsPartialKeyText.Text = "Indisponível";
            WindowsSupportNotice.Visibility = Visibility.Collapsed;
        }
    }

    /// <summary>
    /// Lê a edição e a licença do Windows pelo WMI. Só consulta: nenhuma chave é gravada e o
    /// que aparece da chave do produto são os cinco caracteres finais que o Windows expõe.
    /// </summary>
    private static WindowsLicenseReading ReadWindowsLicense()
    {
        var edition = "Indisponível";
        try
        {
            using var systems = new ManagementObjectSearcher("SELECT Caption FROM Win32_OperatingSystem");
            foreach (ManagementObject system in systems.Get())
            {
                using (system)
                {
                    if (Convert.ToString(system["Caption"]) is { Length: > 0 } caption) edition = caption.Trim();
                }
                break;
            }
        }
        catch (Exception exception) when (exception is ManagementException or System.Runtime.InteropServices.COMException or UnauthorizedAccessException)
        {
            AppLogger.Warning("A edição do Windows não foi lida pelo WMI.", exception.Message);
        }

        // Identificador fixo do Windows entre os produtos do serviço de licenciamento.
        const string windowsApplicationId = "55c92734-d682-4d71-983e-d6ec3f16059f";
        var status = "O Windows não informou";
        var channel = "Não identificado";
        var productKey = "Indisponível";
        try
        {
            using var searcher = new ManagementObjectSearcher(
                "SELECT Name, Description, LicenseStatus, PartialProductKey, ApplicationID FROM SoftwareLicensingProduct WHERE PartialProductKey IS NOT NULL");
            var licenses = new List<(int State, string Name, string Description, string Key)>();
            foreach (ManagementObject product in searcher.Get())
            {
                using (product)
                {
                    if (!string.Equals(Convert.ToString(product["ApplicationID"]), windowsApplicationId, StringComparison.OrdinalIgnoreCase)) continue;
                    licenses.Add((
                        Convert.ToInt32(product["LicenseStatus"] ?? 0),
                        Convert.ToString(product["Name"]) ?? string.Empty,
                        Convert.ToString(product["Description"]) ?? string.Empty,
                        Convert.ToString(product["PartialProductKey"]) ?? string.Empty));
                }
            }

            if (licenses.Count > 0)
            {
                var license = licenses.OrderByDescending(item => item.State == 1).First();
                status = license.State switch
                {
                    1 => "Ativado",
                    0 => "Sem licença",
                    2 => "Período inicial de tolerância",
                    3 => "Período de tolerância depois de expirar",
                    4 => "Período de tolerância, cópia não genuína",
                    5 => "Ativação necessária",
                    6 => "Período de tolerância estendido",
                    _ => $"Estado {license.State}, não reconhecido"
                };
                channel = DescribeLicenseChannel(string.IsNullOrWhiteSpace(license.Description) ? license.Name : license.Description);
                if (license.Key.Length > 0) productKey = $"Termina em {license.Key}";
            }
        }
        catch (Exception exception) when (exception is ManagementException or System.Runtime.InteropServices.COMException or UnauthorizedAccessException)
        {
            AppLogger.Warning("A licença do Windows não foi lida pelo WMI.", exception.Message);
        }

        var support = edition.Contains("Windows 10", StringComparison.OrdinalIgnoreCase)
            ? "O suporte ao Windows 10 terminou em 14/10/2025. As edições LTSC e o programa de atualizações estendidas (ESU) têm prazos próprios."
            : null;
        return new WindowsLicenseReading(status, edition, channel, productKey, support);
    }

    /// <summary>
    /// O Windows descreve a licença como "Windows(R) Operating System, RETAIL channel". O canal
    /// conhecido sai em português; um que não esteja na lista sai como o Windows escreveu.
    /// </summary>
    private static string DescribeLicenseChannel(string description)
    {
        if (description.Contains("VOLUME_KMSCLIENT", StringComparison.OrdinalIgnoreCase)) return "Volume, ativada por um servidor KMS";
        if (description.Contains("VOLUME_MAK", StringComparison.OrdinalIgnoreCase)) return "Volume, chave de ativação múltipla (MAK)";
        if (description.Contains("OEM_DM", StringComparison.OrdinalIgnoreCase)) return "OEM, chave gravada no firmware do computador";
        if (description.Contains("OEM", StringComparison.OrdinalIgnoreCase)) return "OEM, do fabricante do computador";
        if (description.Contains("RETAIL", StringComparison.OrdinalIgnoreCase)) return "Varejo";
        return description.Trim().Length == 0 ? "Não identificado" : description.Trim();
    }

    private void OpenLogsFolder_Click(object sender, RoutedEventArgs e) => OpenFolder(AppLogger.FolderPath);

    private void OpenDataFolder_Click(object sender, RoutedEventArgs e) => OpenFolder(AppDataFolder);

    private void OpenFolder(string folder)
    {
        try
        {
            Directory.CreateDirectory(folder);
            OpenUri(folder);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            AppLogger.Warning("A pasta não pôde ser aberta", exception.Message);
            Notify("O Windows não abriu a pasta.", true);
        }
    }
}
