using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace DlrowOptimizer;

/// <summary>
/// Telas em que os interruptores só são gravados quando o usuário aplica: Processador,
/// Entrada e os ajustes de TCP/IP da tela Rede.
/// </summary>
public partial class MainWindow
{
    /// <summary>
    /// Um interruptor que espera o botão de aplicar. <see cref="IsApplied"/> responde com o
    /// estado lido do Windows; <see cref="ApplyAsync"/> grava e devolve a mensagem do serviço.
    /// </summary>
    private sealed record PendingRow(
        ToggleButton Toggle,
        TextBlock State,
        Func<bool> IsApplied,
        Func<bool, Task<(bool Success, string Message)>> ApplyAsync)
    {
        public string Title => AutomationProperties.GetName(Toggle);

        public bool Requested => Toggle.IsChecked == true;

        public bool IsPending => Requested != IsApplied();
    }

    /// <summary>As linhas de uma tela e a barra de ação que resume o que falta aplicar.</summary>
    private sealed record PendingPage(string Title, PendingRow[] Rows, TextBlock Headline, TextBlock Detail, Button Apply);

    /// <summary>
    /// Uma leitura do Windows e as telas que dependem dela. Guarda o que o usuário mexeu e
    /// ainda não aplicou, escreve o estado de cada linha e o resumo de cada barra de ação, e
    /// aplica conferindo cada ajuste com uma nova leitura.
    /// </summary>
    private sealed class PendingSwitches
    {
        private readonly MainWindow _window;
        private readonly Func<Task> _readAsync;
        private readonly Func<bool> _hasState;
        private readonly Func<string?> _readError;
        private readonly PendingPage[] _pages;

        /// <summary>Interruptores que o usuário mexeu e ainda não aplicou.</summary>
        private readonly HashSet<ToggleButton> _edited = new();

        private bool _synchronizing;

        /// <param name="readAsync">Relê o Windows e guarda o resultado; não lança.</param>
        /// <param name="hasState">Se já existe uma leitura para comparar com os interruptores.</param>
        /// <param name="readError">A mensagem da última leitura, quando ela falhou.</param>
        public PendingSwitches(MainWindow window, Func<Task> readAsync, Func<bool> hasState, Func<string?> readError, params PendingPage[] pages)
        {
            _window = window;
            _readAsync = readAsync;
            _hasState = hasState;
            _readError = readError;
            _pages = pages;
        }

        public bool Applying { get; private set; }

        /// <summary>
        /// Relê o Windows e alinha os interruptores; o que o usuário mexeu e ainda não aplicou
        /// continua como ele deixou. Durante uma aplicação a chamada é ignorada: quem aplica
        /// faz as próprias leituras e alinha tudo ao terminar.
        /// </summary>
        public async Task RefreshAsync()
        {
            if (Applying) return;
            await _readAsync();
            if (Applying) return;
            Sync();
        }

        public void ToggleChanged(object sender)
        {
            if (_synchronizing || !_window.IsLoaded) return;
            if (sender is ToggleButton toggle) _edited.Add(toggle);
            ShowSummaries();
        }

        public async Task ApplyAsync(PendingPage page)
        {
            if (Applying) return;
            var changes = page.Rows.Where(row => row.IsPending).Select(row => (Row: row, Enable: row.Requested)).ToList();
            if (changes.Count == 0) return;

            Applying = true;
            foreach (var other in _pages) other.Apply.IsEnabled = false;
            _window.BeginOperationProgress(page.Title, "Gravando e conferindo cada ajuste");
            var failures = new List<string>();
            var confirmed = 0;
            try
            {
                for (var index = 0; index < changes.Count; index++)
                {
                    var (row, enable) = changes[index];
                    _window.SetRowBusy(row.State, enable);
                    _window.UpdateOperationProgress(index * 100d / changes.Count, row.Title);
                    var outcome = await ApplyAndVerifyAsync(row, enable);
                    if (outcome.Success) confirmed++;
                    else failures.Add($"{row.Title}: {outcome.Message}");
                }
            }
            catch (Exception exception)
            {
                AppLogger.Error($"Falha ao aplicar ajustes de {page.Title}.", exception);
                failures.Add(exception.Message);
            }
            finally
            {
                Applying = false;
            }

            // O que acabou de ser tentado volta a espelhar o Windows, tenha dado certo ou não.
            foreach (var (row, _) in changes) _edited.Remove(row.Toggle);
            await _readAsync();
            Sync();

            var summary = failures.Count == 0
                ? confirmed == 1 ? "1 ajuste aplicado e confirmado pelo Windows" : $"{confirmed} ajustes aplicados e confirmados pelo Windows"
                : $"{confirmed} de {changes.Count} ajustes confirmados pelo Windows";
            await _window.CompleteOperationProgressAsync(page.Title, summary, failures.Count == 0);
            _window.SetStatus(summary);
            _window._toastManager.Show(failures.Count == 0 ? $"{summary}." : $"{summary}. {string.Join(" ", failures)}", failures.Count > 0);
        }

        private bool StateKnown => _readError() is null && _hasState();

        private void Sync()
        {
            if (StateKnown)
            {
                _synchronizing = true;
                try
                {
                    foreach (var row in _pages.SelectMany(page => page.Rows))
                    {
                        // Uma escolha ainda não aplicada continua de pé; o resto espelha o Windows.
                        if (_edited.Contains(row.Toggle) && row.IsPending) continue;
                        _edited.Remove(row.Toggle);
                        row.Toggle.IsChecked = row.IsApplied();
                    }
                }
                finally
                {
                    _synchronizing = false;
                }
            }
            ShowSummaries();
        }

        private void ShowSummaries()
        {
            foreach (var page in _pages) ShowSummary(page);
        }

        /// <summary>Estado de cada linha e o resumo da barra de ação de uma tela.</summary>
        private void ShowSummary(PendingPage page)
        {
            if (!StateKnown)
            {
                page.Apply.IsEnabled = false;
                if (_readError() is not { } error) return;
                page.Headline.Text = "O estado do Windows não foi lido";
                page.Detail.Text = error;
                return;
            }

            var active = 0;
            var pending = 0;
            foreach (var row in page.Rows)
            {
                var applied = row.IsApplied();
                if (applied) active++;
                if (row.IsPending) pending++;
                _window.SetRowState(row.State, applied, row.IsPending);
            }

            page.Apply.IsEnabled = pending > 0 && !Applying;
            if (Applying) return;

            page.Headline.Text = pending switch
            {
                0 => $"{active} de {page.Rows.Length} ajustes ativos",
                1 => "1 alteração pendente",
                _ => $"{pending} alterações pendentes"
            };
            page.Detail.Text = pending == 0
                ? "Os interruptores mostram o que vale no Windows agora."
                : "Nada foi gravado ainda.";
        }

        /// <summary>
        /// Grava, relê e confere. O Windows às vezes só aceita na segunda gravação, por isso
        /// há uma nova tentativa antes de a linha ser dada como não confirmada.
        /// </summary>
        private async Task<(bool Success, string Message)> ApplyAndVerifyAsync(PendingRow row, bool enable)
        {
            var refusal = string.Empty;
            for (var attempt = 0; attempt < 2; attempt++)
            {
                if (attempt > 0) await Task.Delay(120);
                var result = await row.ApplyAsync(enable);
                await _readAsync();
                if (_readError() is null && row.IsApplied() == enable) return (true, result.Message);
                // Só a recusa do serviço explica a falha; um "aplicado" que a leitura não confirma não explica nada.
                refusal = result.Success ? string.Empty : result.Message;
            }

            return (false, string.IsNullOrWhiteSpace(refusal) ? "o Windows não confirmou o estado pedido." : refusal);
        }
    }
}
