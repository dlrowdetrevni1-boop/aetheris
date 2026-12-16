using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Media;

namespace DlrowOptimizer;

/// <summary>
/// Reparo: cada linha da tela é uma tarefa com botão, andamento e resultado. Só uma roda por
/// vez, porque SFC e DISM disputam o mesmo repositório de componentes e redefinir o Windows
/// Update no meio de um DISM tira dele a fonte dos arquivos.
/// </summary>
public partial class MainWindow
{
    /// <summary>
    /// Uma tarefa de reparo e os controles da linha dela. <see cref="Title"/> é o título da
    /// linha, que já é um verbo ("Verificar os arquivos do sistema") e nomeia o botão para
    /// leitores de tela. <see cref="Confirm"/> pergunta antes, quando a tarefa pede.
    /// </summary>
    private sealed record RepairJob(
        string Title,
        Button Button,
        ProgressBar Progress,
        TextBlock Status,
        bool Cancellable,
        Func<IProgress<RepairProgressUpdate>, CancellationToken, Task<RepairResult>> Run,
        Func<bool>? Confirm = null);

    private RepairJob[]? _repairJobs;

    private RepairJob? _runningRepair;

    private CancellationTokenSource? _repairCancellation;

    private Task? _repairTask;

    private bool _closeAfterRepair;

    private RepairJob[] RepairJobs => _repairJobs ??=
    [
        new RepairJob("Verificar os arquivos do sistema", RepairSfcButton, RepairSfcProgress, RepairSfcStatusText, Cancellable: true, _repairService.RunSfcAsync),
        new RepairJob("Reparar a imagem do Windows", RepairDismButton, RepairDismProgress, RepairDismStatusText, Cancellable: true, _repairService.RunDismAsync),
        new RepairJob("Verificar o disco do sistema", RepairDiskButton, RepairDiskProgress, RepairDiskStatusText, Cancellable: true, _repairService.ScanSystemDriveAsync),
        // Parar no meio deixaria os serviços de atualização desligados ou a pasta pela metade.
        new RepairJob("Redefinir o Windows Update", RepairUpdateButton, RepairUpdateProgress, RepairUpdateStatusText, Cancellable: false, _repairService.ResetWindowsUpdateAsync, ConfirmWindowsUpdateReset),
        new RepairJob("Redefinir o cache da Microsoft Store", RepairStoreButton, RepairStoreProgress, RepairStoreStatusText, Cancellable: false, _repairService.ResetStoreCacheAsync),
        new RepairJob("Reiniciar o spooler de impressão", RepairSpoolerButton, RepairSpoolerProgress, RepairSpoolerStatusText, Cancellable: false, _repairService.RestartPrintSpoolerAsync),
        new RepairJob("Religar serviços desativados por otimizadores", RepairServicesButton, RepairServicesProgress, RepairServicesStatusText, Cancellable: false, _repairService.StartGuardedServicesAsync)
    ];

    private bool ConfirmWindowsUpdateReset() => CleanConfirmationDialog.Confirm(
        this,
        "Redefinir o Windows Update?",
        "Os serviços de atualização param por alguns segundos e a pasta SoftwareDistribution é guardada com outro nome. O Windows cria outra e baixa de novo o que estiver pendente. As atualizações já instaladas continuam instaladas.",
        "Redefinir");

    private async void RepairJob_Click(object sender, RoutedEventArgs e)
    {
        var job = RepairJobs.FirstOrDefault(candidate => ReferenceEquals(candidate.Button, sender));
        if (job is null) return;

        if (ReferenceEquals(_runningRepair, job))
        {
            // O botão da tarefa em andamento é o de cancelar.
            _repairCancellation?.Cancel();
            job.Button.IsEnabled = false;
            job.Status.Text = "Cancelando";
            return;
        }

        if (_runningRepair is not null) return;
        if (job.Confirm is { } confirm && !confirm()) return;
        // O diálogo de confirmação roda o próprio laço de mensagens: outra tarefa pode ter começado.
        if (_runningRepair is not null) return;
        _repairTask = RunRepairJobAsync(job);
        await _repairTask;
    }

    /// <summary>
    /// Fechar a janela no meio de um reparo. Devolve verdadeiro quando ela deve ficar aberta:
    /// a tarefa que aceita parar é cancelada depois de uma confirmação, a que não aceita
    /// termina primeiro, e nos dois casos a janela fecha sozinha em seguida. Sair direto
    /// deixaria a ferramenta do Windows rodando sem ninguém para ler o resultado.
    /// </summary>
    private bool HoldCloseForRepair()
    {
        if (_runningRepair is not { } job || _repairTask is not { } task) return false;
        if (_closeAfterRepair) return true;

        if (job.Cancellable)
        {
            var close = CleanConfirmationDialog.Confirm(
                this,
                "Fechar o Aetheris?",
                $"A tarefa \"{job.Title}\" ainda está em andamento e vai ser cancelada.",
                "Fechar e cancelar");
            if (!close) return true;
            // A tarefa pode ter terminado com o diálogo aberto; aí não há mais o que esperar.
            if (!ReferenceEquals(_runningRepair, job)) return false;
            _repairCancellation?.Cancel();
            job.Button.IsEnabled = false;
            job.Status.Text = "Cancelando";
        }
        else
        {
            SetStatus($"{job.Title}: terminando. O Aetheris fecha em seguida.");
        }

        _closeAfterRepair = true;
        _ = CloseAfterRepairAsync(task);
        return true;
    }

    private async Task CloseAfterRepairAsync(Task repair)
    {
        // RunRepairJobAsync trata as próprias falhas; o que importa aqui é só o fim dela.
        await repair;
        Close();
    }

    private async Task RunRepairJobAsync(RepairJob job)
    {
        using var cancellation = new CancellationTokenSource();
        _repairCancellation = cancellation;
        _runningRepair = job;

        var idleLabel = job.Button.Content;
        foreach (var other in RepairJobs) other.Button.IsEnabled = ReferenceEquals(other, job) && job.Cancellable;
        if (job.Cancellable)
        {
            job.Button.Content = "Cancelar";
            AutomationProperties.SetName(job.Button, $"Cancelar: {job.Title}");
        }

        job.Progress.Value = 0;
        job.Progress.IsIndeterminate = true;
        job.Progress.Visibility = Visibility.Visible;
        job.Status.Foreground = ResolveThemeBrush("ThemeTextMid", Color.FromRgb(0xA9, 0xAC, 0xB8));
        job.Status.Text = "Iniciando";
        job.Status.Visibility = Visibility.Visible;
        SetStatus($"{job.Title}: em andamento");

        // O Progress entrega na thread da tela, mas fora de ordem com o fim da tarefa: um
        // aviso atrasado não pode escrever por cima do resultado.
        var progress = new Progress<RepairProgressUpdate>(update =>
        {
            if (!ReferenceEquals(_runningRepair, job) || cancellation.IsCancellationRequested) return;
            job.Status.Text = update.Message;
            if (update.Percent is not double percent) return;
            job.Progress.IsIndeterminate = false;
            job.Progress.Value = percent;
        });

        RepairResult result;
        try
        {
            result = await job.Run(progress, cancellation.Token);
        }
        catch (Exception exception)
        {
            AppLogger.Error($"Falha no reparo: {job.Title}", exception);
            result = new RepairResult(false, -1, "O reparo parou por um erro inesperado. O registro do Aetheris tem os detalhes.");
        }

        var cancelled = cancellation.IsCancellationRequested;
        _runningRepair = null;
        _repairCancellation = null;

        job.Button.Content = idleLabel;
        AutomationProperties.SetName(job.Button, job.Title);
        foreach (var other in RepairJobs) other.Button.IsEnabled = true;
        job.Progress.IsIndeterminate = false;
        job.Progress.Visibility = Visibility.Collapsed;

        // Cancelar foi um pedido de quem usa, não uma falha: fica sem cor de aviso.
        var failed = !result.Success && !cancelled;
        job.Status.Text = result.Message;
        job.Status.Foreground = failed
            ? ResolveThemeBrush("WarningBrush", Color.FromRgb(0xE8, 0xC1, 0x77))
            : ResolveThemeBrush(cancelled ? "ThemeTextMid" : "ThemeTextStrong", Color.FromRgb(0xEE, 0xEF, 0xF3));
        // A linha da tarefa já mostra a frase do resultado. Quem saiu da tela durante a tarefa
        // recebe o aviso flutuante; a falha aparece nele em qualquer tela.
        var summary = cancelled ? $"{job.Title}: cancelado" : failed ? $"{job.Title}: {result.Message}" : $"{job.Title}: concluído";
        if (cancelled) SetStatus(summary);
        else Notify(summary, failed, floating: _currentPage != nameof(RepairPage));
        UIElementAutomationPeer.FromElement(job.Status)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }
}
