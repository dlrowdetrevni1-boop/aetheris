using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Microsoft.Win32;

namespace DlrowOptimizer;

/// <summary>
/// Resultado de uma etapa da pós-formatação. <see cref="Note"/> explica uma falha ou avisa do
/// que ainda falta, como reiniciar.
/// </summary>
public sealed record PostInstallStepResult(bool Success, string? Note = null);

/// <summary>
/// Pós-formatação: etapas marcáveis que rodam uma depois da outra, cada uma com o próprio
/// resultado. Os ajustes do Windows passam pelos mesmos controladores das telas onde eles
/// moram (Otimizações, Armazenamento, Energia), então aparecem ativos lá depois de aplicados
/// e é por lá que são desfeitos.
/// </summary>
public partial class MainWindow
{
    /// <summary>
    /// Uma etapa e a caixa de seleção dela. O título é o da linha na tela, lido do nome
    /// acessível da caixa, para a confirmação usar as mesmas palavras.
    /// </summary>
    private sealed record PostInstallStep(CheckBox Toggle, Func<IProgress<string>, Task<PostInstallStepResult>> Run)
    {
        public string Title => AutomationProperties.GetName(Toggle);
    }

    private sealed record WingetPackage(string Id, string Name);

    private const int PackageTimeoutMs = 600_000;

    // Códigos do winget que não são falha: o pacote já estava instalado, não havia versão mais
    // nova, ou só falta reiniciar.
    private const int WingetAlreadyInstalled = unchecked((int)0x8A150061);
    private const int WingetNoApplicableUpdate = unchecked((int)0x8A15002B);
    private const int WingetRebootToFinish = unchecked((int)0x8A150109);

    // Códigos de instaladores MSI que o winget às vezes repassa sem traduzir.
    private const int MsiAnotherVersionInstalled = 1638;
    private const int MsiRebootRequired = 3010;
    private const int MsiRebootInitiated = 1641;

    private static readonly WingetPackage[] RuntimePackages =
    [
        new("Microsoft.VCRedist.2015+.x64", "Visual C++ 2015 a 2022 (x64)"),
        new("Microsoft.VCRedist.2015+.x86", "Visual C++ 2015 a 2022 (x86)"),
        new("Microsoft.VCRedist.2013.x64", "Visual C++ 2013 (x64)"),
        new("Microsoft.VCRedist.2013.x86", "Visual C++ 2013 (x86)"),
        new("Microsoft.VCRedist.2012.x64", "Visual C++ 2012 (x64)"),
        new("Microsoft.VCRedist.2012.x86", "Visual C++ 2012 (x86)"),
        new("Microsoft.VCRedist.2010.x64", "Visual C++ 2010 (x64)"),
        new("Microsoft.VCRedist.2010.x86", "Visual C++ 2010 (x86)"),
        new("Microsoft.VCRedist.2008.x64", "Visual C++ 2008 (x64)"),
        new("Microsoft.VCRedist.2008.x86", "Visual C++ 2008 (x86)"),
        new("Microsoft.VCRedist.2005.x64", "Visual C++ 2005 (x64)"),
        new("Microsoft.VCRedist.2005.x86", "Visual C++ 2005 (x86)"),
        new("Microsoft.DirectX", "DirectX de jogos antigos"),
        new("Microsoft.DotNet.DesktopRuntime.8", ".NET Desktop Runtime 8")
    ];

    private static readonly WingetPackage[] UtilityPackages =
    [
        new("7zip.7zip", "7-Zip"),
        new("REALiX.HWiNFO", "HWiNFO"),
        new("Resplendence.LatencyMon", "LatencyMon"),
        new("Notepad++.Notepad++", "Notepad++")
    ];

    private PostInstallStep[]? _postInstallSteps;

    /// <summary>As etapas na ordem em que rodam, que é a ordem da tela.</summary>
    private PostInstallStep[] PostInstallSteps => _postInstallSteps ??=
    [
        new PostInstallStep(PostRestorePointCheckBox, CreatePostInstallRestorePointAsync),
        new PostInstallStep(PostRuntimesCheckBox, progress => InstallPackagesAsync(RuntimePackages, progress)),
        new PostInstallStep(PostUtilitiesCheckBox, progress => InstallPackagesAsync(UtilityPackages, progress)),
        new PostInstallStep(PostGraphicsCheckBox, ApplyPostInstallGraphicsAsync),
        new PostInstallStep(PostStartMenuCheckBox, ApplyPostInstallStartMenuAsync),
        new PostInstallStep(PostStorageCheckBox, ApplyPostInstallStorageAsync),
        new PostInstallStep(PostPowerPlanCheckBox, ApplyPostInstallPowerPlanAsync),
        new PostInstallStep(PostExplorerCheckBox, ApplyPostInstallExplorerAsync)
    ];

    private void PostInstallStep_Changed(object sender, RoutedEventArgs e) => UpdatePostInstallSummary();

    private void TogglePostInstallSteps_Click(object sender, RoutedEventArgs e)
    {
        var allMarked = PostInstallSteps.All(step => step.Toggle.IsChecked == true);
        foreach (var step in PostInstallSteps) step.Toggle.IsChecked = !allMarked;
        UpdatePostInstallSummary();
    }

    private void UpdatePostInstallSummary()
    {
        var marked = PostInstallSteps.Count(step => step.Toggle.IsChecked == true);
        PostInstallSummaryText.Text = marked switch
        {
            0 => "Nenhuma etapa marcada",
            1 => "1 etapa marcada",
            _ => $"{marked} etapas marcadas"
        };
        PostInstallApplyButton.IsEnabled = marked > 0;
        PostInstallToggleAllButton.Content = marked == PostInstallSteps.Length ? "Desmarcar todas" : "Marcar todas";
    }

    private async void OpenOptimizationFromPostInstall_Click(object sender, RoutedEventArgs e) => await OpenOptimizationPageAsync("Basic");

    private void ApplyPostInstall_Click(object sender, RoutedEventArgs e)
    {
        var steps = PostInstallSteps.Where(step => step.Toggle.IsChecked == true).ToArray();
        if (steps.Length == 0) return;

        var dialog = new PostInstallDialog(steps.Select(step => step.Title).ToArray()) { Owner = this };
        dialog.StartRequested += () => RunPostInstallStepsAsync(steps, dialog);
        using (DimForDialog())
        {
            dialog.ShowDialog();
        }
    }

    /// <summary>Roda as etapas em ordem. Uma etapa que falha não interrompe as seguintes.</summary>
    private async Task RunPostInstallStepsAsync(IReadOnlyList<PostInstallStep> steps, PostInstallDialog dialog)
    {
        var done = 0;
        for (var index = 0; index < steps.Count; index++)
        {
            var step = steps[index];
            var row = index;
            dialog.SetRunning(row);

            PostInstallStepResult result;
            try
            {
                result = await step.Run(new Progress<string>(note => dialog.SetNote(row, note)));
            }
            catch (Exception exception)
            {
                AppLogger.Error($"Falha na etapa de pós-formatação: {step.Title}", exception);
                result = new PostInstallStepResult(false, "Parou por um erro inesperado. O registro do Aetheris tem os detalhes.");
            }

            if (result.Success) done++;
            else AppLogger.Warning($"Etapa de pós-formatação não concluída: {step.Title}", result.Note ?? string.Empty);
            dialog.SetResult(row, result);
        }

        dialog.Complete(done, steps.Count);
        var summary = done == steps.Count
            ? "Última aplicação: todas as etapas concluídas."
            : $"Última aplicação: {done} de {steps.Count} etapas concluídas.";
        PostInstallSummaryDetail.Text = summary;
        Notify(summary, done != steps.Count);

        try
        {
            // As outras telas guardam o último estado lido do Windows, e ele acabou de mudar.
            await RefreshOptimizationControllerStateAsync();
            await RefreshCustomizationStateAsync();
            await RefreshPowerPlanAsync();
        }
        catch (Exception exception)
        {
            AppLogger.Warning("O estado dos ajustes não foi relido depois da pós-formatação", exception.Message);
        }
    }

    private async Task<PostInstallStepResult> CreatePostInstallRestorePointAsync(IProgress<string> progress)
    {
        var result = await _restorePoints.CreateAsync();
        // Um ponto que não é novo conta como etapa feita, mas a linha diz o que o Windows respondeu.
        return new PostInstallStepResult(result.Usable, result.Outcome == RestorePointOutcome.Created ? null : result.Message);
    }

    /// <summary>
    /// Instala cada pacote pelo winget. Um pacote que falha não impede os seguintes; a nota diz
    /// quais ficaram de fora.
    /// </summary>
    private static async Task<PostInstallStepResult> InstallPackagesAsync(IReadOnlyList<WingetPackage> packages, IProgress<string> progress)
    {
        var failed = new List<string>();
        var restart = false;
        for (var index = 0; index < packages.Count; index++)
        {
            var package = packages[index];
            progress.Report($"{package.Name}, {index + 1} de {packages.Count}");
            var result = await ProcessRunner.RunCommandAsync(
                "winget.exe",
                new[] { "install", "--id", package.Id, "--exact", "--source", "winget", "--silent", "--accept-package-agreements", "--accept-source-agreements" },
                elevated: true,
                timeoutMs: PackageTimeoutMs);

            if (!result.Started)
            {
                return new PostInstallStepResult(false, "O winget não está disponível neste Windows. Atualize o Instalador de Aplicativo pela Microsoft Store e aplique esta etapa de novo.");
            }

            switch (result.TimedOut ? -1 : result.ExitCode)
            {
                case 0 or WingetAlreadyInstalled or WingetNoApplicableUpdate or MsiAnotherVersionInstalled:
                    break;
                case WingetRebootToFinish or MsiRebootRequired or MsiRebootInitiated:
                    restart = true;
                    break;
                default:
                    AppLogger.Warning($"O winget não instalou {package.Id}", result.FriendlyMessage);
                    failed.Add(package.Name);
                    break;
            }
        }

        var notes = new List<string>(2);
        if (failed.Count > 0) notes.Add($"Não instalados: {string.Join(", ", failed)}.");
        if (restart) notes.Add("Reinicie o computador para terminar a instalação.");
        return new PostInstallStepResult(failed.Count == 0, notes.Count == 0 ? null : string.Join(' ', notes));
    }

    private async Task<PostInstallStepResult> ApplyPostInstallGraphicsAsync(IProgress<string> progress)
    {
        var scheduling = await _optimizationController.ApplyOptimization("Hags", true);
        var gameBar = await _optimizationController.ApplyOptimization("GameBar", true);
        return SummarizePostInstall(
        [
            (scheduling.Success, $"O agendamento de GPU por hardware não mudou. {scheduling.Message}"),
            (gameBar.Success, $"A Game Bar não mudou. {gameBar.Message}")
        ]);
    }

    private async Task<PostInstallStepResult> ApplyPostInstallStartMenuAsync(IProgress<string> progress)
    {
        var webSearch = await _customizationController.ApplyAsync("WebSearch", true);
        var suggestions = await _customizationController.ApplyAsync("RecommendedApps", true);
        return SummarizePostInstall(
        [
            (webSearch.Success, $"Os resultados da web não mudaram. {webSearch.Message}"),
            (suggestions.Success, $"Os aplicativos sugeridos não mudaram. {suggestions.Message}")
        ]);
    }

    private async Task<PostInstallStepResult> ApplyPostInstallStorageAsync(IProgress<string> progress)
    {
        progress.Report("TRIM");
        var trim = await _storageService.EnableTrimAsync();
        progress.Report("Registro de último acesso");
        var lastAccess = await _storageService.SetNtfsLastAccessAsync(disable: true);
        progress.Report("Nomes curtos 8.3");
        var shortNames = await _storageService.SetNtfs8dot3Async(disable: true);
        progress.Report("Reserva de armazenamento");
        var reserve = await _storageService.SetStorageReserveAsync(disable: true);
        var settings = SummarizePostInstall(
        [
            (trim.Success, trim.Message),
            (lastAccess.Success, lastAccess.Message),
            (shortNames.Success, shortNames.Message),
            (reserve.Success, reserve.Message)
        ]);

        // A otimização é um extra: num disco rígido ela demora ou nem se aplica, e isso não
        // desfaz os quatro ajustes acima.
        progress.Report("Otimizando a unidade do sistema");
        var optimize = await _storageService.OptimizeDrivesTrimAsync(Environment.GetEnvironmentVariable("SystemDrive"));
        if (optimize.Success) return settings;
        var pending = "A unidade não foi otimizada agora; isso pode ser feito depois em Componentes, Armazenamento.";
        return settings with { Note = settings.Note is null ? pending : $"{settings.Note} {pending}" };
    }

    private async Task<PostInstallStepResult> ApplyPostInstallPowerPlanAsync(IProgress<string> progress)
    {
        var plan = await _powerPlanService.ApplyPresetAsync("HighPerformance");
        if (!plan.Success)
            return new PostInstallStepResult(false, $"O plano Alto desempenho não foi confirmado como ativo. {EndSentence(plan.Message)}");

        // O índice 0 desliga a suspensão seletiva de USB na tomada; reativar o plano faz o Windows reler o valor.
        var usb = await ProcessRunner.RunCommandAsync("powercfg.exe", "/setacvalueindex SCHEME_CURRENT SUB_USB USBSELECTIVE 0", elevated: true);
        if (usb.Success) usb = await ProcessRunner.RunCommandAsync("powercfg.exe", "/setactive SCHEME_CURRENT", elevated: true);
        // A suspensão de USB faz parte da etapa: sem ela a etapa não conta como concluída.
        return usb.Success
            ? new PostInstallStepResult(true)
            : new PostInstallStepResult(false, "O plano Alto desempenho foi ativado, mas a suspensão seletiva de USB não pôde ser alterada neste computador.");
    }

    private static Task<PostInstallStepResult> ApplyPostInstallExplorerAsync(IProgress<string> progress) => Task.Run(() =>
    {
        const string advanced = @"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced";
        var extensions = RegistryService.SetDword(Registry.CurrentUser, advanced, "HideFileExt", 0);
        var startFolder = RegistryService.SetDword(Registry.CurrentUser, advanced, "LaunchTo", 1);
        var animations = RegistryService.SetDword(Registry.CurrentUser, advanced, "TaskbarAnimations", 0);
        return extensions.Success && startFolder.Success && animations.Success
            ? new PostInstallStepResult(true, "Aparece depois de sair e entrar de novo na conta do Windows.")
            : new PostInstallStepResult(false, "O Windows recusou parte das alterações do Explorador de Arquivos.");
    });

    /// <summary>
    /// Uma etapa feita de vários ajustes só está concluída quando todos foram aplicados; a
    /// nota junta o que cada falha informou.
    /// </summary>
    private static PostInstallStepResult SummarizePostInstall(IReadOnlyList<(bool Success, string Message)> parts)
    {
        var failures = parts.Where(part => !part.Success).Select(part => EndSentence(part.Message)).ToArray();
        return failures.Length == 0 ? new PostInstallStepResult(true) : new PostInstallStepResult(false, string.Join(' ', failures));
    }
}
