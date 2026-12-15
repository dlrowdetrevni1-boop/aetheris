using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Threading;

namespace DlrowOptimizer;

public partial class App : Application
{
    private bool _startupErrorShown;

    public App()
    {
        base.Startup += OnStartup;
        base.DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += OnUnhandledException;
    }

    private void OnStartup(object sender, StartupEventArgs e)
    {
        AppLogger.InitializeTraceListener();
        Resources["ThemeOverlay"] = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromArgb(0xD9, 0xFF, 0xFF, 0xFF));
        AppLogger.Info("Aplicação iniciando", new { args = e.Args });
        if (e.Args.Length >= 2 && string.Equals(e.Args[0], "--dlrow-cleanup", StringComparison.Ordinal))
        {
            Shutdown(InstalledProgramService.RunElevatedCleanup(e.Args[1]));
            return;
        }

        try
        {
            MainWindow mainWindow = (MainWindow)(base.MainWindow = new MainWindow());
            mainWindow.Show();
        }
        catch (Exception exception)
        {
            ShowStartupError(exception);
            Shutdown(1);
        }
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        WriteErrorLog(e.Exception);
        AppLogger.Warning("Exceção não tratada capturada no Dispatcher", e.Exception.Message);

        if (base.MainWindow != null && base.MainWindow.IsLoaded)
        {
            e.Handled = true;
            return;
        }

        if (!_startupErrorShown)
        {
            _startupErrorShown = true;
            MessageBox.Show("O Aetheris encontrou uma falha de inicialização.\n\nO aplicativo preservou a sessão e registrou os detalhes localmente.\n\nO log foi salvo em:\n" + GetLogPath(), "Aetheris", MessageBoxButton.OK, MessageBoxImage.Hand);
        }
        e.Handled = true;
    }

    private void OnUnhandledException(object sender, UnhandledExceptionEventArgs e)
    {
        if (e.ExceptionObject is Exception exception)
        {
            WriteErrorLog(exception);
        }
    }

    private void ShowStartupError(Exception exception)
    {
        _startupErrorShown = true;
        WriteErrorLog(exception);
        MessageBox.Show("O Aetheris não conseguiu abrir a janela.\n\nO aplicativo registrou os detalhes localmente para diagnóstico.\n\nO log foi salvo em:\n" + GetLogPath(), "Aetheris", MessageBoxButton.OK, MessageBoxImage.Hand);
    }

    private static string Describe(Exception exception)
    {
        var texto = new StringBuilder();
        var atual = exception;
        var nivel = 0;
        while (atual != null && nivel < 6)
        {
            texto.Append(nivel == 0 ? string.Empty : "\nCausa: ");
            texto.Append(atual.GetType().Name).Append(": ").Append(atual.Message);
            if (atual is System.Windows.Markup.XamlParseException xaml && xaml.LineNumber > 0)
            {
                texto.Append($" (linha {xaml.LineNumber}, coluna {xaml.LinePosition})");
            }
            atual = atual.InnerException;
            nivel++;
        }
        return texto.ToString();
    }

    private static string GetLogPath()
    {
        string text = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "dlrow Optimizer");
        Directory.CreateDirectory(text);
        return Path.Combine(text, "startup-error.log");
    }

    private static void WriteErrorLog(Exception exception)
    {
        AppLogger.Error("Exceção não tratada na aplicação", exception);
        try
        {
            File.AppendAllText(GetLogPath(), $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}]\n{exception}\n\n");
        }
        catch (Exception loggingException)
        {
            Trace.WriteLine($"[dlrow] Falha ao gravar o log de inicialização: {loggingException.Message}");
        }
    }
}
