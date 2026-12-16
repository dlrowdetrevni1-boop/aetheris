using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace DlrowOptimizer;

/// <summary>
/// Debloat: aplicativos instalados, itens de inicialização, serviços e pacotes que vêm com o
/// Windows. Cada lista é lida do computador por conta própria: uma leitura que falha não
/// esconde as outras, e a tela diz qual delas falhou.
/// </summary>
public partial class MainWindow
{
    [Flags]
    private enum DebloatList
    {
        Apps = 1,
        Startup = 2,
        Services = 4,
        Defaults = 8,
        All = Apps | Startup | Services | Defaults
    }

    /// <summary>
    /// Tempo da transição do interruptor. Um item de inicialização muda de identidade ao ser
    /// desligado, então a lista é relida; esperar a transição evita cortar o movimento no meio.
    /// </summary>
    private static readonly TimeSpan SwitchSettleDelay = TimeSpan.FromMilliseconds(200);

    /// <summary>O que a pessoa precisa saber antes de remover, só nos itens em que o nome não basta.</summary>
    private static readonly IReadOnlyDictionary<string, (string Detail, string Caution)> DefaultPackageNotes =
        new Dictionary<string, (string Detail, string Caution)>(StringComparer.Ordinal)
        {
            ["Xbox"] = ("Remove a Game Bar e o login do Xbox. Jogos da Microsoft Store e do Game Pass podem deixar de abrir.", "Atenção"),
            ["OneDrive"] = ("Desinstala o OneDrive deste computador. Os arquivos que já estão na nuvem continuam lá.", string.Empty),
            [WindowsAppsService.WindowsSuggestionsId] = ("Desliga os aplicativos sugeridos no menu Iniciar e o conteúdo sugerido nas Configurações. Nada é desinstalado.", string.Empty)
        };

    private IReadOnlyList<DebloatAppItem> _installedProgramItems = Array.Empty<DebloatAppItem>();
    private IReadOnlyList<DebloatAppItem> _defaultDebloatItems = Array.Empty<DebloatAppItem>();
    private IReadOnlyList<StartupItem> _startupItems = Array.Empty<StartupItem>();
    private IReadOnlyList<WindowsServiceItem> _serviceItems = Array.Empty<WindowsServiceItem>();

    // Estado de leitura por lista: versão da leitura em curso, se já chegou alguma e a última falha.
    private readonly Dictionary<DebloatList, int> _debloatReadVersions = new();
    private readonly HashSet<DebloatList> _debloatListsRead = new();
    private readonly Dictionary<DebloatList, string> _debloatFailures = new();
    private int _debloatReadsInFlight;
    private bool _debloatOperationInProgress;

    // ------------------------------------------------------------------ leitura

    private Task RefreshDebloatAsync(DebloatList lists = DebloatList.All)
    {
        if (!IsLoaded) return Task.CompletedTask;

        var reads = new List<Task>(4);
        if (lists.HasFlag(DebloatList.Apps))
            reads.Add(ReadDebloatListAsync(DebloatList.Apps, "os aplicativos", () => _installedProgramService.ReadAsync(), ShowInstalledPrograms));
        if (lists.HasFlag(DebloatList.Startup))
            reads.Add(ReadDebloatListAsync(DebloatList.Startup, "os itens de inicialização", () => _startupService.ReadAsync(), ShowStartupItems));
        if (lists.HasFlag(DebloatList.Services))
            reads.Add(ReadDebloatListAsync(DebloatList.Services, "os serviços", () => _windowsServiceService.ReadAsync(), ShowServices));
        if (lists.HasFlag(DebloatList.Defaults))
            reads.Add(ReadDebloatListAsync(DebloatList.Defaults, "os pacotes do Windows", () => _windowsAppsService.ReadStateAsync(), ShowDefaultPackages));
        return Task.WhenAll(reads);
    }

    /// <summary>
    /// Lê uma lista e a mostra assim que chega, sem esperar as outras. Se outra leitura da mesma
    /// lista começar antes desta terminar, o resultado desta é descartado.
    /// </summary>
    private async Task ReadDebloatListAsync<T>(DebloatList list, string what, Func<Task<IReadOnlyList<T>>> read, Action<IReadOnlyList<T>> show)
    {
        var version = _debloatReadVersions[list] = _debloatReadVersions.GetValueOrDefault(list) + 1;
        _debloatReadsInFlight++;
        UpdateDebloatStatus();
        try
        {
            var items = await read();
            if (version != _debloatReadVersions[list]) return;
            _debloatFailures.Remove(list);
            _debloatListsRead.Add(list);
            show(items);
        }
        catch (Exception exception)
        {
            if (version != _debloatReadVersions[list]) return;
            AppLogger.Warn($"Debloat: a leitura de {what} falhou: {exception.Message}");
            _debloatFailures[list] = $"Não foi possível ler {what}: {EndSentence(exception.Message)}";
        }
        finally
        {
            _debloatReadsInFlight--;
            UpdateDebloatStatus();
        }
    }

    private void ShowInstalledPrograms(IReadOnlyList<DebloatAppItem> items)
    {
        KeepSelection(_installedProgramItems, items);
        _installedProgramItems = items;
        ApplyAppsFilter();
    }

    private void ShowStartupItems(IReadOnlyList<StartupItem> items)
    {
        _startupItems = items;
        ApplyStartupFilter();
    }

    private void ShowServices(IReadOnlyList<WindowsServiceItem> items)
    {
        _serviceItems = items;
        ApplyServicesFilter();
    }

    private void ShowDefaultPackages(IReadOnlyList<WindowsAppState> states)
    {
        var items = WindowsAppsService.Definitions.Select(definition =>
        {
            var present = states.FirstOrDefault(state => state.Id == definition.Id)?.Installed == true;
            var note = DefaultPackageNotes.GetValueOrDefault(definition.Id);
            var isSetting = definition.Id == WindowsAppsService.WindowsSuggestionsId;
            return new DebloatAppItem
            {
                Id = definition.Id,
                Name = definition.DisplayName,
                Detail = note.Detail ?? string.Empty,
                Caution = note.Caution ?? string.Empty,
                Status = isSetting
                    ? (present ? "Ligadas" : "Desligadas")
                    : (present ? "Instalado" : "Não instalado"),
                IsWindowsPackage = true,
                CanUninstall = present
            };
        }).ToList();

        KeepSelection(_defaultDebloatItems, items);
        _defaultDebloatItems = items;
        DebloatDefaultItemsControl.ItemsSource = items;
    }

    /// <summary>Uma releitura cria objetos novos; quem estava marcado e continua na lista segue marcado.</summary>
    private static void KeepSelection(IReadOnlyList<DebloatAppItem> previous, IReadOnlyList<DebloatAppItem> current)
    {
        var selected = previous.Where(item => item.IsSelected).Select(item => item.Id).ToHashSet(StringComparer.Ordinal);
        if (selected.Count == 0) return;
        foreach (var item in current)
        {
            if (item.CanUninstall && selected.Contains(item.Id)) item.IsSelected = true;
        }
    }

    private async void RefreshDebloat_Click(object sender, RoutedEventArgs e) => await RefreshDebloatAsync();

    // --------------------------------------------------------------------- abas

    private void DebloatTab_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string tab }) SetDebloatTab(tab);
    }

    private void SetDebloatTab(string tab)
    {
        DebloatAppsPanel.Visibility = tab == "Apps" ? Visibility.Visible : Visibility.Collapsed;
        DebloatStartupPanel.Visibility = tab == "Startup" ? Visibility.Visible : Visibility.Collapsed;
        DebloatServicesPanel.Visibility = tab == "Services" ? Visibility.Visible : Visibility.Collapsed;
        DebloatDefaultsPanel.Visibility = tab == "Defaults" ? Visibility.Visible : Visibility.Collapsed;
        SetDebloatTabStyle(DebloatAppsTabButton, tab == "Apps");
        SetDebloatTabStyle(DebloatStartupTabButton, tab == "Startup");
        SetDebloatTabStyle(DebloatServicesTabButton, tab == "Services");
        SetDebloatTabStyle(DebloatDefaultsTabButton, tab == "Defaults");
    }

    private void SetDebloatTabStyle(Button button, bool selected)
    {
        button.Style = (Style)FindResource(selected ? "TabButtonActive" : "TabButton");
    }

    // ------------------------------------------------------------------ filtros

    private void DebloatAppsSearch_TextChanged(object sender, TextChangedEventArgs e) => ApplyAppsFilter();
    private void StartupSearch_TextChanged(object sender, TextChangedEventArgs e) => ApplyStartupFilter();
    private void ServiceSearch_TextChanged(object sender, TextChangedEventArgs e) => ApplyServicesFilter();

    private void ApplyAppsFilter() => ShowFiltered(
        DebloatList.Apps, DebloatAppsItemsControl, DebloatAppsEmptyText, _installedProgramItems,
        DebloatAppsSearchBox.Text, "O Windows não tem nenhum aplicativo registrado para desinstalar.");

    private void ApplyStartupFilter() => ShowFiltered(
        DebloatList.Startup, DebloatStartupItemsControl, DebloatStartupEmptyText, _startupItems,
        StartupSearchBox.Text, "Nenhum programa abre junto com o Windows neste computador.");

    private void ApplyServicesFilter() => ShowFiltered(
        DebloatList.Services, DebloatServicesItemsControl, DebloatServicesEmptyText, _serviceItems,
        ServiceSearchBox.Text, "O Windows não informou nenhum serviço.");

    /// <summary>Mostra na lista só o que contém todas as palavras digitadas, sem diferenciar acentos.</summary>
    private void ShowFiltered<T>(DebloatList list, ItemsControl control, TextBlock empty, IReadOnlyList<T> items, string query, string noItemsMessage)
        where T : DebloatItemBase
    {
        var typed = query.Trim();
        var folded = SearchText.Fold(typed);
        IReadOnlyList<T> visible = folded.Length == 0
            ? items
            : items.Where(item => SearchText.ContainsAll(item.SearchKey, folded)).ToList();

        control.ItemsSource = visible;
        if (visible.Count > 0 || !_debloatListsRead.Contains(list))
        {
            empty.Visibility = Visibility.Collapsed;
        }
        else
        {
            empty.Text = items.Count == 0 ? noItemsMessage : $"Nada na lista corresponde a “{typed}”.";
            empty.Visibility = Visibility.Visible;
        }
        UpdateDebloatStatus();
    }

    // ------------------------------------------------------- contagem e estado

    private void DebloatSelection_Click(object sender, RoutedEventArgs e) => UpdateDebloatStatus();

    /// <summary>Linha de contagem de cada aba, botões de ação, indicador de leitura e aviso de falha.</summary>
    private void UpdateDebloatStatus()
    {
        var selectedApps = _installedProgramItems.Count(item => item.IsSelected && item.CanUninstall);
        DebloatAppsCountText.Text =
            DescribeList(DebloatList.Apps, DebloatAppsItemsControl.Items.Count, _installedProgramItems.Count, "aplicativo", "aplicativos")
            + DescribeSelection(selectedApps);
        DebloatUninstallButton.IsEnabled = selectedApps > 0 && !_debloatOperationInProgress;

        DebloatStartupCountText.Text = DescribeList(
            DebloatList.Startup, DebloatStartupItemsControl.Items.Count, _startupItems.Count, "item de inicialização", "itens de inicialização");
        DebloatServicesCountText.Text = DescribeList(
            DebloatList.Services, DebloatServicesItemsControl.Items.Count, _serviceItems.Count, "serviço", "serviços");

        var selectedPackages = _defaultDebloatItems.Count(item => item.IsSelected && item.CanUninstall);
        DebloatDefaultsCountText.Text = DescribeDefaultPackages() + DescribeSelection(selectedPackages);
        DebloatRemoveButton.IsEnabled = selectedPackages > 0 && !_debloatOperationInProgress;

        DebloatLoadingSpinner.Visibility = _debloatReadsInFlight > 0 || _debloatOperationInProgress
            ? Visibility.Visible
            : Visibility.Collapsed;

        if (_debloatFailures.Count == 0)
        {
            DebloatNotice.Visibility = Visibility.Collapsed;
        }
        else
        {
            DebloatNoticeText.Text = $"{string.Join(" ", _debloatFailures.OrderBy(failure => failure.Key).Select(failure => failure.Value))} Nada foi alterado.";
            DebloatNotice.Visibility = Visibility.Visible;
        }
    }

    private string DescribeList(DebloatList list, int shown, int total, string singular, string plural)
    {
        if (!_debloatListsRead.Contains(list))
            return _debloatFailures.ContainsKey(list) ? "A leitura falhou" : "Lendo o Windows";
        if (total == 0) return $"Nenhum {singular}";
        var noun = total == 1 ? singular : plural;
        return shown == total ? $"{total} {noun}" : $"{shown} de {total} {noun}";
    }

    /// <summary>Quantos dos pacotes da lista estão neste computador. As sugestões não são um pacote e ficam fora da conta.</summary>
    private string DescribeDefaultPackages()
    {
        if (!_debloatListsRead.Contains(DebloatList.Defaults))
            return _debloatFailures.ContainsKey(DebloatList.Defaults) ? "A leitura falhou" : "Lendo o Windows";

        var packages = _defaultDebloatItems.Where(item => item.Id != WindowsAppsService.WindowsSuggestionsId).ToList();
        var installed = packages.Count(item => item.CanUninstall);
        return installed switch
        {
            0 => $"Nenhum dos {packages.Count} pacotes está instalado",
            1 => $"1 de {packages.Count} pacotes instalado",
            _ => $"{installed} de {packages.Count} pacotes instalados"
        };
    }

    private static string DescribeSelection(int selected) => selected switch
    {
        0 => string.Empty,
        1 => ", 1 selecionado",
        _ => $", {selected} selecionados"
    };

    private static string EndSentence(string text)
    {
        var trimmed = text.Trim();
        return trimmed.Length == 0 || trimmed[^1] is '.' or '!' or '?' ? trimmed : trimmed + ".";
    }

    // -------------------------------------------------------------------- ações

    /// <summary>O que acontece depois do desinstalador, dito antes de a pessoa confirmar.</summary>
    private const string UninstallCleanupNote =
        "Quando o programa sai da lista do Windows, o Aetheris procura pastas com o nome exato dele. " +
        "As da sua conta vão para a Lixeira; as que valem para todos os usuários, como em Arquivos de Programas, são apagadas. " +
        "As chaves dele no Registro também são apagadas, com uma cópia guardada.";

    private async void UninstallInstalledApps_Click(object sender, RoutedEventArgs e)
    {
        if (_debloatOperationInProgress) return;
        var selected = _installedProgramItems.Where(item => item.IsSelected && item.CanUninstall).ToList();
        if (selected.Count == 0) return;

        var single = selected.Count == 1;
        var confirmed = CleanConfirmationDialog.Confirm(
            this,
            single ? $"Desinstalar {selected[0].Name}?" : $"Desinstalar {selected.Count} aplicativos?",
            single
                ? $"O Windows abre o desinstalador do aplicativo. Ele pode pedir confirmação na própria janela.\n\n{UninstallCleanupNote}"
                : $"{ListNames(selected)}\n\nO Windows abre o desinstalador de cada um, na ordem. Alguns pedem confirmação na própria janela.\n\n{UninstallCleanupNote}",
            "Desinstalar");
        if (!confirmed) return;

        await RunDebloatBatchAsync(selected, "Desinstalando", item => _installedProgramService.UninstallAsync(item), DebloatList.Apps);
    }

    private async void RemoveDefaultDebloat_Click(object sender, RoutedEventArgs e)
    {
        if (_debloatOperationInProgress) return;
        var selected = _defaultDebloatItems.Where(item => item.IsSelected && item.CanUninstall).ToList();
        if (selected.Count == 0) return;

        var single = selected.Count == 1;
        var confirmed = CleanConfirmationDialog.Confirm(
            this,
            single ? $"Remover {selected[0].Name}?" : $"Remover {selected.Count} itens do Windows?",
            $"{(single ? string.Empty : ListNames(selected) + "\n\n")}A remoção vale para o seu usuário e para as contas criadas depois. Para ter um pacote de volta, instale de novo pela Microsoft Store.",
            "Remover");
        if (!confirmed) return;

        await RunDebloatBatchAsync(selected, "Removendo", item => _windowsAppsService.RemoveAsync(item.Id), DebloatList.Apps | DebloatList.Defaults);
    }

    /// <summary>Executa uma ação por item, um de cada vez, e relê as listas afetadas no fim.</summary>
    private async Task RunDebloatBatchAsync(
        IReadOnlyList<DebloatAppItem> items,
        string progressVerb,
        Func<DebloatAppItem, Task<WindowsAppActionResult>> run,
        DebloatList affected)
    {
        _debloatOperationInProgress = true;
        UpdateDebloatStatus();
        try
        {
            for (var index = 0; index < items.Count; index++)
            {
                var item = items[index];
                SetStatus(items.Count == 1 ? $"{progressVerb} {item.Name}" : $"{progressVerb} {item.Name}, {index + 1} de {items.Count}");
                WindowsAppActionResult result;
                try { result = await run(item); }
                catch (Exception exception) { result = new WindowsAppActionResult(false, $"{item.Name}: {exception.Message}"); }

                if (result.Success) item.IsSelected = false;
                Notify(result.Message, !result.Success);
            }
        }
        finally
        {
            _debloatOperationInProgress = false;
            UpdateDebloatStatus();
        }
        await RefreshDebloatAsync(affected);
    }

    /// <summary>Até seis nomes, um por linha; o resto vira uma contagem.</summary>
    private static string ListNames(IReadOnlyList<DebloatAppItem> items)
    {
        const int limit = 6;
        var names = items.Take(limit).Select(item => item.Name).ToList();
        if (items.Count > limit) names.Add($"e mais {items.Count - limit}");
        return string.Join("\n", names);
    }

    private async void StartupToggle_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not ToggleButton { DataContext: StartupItem item } toggle) return;
        var requested = toggle.IsChecked == true;
        if (_debloatOperationInProgress)
        {
            // Outra alteração ainda está em curso: o interruptor volta para onde estava.
            item.Enabled = !requested;
            return;
        }

        _debloatOperationInProgress = true;
        UpdateDebloatStatus();
        try
        {
            var result = await _startupService.SetEnabledAsync(item, requested);
            if (!result.Success) item.Enabled = !requested;
            Notify(JoinSentences(result.Message, result.Detail), !result.Success);
            await Task.Delay(SwitchSettleDelay);
        }
        catch (Exception exception)
        {
            item.Enabled = !requested;
            Notify($"{item.Name}: {exception.Message}", true);
        }
        finally
        {
            _debloatOperationInProgress = false;
            UpdateDebloatStatus();
        }
        await RefreshDebloatAsync(DebloatList.Startup);
    }

    private async void ServiceToggle_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not ToggleButton { DataContext: WindowsServiceItem item } toggle) return;
        var requested = toggle.IsChecked == true;
        if (_debloatOperationInProgress)
        {
            item.Enabled = !requested;
            return;
        }

        _debloatOperationInProgress = true;
        UpdateDebloatStatus();
        try
        {
            var result = await _windowsServiceService.SetEnabledAsync(item, requested);

            // O que vale é o que o Windows tem gravado depois da tentativa, com ou sem sucesso.
            var startMode = WindowsServiceService.ReadStartMode(item.ServiceName);
            if (startMode is null)
            {
                if (!result.Success) item.Enabled = !requested;
            }
            else
            {
                item.StartupType = startMode;
                item.Enabled = !string.Equals(startMode, "Disabled", StringComparison.OrdinalIgnoreCase);
            }

            var confirmed = result.Success && item.Enabled == requested;
            Notify(
                result.Success && !confirmed
                    ? $"{item.Name}: o Windows aceitou o pedido, mas o tipo de inicialização não mudou."
                    : JoinSentences(result.Message, result.Detail),
                !confirmed);
        }
        catch (Exception exception)
        {
            item.Enabled = !requested;
            Notify($"{item.Name}: {exception.Message}", true);
        }
        finally
        {
            _debloatOperationInProgress = false;
            UpdateDebloatStatus();
        }
    }

    private void OpenWindowsAppsSettings_Click(object sender, RoutedEventArgs e) => OpenUri("ms-settings:appsfeatures");

    private static string JoinSentences(string message, string detail) =>
        string.IsNullOrWhiteSpace(detail) ? message : $"{EndSentence(message)} {detail}";
}
