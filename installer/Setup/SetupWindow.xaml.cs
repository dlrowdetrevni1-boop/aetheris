using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Windows;
using Forms = System.Windows.Forms;

namespace DlrowOptimizerSetup;

public partial class SetupWindow : Window
{
    private readonly string _defaultInstallPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Aetheris");
    private bool _working;

    public SetupWindow()
    {
        InitializeComponent();
        InstallPathBox.Text = _defaultInstallPath;
        if (Environment.GetCommandLineArgs().Any(argument => argument.Equals("/uninstall", StringComparison.OrdinalIgnoreCase)))
            Loaded += async (_, _) => await UninstallAsync();
    }

    private void BrowseButton_Click(object sender, RoutedEventArgs e)
    {
        using var dialog = new Forms.FolderBrowserDialog
        {
            Description = "Escolha a pasta de instalação do Aetheris",
            UseDescriptionForTitle = true,
            SelectedPath = Directory.Exists(InstallPathBox.Text) ? InstallPathBox.Text : _defaultInstallPath
        };
        if (dialog.ShowDialog() == Forms.DialogResult.OK) InstallPathBox.Text = dialog.SelectedPath;
    }

    private async void InstallButton_Click(object sender, RoutedEventArgs e)
    {
        if (_working) return;
        var target = InstallPathBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(target) || Path.GetPathRoot(target) is null)
        {
            System.Windows.MessageBox.Show("Escolha uma pasta de instalação válida.", "Instalação", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        _working = true;
        InstallButton.IsEnabled = false;
        BrowseButton.IsEnabled = false;
        CancelButton.IsEnabled = false;
        try
        {
            await InstallAsync(target);
            StatusText.Text = "Instalação concluída.";
            DetailText.Text = "O Aetheris foi instalado e os atalhos foram criados conforme sua escolha.";
            InstallProgress.Value = 100;
            System.Windows.MessageBox.Show("O Aetheris foi instalado com sucesso.", "Instalação concluída", MessageBoxButton.OK, MessageBoxImage.Information);
            Close();
        }
        catch (Exception exception)
        {
            StatusText.Text = "A instalação não foi concluída.";
            DetailText.Text = exception.Message;
            System.Windows.MessageBox.Show("Não foi possível concluir a instalação:\n\n" + exception.Message, "Erro de instalação", MessageBoxButton.OK, MessageBoxImage.Error);
            InstallButton.IsEnabled = true;
            BrowseButton.IsEnabled = true;
            CancelButton.IsEnabled = true;
            _working = false;
        }
    }

    private async Task InstallAsync(string target)
    {
        Directory.CreateDirectory(target);
        await StopInstalledProcessesAsync(target);
        var temporaryPayload = Path.Combine(Path.GetTempPath(), "dlrow-optimizer-payload-" + Guid.NewGuid().ToString("N") + ".zip");
        try
        {
            StatusText.Text = "Preparando arquivos...";
            InstallProgress.Value = 10;
            await File.WriteAllBytesAsync(temporaryPayload, SetupPayload.ZipBytes);
            await Task.Run(async () =>
            {
                using var archive = ZipFile.OpenRead(temporaryPayload);
                var root = Path.GetFullPath(target) + Path.DirectorySeparatorChar;
                foreach (var entry in archive.Entries)
                {
                    var relativeName = entry.FullName.Replace('\\', '/');
                    if (relativeName.Equals("app", StringComparison.OrdinalIgnoreCase) || relativeName.Equals("app/", StringComparison.OrdinalIgnoreCase)) continue;
                    if (relativeName.StartsWith("app/", StringComparison.OrdinalIgnoreCase)) relativeName = relativeName[4..];
                    if (string.IsNullOrWhiteSpace(relativeName)) continue;
                    var destination = Path.GetFullPath(Path.Combine(target, relativeName.Replace('/', Path.DirectorySeparatorChar)));
                    if (!destination.StartsWith(root, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("Payload inválido.");
                    if (string.IsNullOrEmpty(entry.Name)) { Directory.CreateDirectory(destination); continue; }
                    Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                    await ExtractEntryWithRetryAsync(entry, destination);
                }
            });
            StatusText.Text = "Criando atalhos e desinstalação...";
            InstallProgress.Value = 75;
            var appExe = Path.Combine(target, "Aetheris.exe");
            if (!File.Exists(appExe)) throw new FileNotFoundException("O executável principal não foi encontrado no payload.", appExe);
            var uninstallExe = Path.Combine(target, "Aetheris-uninstall.exe");
            var setupPath = Environment.ProcessPath ?? throw new InvalidOperationException("Caminho do Setup não identificado.");
            if (!string.Equals(Path.GetFullPath(setupPath), Path.GetFullPath(uninstallExe), StringComparison.OrdinalIgnoreCase)) File.Copy(setupPath, uninstallExe, overwrite: true);
            if (DesktopShortcutCheck.IsChecked == true) CreateShortcut(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "Aetheris.lnk"), appExe, target);
            if (StartMenuShortcutCheck.IsChecked == true)
            {
                var startMenu = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "Aetheris");
                Directory.CreateDirectory(startMenu);
                CreateShortcut(Path.Combine(startMenu, "Aetheris.lnk"), appExe, target);
            }
            using var uninstallKey = Microsoft.Win32.Registry.LocalMachine.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Uninstall\Aetheris", writable: true);
            uninstallKey?.SetValue("DisplayName", "Aetheris");
            uninstallKey?.SetValue("DisplayVersion", "1.5.3");
            uninstallKey?.SetValue("Publisher", "Aetheris");
            uninstallKey?.SetValue("InstallLocation", target);
            uninstallKey?.SetValue("UninstallString", $"\"{uninstallExe}\" /uninstall");
            uninstallKey?.SetValue("DisplayIcon", appExe);
            uninstallKey?.SetValue("NoModify", 1, Microsoft.Win32.RegistryValueKind.DWord);
            uninstallKey?.SetValue("NoRepair", 1, Microsoft.Win32.RegistryValueKind.DWord);
            InstallProgress.Value = 95;
        }
        finally
        {
            try { if (File.Exists(temporaryPayload)) File.Delete(temporaryPayload); } catch { }
        }
    }

    private static async Task StopInstalledProcessesAsync(string target)
    {
        var normalizedTarget = Path.GetFullPath(target).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var currentProcessId = Environment.ProcessId;
        var processes = Process.GetProcesses();
        try
        {
            foreach (var process in processes)
            {
                try
                {
                    if (process.Id == currentProcessId || process.HasExited) continue;
                    string? executablePath = null;
                    try { executablePath = process.MainModule?.FileName; } catch { }
                    if (string.IsNullOrWhiteSpace(executablePath)) continue;
                    var normalizedExecutable = Path.GetFullPath(executablePath);
                    if (!normalizedExecutable.StartsWith(normalizedTarget, StringComparison.OrdinalIgnoreCase)) continue;
                    if (process.CloseMainWindow())
                    {
                        try { if (!process.WaitForExit(5000) && !process.HasExited) process.Kill(entireProcessTree: true); } catch { }
                    }
                    else
                    {
                        try { process.Kill(entireProcessTree: true); } catch { }
                    }
                }
                catch (InvalidOperationException) { }
                catch (System.ComponentModel.Win32Exception) { }
                finally { process.Dispose(); }
            }
        }
        finally
        {
            await WaitForFilesToUnlockAsync(target, TimeSpan.FromSeconds(8));
        }
    }

    private static async Task WaitForFilesToUnlockAsync(string target, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            if (CanWriteProbeFile(target) && CanOpenInstalledBinaries(target)) return;
            await Task.Delay(250);
        }
    }

    private static bool CanOpenInstalledBinaries(string target)
    {
        try
        {
            foreach (var path in Directory.EnumerateFiles(target, "*.*", SearchOption.AllDirectories))
            {
                if (!path.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) && !path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) continue;
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            }
            return true;
        }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }

    private static bool CanWriteProbeFile(string target)
    {
        var probe = Path.Combine(target, ".dlrow-install-probe-" + Guid.NewGuid().ToString("N"));
        try
        {
            using (new FileStream(probe, FileMode.CreateNew, FileAccess.Write, FileShare.None)) { }
            File.Delete(probe);
            return true;
        }
        catch { try { if (File.Exists(probe)) File.Delete(probe); } catch { } return false; }
    }

    private static async Task ExtractEntryWithRetryAsync(ZipArchiveEntry entry, string destination)
    {
        Exception? last = null;
        for (var attempt = 1; attempt <= 12; attempt++)
        {
            try
            {
                entry.ExtractToFile(destination, overwrite: true);
                return;
            }
            catch (IOException exception) { last = exception; }
            catch (UnauthorizedAccessException exception) { last = exception; }
            await Task.Delay(Math.Min(250 * attempt, 1500));
        }
        throw new IOException($"Não foi possível substituir o arquivo '{Path.GetFileName(destination)}'. Feche o Aetheris e tente novamente.", last);
    }

    private async Task UninstallAsync()
    {
        if (_working) return;
        _working = true;
        await Dispatcher.InvokeAsync(() =>
        {
            Title = "Remover Aetheris";
            StatusText.Text = "Preparando remoção...";
            DetailText.Text = "Os arquivos instalados e atalhos serão removidos.";
            InstallButton.Content = "Remover";
            InstallButton.Visibility = Visibility.Collapsed;
            BrowseButton.Visibility = Visibility.Collapsed;
            CancelButton.Visibility = Visibility.Collapsed;
        });
        var target = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar);
        await Task.Delay(250);
        var script = $"Start-Sleep -Milliseconds 500; Remove-Item -LiteralPath '{target.Replace("'", "''")}' -Recurse -Force -ErrorAction SilentlyContinue";
        try
        {
            Microsoft.Win32.Registry.LocalMachine.DeleteSubKeyTree(@"Software\Microsoft\Windows\CurrentVersion\Uninstall\Aetheris", throwOnMissingSubKey: false);
            DeleteShortcut(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "Aetheris.lnk"));
            DeleteShortcut(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "Aetheris", "Aetheris.lnk"));
            Process.Start(new ProcessStartInfo("powershell.exe", "-NoProfile -NonInteractive -WindowStyle Hidden -Command \"" + script + "\"") { UseShellExecute = false, CreateNoWindow = true });
            Close();
        }
        catch (Exception exception)
        {
            System.Windows.MessageBox.Show("Não foi possível remover completamente o aplicativo:\n\n" + exception.Message, "Desinstalação", MessageBoxButton.OK, MessageBoxImage.Error);
            Close();
        }
    }

    private static void CreateShortcut(string path, string target, string workingDirectory)
    {
        var shellType = Type.GetTypeFromProgID("WScript.Shell") ?? throw new InvalidOperationException("Componente de atalhos do Windows indisponível.");
        dynamic shell = Activator.CreateInstance(shellType)!;
        dynamic shortcut = shell.CreateShortcut(path);
        shortcut.TargetPath = target;
        shortcut.WorkingDirectory = workingDirectory;
        shortcut.Description = "Aetheris";
        shortcut.IconLocation = target + ",0";
        shortcut.Save();
        Marshal.FinalReleaseComObject(shortcut);
        Marshal.FinalReleaseComObject(shell);
    }

    private static void DeleteShortcut(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }

    private void CancelButton_Click(object sender, RoutedEventArgs e) => Close();
}
