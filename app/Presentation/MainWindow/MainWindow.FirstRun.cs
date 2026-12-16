using System.IO;
using System.Windows;

namespace DlrowOptimizer;

/// <summary>
/// Aviso da primeira abertura. Ocupa o lugar da tela inicial, sem a barra lateral e sem a
/// busca, até a pessoa continuar. A leitura fica gravada no perfil do Windows e o aviso não volta.
/// </summary>
public partial class MainWindow
{
    /// <summary>Versão do texto do aviso. Um valor novo faz o aviso aparecer outra vez.</summary>
    private const string FirstRunNoticeVersion = "1.5.3";

    /// <summary>Marcas que valem como aviso lido: a atual e a da versão anterior do programa.</summary>
    private static readonly string[] AcceptedNoticeVersions = [FirstRunNoticeVersion, "1.5.2"];

    private readonly bool _firstRunNoticeAccepted = ReadFirstRunAcceptance();

    private static string FirstRunAcceptancePath(string folder) => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), folder, "terms-accepted.txt");

    private static bool ReadFirstRunAcceptance()
    {
        // "dlrow" é a pasta que o programa usava antes de se chamar Aetheris.
        foreach (var folder in new[] { "Aetheris", "dlrow" })
        {
            try
            {
                var path = FirstRunAcceptancePath(folder);
                if (File.Exists(path) && AcceptedNoticeVersions.Contains(File.ReadAllText(path).Trim(), StringComparer.Ordinal))
                    return true;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // Sem conseguir ler a marca, o aviso aparece de novo: é o lado seguro do erro.
                AppLogger.Warning("A marca de leitura do aviso de primeira abertura não foi lida.", exception.Message);
            }
        }
        return false;
    }

    private static bool SaveFirstRunAcceptance()
    {
        try
        {
            var path = FirstRunAcceptancePath("Aetheris");
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, FirstRunNoticeVersion);
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            AppLogger.Error("A marca de leitura do aviso de primeira abertura não foi gravada.", exception);
            return false;
        }
    }

    /// <summary>
    /// Troca a tela inicial pelo aviso, ou o aviso pela tela inicial. Com o aviso aberto não
    /// há para onde navegar: a barra lateral e a busca saem de cena.
    /// </summary>
    private void SetFirstRunNoticeVisible(bool visible)
    {
        FirstRunNotice.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        HomePage.Visibility = visible ? Visibility.Collapsed : Visibility.Visible;
        // Hidden, e não Collapsed: a barra lateral continua medida, e o código que percorre
        // os botões dela na abertura da janela encontra todos.
        SidebarPanel.Visibility = visible ? Visibility.Hidden : Visibility.Visible;
        SearchBox.Visibility = visible ? Visibility.Hidden : Visibility.Visible;
    }

    private void FirstRunAccept_Click(object sender, RoutedEventArgs e)
    {
        var saved = SaveFirstRunAcceptance();
        SetFirstRunNoticeVisible(false);
        AnimatePageIn(HomePage);
        HomeNav.Focus();
        if (!saved) Notify("O Windows não gravou a leitura do aviso. Ele aparece de novo na próxima abertura.", failed: true);
    }
}
