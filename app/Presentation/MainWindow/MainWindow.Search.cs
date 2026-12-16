using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace DlrowOptimizer;

/// <summary>
/// Busca do topo. O índice não é uma lista escrita à mão: telas e abas são declaradas uma
/// vez em <see cref="BuildSearchIndex"/> e as seções e linhas de ajuste são lidas das
/// próprias telas, então um ajuste novo aparece na busca sem cadastro à parte.
/// </summary>
public partial class MainWindow
{
    private const int SearchResultLimit = 8;

    private const int SearchMinimumLength = 2;

    private readonly List<SearchEntry> _searchEntries = new();

    private Style? _searchRowStyle;

    private Style? _searchSectionStyle;

    private Style? _searchLeadStyle;

    private Style? _searchActionStyle;

    /// <summary>A ordem é a do desempate: telas antes de seções, seções antes de linhas.</summary>
    private enum SearchKind
    {
        Place,
        Section,
        Row
    }

    /// <summary>
    /// Um resultado. <see cref="Open"/> leva à tela dele, já na aba certa quando ele fica numa.
    /// <see cref="Target"/> é o elemento que recebe o foco: o botão da aba, num resultado que é
    /// uma aba, ou a seção ou linha, que também recebe a rolagem e o realce.
    /// </summary>
    private sealed record SearchEntry(
        SearchKind Kind,
        string Title,
        string Where,
        Func<Task> Open,
        FrameworkElement? Target,
        string FoldedTitle,
        string Haystack);

    private void BuildSearchIndex()
    {
        _searchEntries.Clear();
        _searchRowStyle = TryFindResource("ListRow") as Style;
        _searchSectionStyle = TryFindResource("SectionTitle") as Style;
        _searchLeadStyle = TryFindResource("PageLead") as Style;
        _searchActionStyle = TryFindResource("ActionRow") as Style;

        AddSearchPage(nameof(HomePage), "Início", HomePage);
        AddSearchPage(nameof(GamesPage), "Jogos", GamesPage);
        AddSearchPage(nameof(ProEngineeringPage), "Engenharia Pro", ProEngineeringPage);

        AddSearchPage(nameof(OptimizationPage), "Otimizações", content: null);
        foreach (var tab in OptimizationTabs.Children.OfType<Button>())
        {
            if (tab is not { Tag: string key, Content: string label }) continue;
            FrameworkElement? content = key == "Basic" ? OptimizationBasicPanel : _optimizationSections.GetValueOrDefault(key);
            AddSearchTab("Otimizações", tab, label, content, () => OpenOptimizationPageAsync(key));
        }

        AddSearchPage(nameof(WindowsAppsPage), "Debloat", content: null);
        foreach (var (tab, content) in new (Button, FrameworkElement)[]
                 {
                     (DebloatAppsTabButton, DebloatAppsPanel),
                     (DebloatStartupTabButton, DebloatStartupPanel),
                     (DebloatServicesTabButton, DebloatServicesPanel),
                     (DebloatDefaultsTabButton, DebloatDefaultsPanel)
                 })
        {
            if (tab is not { Tag: string key, Content: string label }) continue;
            AddSearchTab("Debloat", tab, label, content, async () =>
            {
                await SwitchPageAsync(nameof(WindowsAppsPage));
                SetDebloatTab(key);
            });
        }

        AddSearchPage(nameof(NetworkPage), "Rede", NetworkPage);
        AddSearchPage(nameof(RepairPage), "Reparo", RepairPage);
        AddSearchPage(nameof(DiagnosticsPage), "Diagnóstico", DiagnosticsPage);
        AddSearchPage(nameof(PostInstallPage), "Pós-formatação", PostInstallPage);
        AddSearchPage(nameof(ComponentsPage), "Componentes", ComponentsPage);
        AddSearchPage(nameof(ProcessorPage), "Processador", ProcessorPage, parent: "Componentes");
        AddSearchPage(nameof(GpuPage), "Placa de vídeo", GpuPage, parent: "Componentes");
        AddSearchPage(nameof(MemoryPage), "Memória", MemoryPage, parent: "Componentes");
        AddSearchPage(nameof(StoragePage), "Armazenamento", StoragePage, parent: "Componentes");
        AddSearchPage(nameof(InputPage), "Entrada", InputPage, parent: "Componentes");
        AddSearchPage(nameof(SettingsPage), "Perfil e ajustes", SettingsPage);
    }

    /// <summary>Uma tela e, quando <paramref name="content"/> é dado, as seções e linhas dentro dela.</summary>
    private void AddSearchPage(string pageName, string title, FrameworkElement? content, string parent = "")
    {
        Task Open() => SwitchPageAsync(pageName);
        var lead = content is null ? string.Empty : FindSearchLead(content);
        _searchEntries.Add(new SearchEntry(SearchKind.Place, title, parent, Open, null, SearchText.Fold(title), SearchText.Fold($"{title} {parent} {lead}")));
        if (content is not null) AddSearchContent(content, title, Open);
    }

    /// <summary>Uma aba de uma tela e o que há dentro dela; <paramref name="open"/> abre a tela já nessa aba.</summary>
    private void AddSearchTab(string pageTitle, Button tab, string tabTitle, FrameworkElement? content, Func<Task> open)
    {
        _searchEntries.Add(new SearchEntry(SearchKind.Place, tabTitle, $"Aba de {pageTitle}", open, tab, SearchText.Fold(tabTitle), SearchText.Fold($"{tabTitle} {pageTitle}")));
        if (content is not null) AddSearchContent(content, $"{pageTitle}, aba {tabTitle}", open);
    }

    /// <summary>
    /// Percorre a árvore lógica a partir de <paramref name="parent"/>. Um elemento recolhido
    /// abaixo da raiz está escondido por um motivo que a busca não sabe desfazer (um recurso
    /// que o PC não tem, um painel de outro estado), então o que há nele fica de fora.
    /// </summary>
    private void AddSearchContent(DependencyObject parent, string where, Func<Task> open)
    {
        foreach (var child in LogicalTreeHelper.GetChildren(parent).OfType<FrameworkElement>())
        {
            if (child.Visibility != Visibility.Visible) continue;

            if (child is TextBlock heading)
            {
                if (_searchSectionStyle is not null && ReferenceEquals(heading.Style, _searchSectionStyle))
                    AddSearchTarget(SearchKind.Section, ReadSearchText(heading), string.Empty, heading, where, open);
                continue;
            }

            if (child is OptionRow || (child is Border border && _searchRowStyle is not null && ReferenceEquals(border.Style, _searchRowStyle)))
            {
                var (title, detail) = ReadSearchRow(child);
                AddSearchTarget(SearchKind.Row, title, detail, child, where, open);
                continue;
            }

            if (child is Button action && IsSearchActionRow(action))
            {
                // Uma linha que só leva a outra tela repetiria o resultado da própria tela.
                if (action.Tag is string tag && tag.EndsWith("Page", StringComparison.Ordinal)) continue;
                var (title, detail) = action.Content is string label ? (label, string.Empty) : ReadSearchRow(action);
                AddSearchTarget(SearchKind.Row, title, detail, action, where, open);
                continue;
            }

            AddSearchContent(child, where, open);
        }
    }

    /// <summary>Linha de ação ou uma variante dela, como a que abre uma tela do Windows.</summary>
    private bool IsSearchActionRow(Button button) =>
        _searchActionStyle is not null
        && (ReferenceEquals(button.Style, _searchActionStyle) || ReferenceEquals(button.Style?.BasedOn, _searchActionStyle));

    private void AddSearchTarget(SearchKind kind, string title, string detail, FrameworkElement target, string where, Func<Task> open)
    {
        if (title.Length == 0) return;
        _searchEntries.Add(new SearchEntry(kind, title, where, open, target, SearchText.Fold(title), SearchText.Fold($"{title} {detail} {where}")));
    }

    /// <summary>Título e detalhe de uma linha: os dois primeiros textos, quando vizinhos.</summary>
    private static (string Title, string Detail) ReadSearchRow(FrameworkElement row)
    {
        var texts = new List<TextBlock>(2);
        CollectSearchTexts(row, texts);
        if (texts.Count == 0) return (string.Empty, string.Empty);
        var detail = texts.Count > 1 && ReferenceEquals(LogicalTreeHelper.GetParent(texts[0]), LogicalTreeHelper.GetParent(texts[1]))
            ? ReadSearchText(texts[1])
            : string.Empty;
        return (ReadSearchText(texts[0]), detail);
    }

    private static void CollectSearchTexts(DependencyObject parent, List<TextBlock> texts)
    {
        foreach (var child in LogicalTreeHelper.GetChildren(parent).OfType<FrameworkElement>())
        {
            if (texts.Count == 2) return;
            if (child is TextBlock text) texts.Add(text);
            else CollectSearchTexts(child, texts);
        }
    }

    /// <summary>
    /// Texto de um título sem os sinais que vêm depois do espaço largo ("Recomendado",
    /// "Requer reinício"), que são estado da linha e não nome do ajuste.
    /// </summary>
    private static string ReadSearchText(TextBlock block)
    {
        // Text também devolve o conteúdo de um título montado com vários Run.
        var text = block.Text;
        var signal = text.IndexOf(RowSignalSeparator);
        return (signal < 0 ? text : text[..signal]).Trim();
    }

    private string FindSearchLead(DependencyObject parent)
    {
        foreach (var child in LogicalTreeHelper.GetChildren(parent).OfType<FrameworkElement>())
        {
            if (child is TextBlock text)
            {
                if (_searchLeadStyle is not null && ReferenceEquals(text.Style, _searchLeadStyle)) return text.Text;
                continue;
            }
            if (child is OptionRow) continue;
            var nested = FindSearchLead(child);
            if (nested.Length > 0) return nested;
        }
        return string.Empty;
    }

    private List<SearchEntry> FindSearchResults(string query)
    {
        var tokens = SearchText.Fold(query).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var phrase = string.Join(' ', tokens);
        return _searchEntries
            .Select((entry, index) => (Entry: entry, Index: index, Score: ScoreSearchEntry(entry, phrase, tokens)))
            .Where(candidate => candidate.Score >= 0)
            .OrderBy(candidate => candidate.Score)
            .ThenBy(candidate => candidate.Entry.Kind)
            .ThenBy(candidate => candidate.Index)
            .Take(SearchResultLimit)
            .Select(candidate => candidate.Entry)
            .ToList();
    }

    /// <summary>
    /// Menor é melhor; -1 é fora. O título vale mais que o detalhe, e começo de palavra vale
    /// mais que meio de palavra.
    /// </summary>
    private static int ScoreSearchEntry(SearchEntry entry, string phrase, string[] tokens)
    {
        var title = entry.FoldedTitle;
        if (title.StartsWith(phrase, StringComparison.Ordinal)) return 0;
        if (tokens.All(token => title.StartsWith(token, StringComparison.Ordinal) || title.Contains(' ' + token, StringComparison.Ordinal))) return 1;
        if (tokens.All(token => title.Contains(token, StringComparison.Ordinal))) return 2;
        return tokens.All(token => entry.Haystack.Contains(token, StringComparison.Ordinal)) ? 3 : -1;
    }

    private void SearchBox_GotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e) => BuildSearchIndex();

    private void SearchBox_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        // Um clique num resultado não pode fechar a lista antes de o botão do mouse subir.
        if (SearchPopup.Child is { IsMouseOver: true }) return;
        SearchPopup.IsOpen = false;
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (IsLoaded) UpdateSearchResults();
    }

    private void UpdateSearchResults()
    {
        var query = SearchBox.Text.Trim();
        if (query.Length < SearchMinimumLength)
        {
            SearchPopup.IsOpen = false;
            return;
        }

        if (_searchEntries.Count == 0) BuildSearchIndex();
        var results = FindSearchResults(query);
        SearchResultsList.ItemsSource = results;
        SearchResultsList.SelectedIndex = results.Count > 0 ? 0 : -1;
        SearchResultsList.Visibility = results.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        SearchEmptyText.Visibility = results.Count > 0 ? Visibility.Collapsed : Visibility.Visible;
        SearchPopup.IsOpen = true;
    }

    private async void SearchBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Down:
                e.Handled = true;
                MoveSearchSelection(1);
                break;
            case Key.Up:
                e.Handled = true;
                MoveSearchSelection(-1);
                break;
            case Key.Enter when SearchPopup.IsOpen && SearchResultsList.SelectedItem is SearchEntry entry:
                e.Handled = true;
                await OpenSearchEntryAsync(entry);
                break;
            case Key.Escape:
                e.Handled = true;
                if (SearchPopup.IsOpen) SearchPopup.IsOpen = false;
                else if (SearchBox.Text.Length > 0) SearchBox.Clear();
                else FocusCurrentPage();
                break;
        }
    }

    private void MoveSearchSelection(int step)
    {
        if (!SearchPopup.IsOpen)
        {
            UpdateSearchResults();
            return;
        }

        var count = SearchResultsList.Items.Count;
        if (count == 0) return;
        SearchResultsList.SelectedIndex = (SearchResultsList.SelectedIndex + step + count) % count;
        SearchResultsList.ScrollIntoView(SearchResultsList.SelectedItem);
    }

    private async void SearchResultsList_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is not DependencyObject source
            || ItemsControl.ContainerFromElement(SearchResultsList, source) is not ListBoxItem { DataContext: SearchEntry entry })
            return;
        e.Handled = true;
        await OpenSearchEntryAsync(entry);
    }

    private async Task OpenSearchEntryAsync(SearchEntry entry)
    {
        try
        {
            SearchPopup.IsOpen = false;
            SearchBox.Clear();
            await entry.Open();
            // A tela acabou de aparecer: só depois do layout o destino tem posição para rolar até ele.
            await Dispatcher.InvokeAsync(static () => { }, DispatcherPriority.Loaded);

            if (entry.Target is not { IsVisible: true } target)
            {
                FocusCurrentPage();
                return;
            }

            target.BringIntoView();
            // Uma aba ou uma linha de ação já é o controle; nos outros destinos o foco vai para o primeiro controle dentro.
            if (target is Control { Focusable: true, IsEnabled: true } itself) itself.Focus();
            else if (FindSearchFocusTarget(target) is { } control) control.Focus();
            else FocusCurrentPage();
            // A aba aberta já aparece marcada; o realce é para o que fica no meio de uma tela.
            if (entry.Kind != SearchKind.Place) FlashSearchTarget(target);
        }
        catch (Exception exception)
        {
            AppLogger.Warning("Falha ao abrir um resultado da busca", exception.Message);
        }
    }

    /// <summary>Tira o foco do campo de busca e o entrega ao primeiro controle da tela aberta.</summary>
    private void FocusCurrentPage()
    {
        if (FindName(_currentPage) is UIElement page)
            page.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
    }

    private static Control? FindSearchFocusTarget(DependencyObject parent)
    {
        foreach (var child in LogicalTreeHelper.GetChildren(parent).OfType<FrameworkElement>())
        {
            if (child is Control { Focusable: true, IsEnabled: true, IsVisible: true } control) return control;
            if (FindSearchFocusTarget(child) is { } nested) return nested;
        }
        return null;
    }

    /// <summary>
    /// Acende uma faixa da cor de destaque sobre o destino e a deixa apagar. Com movimento
    /// reduzido no Windows a faixa aparece e some sem transição.
    /// </summary>
    private void FlashSearchTarget(FrameworkElement target)
    {
        if (AdornerLayer.GetAdornerLayer(target) is not { } layer) return;
        var flash = new SearchFlashAdorner(target, ResolveThemeBrush("ThemeAccentSoft", Color.FromArgb(0x1F, 0xAE, 0xB9, 0xFF)));
        layer.Add(flash);

        var fade = new DoubleAnimationUsingKeyFrames { Duration = TimeSpan.FromMilliseconds(1700) };
        fade.KeyFrames.Add(new DiscreteDoubleKeyFrame(1, KeyTime.FromPercent(0)));
        if (SystemParameters.ClientAreaAnimation)
        {
            fade.KeyFrames.Add(new LinearDoubleKeyFrame(1, KeyTime.FromPercent(0.45)));
            fade.KeyFrames.Add(new EasingDoubleKeyFrame(0, KeyTime.FromPercent(1), new CubicEase { EasingMode = EasingMode.EaseInOut }));
        }
        else
        {
            fade.KeyFrames.Add(new DiscreteDoubleKeyFrame(0, KeyTime.FromPercent(1)));
        }
        fade.Completed += (_, _) => layer.Remove(flash);
        flash.BeginAnimation(OpacityProperty, fade);
    }

    /// <summary>Faixa arredondada que passa 12 px das bordas do destino, como o realce das linhas.</summary>
    private sealed class SearchFlashAdorner : Adorner
    {
        private readonly Brush _fill;

        public SearchFlashAdorner(UIElement target, Brush fill) : base(target)
        {
            _fill = fill;
            IsHitTestVisible = false;
        }

        protected override void OnRender(DrawingContext drawingContext)
        {
            var size = AdornedElement.RenderSize;
            drawingContext.DrawRoundedRectangle(_fill, null, new Rect(-12, 0, size.Width + 24, size.Height), 8, 8);
        }
    }
}
