using System.Diagnostics;
using System.Text;
using DlrowOptimizer;

/// <summary>
/// Testa a leitura de programas de console pelo pseudoconsole: primeiro a lógica da tela e do
/// andamento, depois processos de verdade no Windows desta máquina. O último bloco roda o SFC,
/// o DISM e o CHKDSK por alguns segundos e precisa de administrador.
/// </summary>
internal static class Program
{
    private static async Task<int> Main()
    {
        Console.OutputEncoding = Encoding.UTF8;
        var run = new TestRun();

        ScreenTests.Run(run);
        ProgressTests.Run(run);
        await ConsoleTests.RunAsync(run);

        Console.WriteLine($"\nResultado: {run.Passed} aprovados; {run.Failed} falharam; {run.Skipped} pulados.");
        return run.Failed == 0 ? 0 : 1;
    }
}

internal static class ConsoleTests
{
    private static readonly string Cmd = Path.Combine(Environment.SystemDirectory, "cmd.exe");

    public static async Task RunAsync(TestRun run)
    {
        if (!PseudoConsoleRunner.IsSupported)
        {
            run.Skip("Processos reais pelo pseudoconsole", "este Windows é anterior ao 10 1809");
            return;
        }

        await run.CheckAsync("A saída de um comando chega pela tela", async () =>
        {
            var result = await Run(Cmd, "/d /c \"echo alfa&echo beta\"");
            Expect.Equal(0, result.ExitCode, "código de saída");
            var lines = result.Output.Split(Environment.NewLine);
            Expect.True(lines.Contains("alfa") && lines.Contains("beta"), $"saída: {Visible(result.Output)}");
        });

        await run.CheckAsync("O código de saída é o do processo", async () =>
        {
            var result = await Run(Cmd, "/d /c exit 7");
            Expect.Equal(7, result.ExitCode, "código de saída");
        });

        await run.CheckAsync("A saída chega enquanto o processo ainda roda", async () =>
        {
            var clock = Stopwatch.StartNew();
            TimeSpan? firstSeen = null;
            var secondWasThere = false;

            var result = await Run(Cmd, "/d /c \"echo primeiro&ping -n 4 127.0.0.1 >nul&echo segundo\"", lines =>
            {
                if (firstSeen is not null || !lines.Contains("primeiro")) return;
                firstSeen = clock.Elapsed;
                secondWasThere = lines.Contains("segundo");
            });

            var finished = clock.Elapsed;
            Expect.True(firstSeen is not null, $"'primeiro' nunca apareceu. Saída: {Visible(result.Output)}");
            Expect.True(!secondWasThere, "'segundo' já estava na tela quando 'primeiro' chegou");
            Expect.True(finished - firstSeen!.Value > TimeSpan.FromSeconds(1.5),
                $"'primeiro' chegou aos {firstSeen.Value.TotalSeconds:0.0} s e o processo terminou aos {finished.TotalSeconds:0.0} s");
            Expect.True(result.Output.Split(Environment.NewLine).Contains("segundo"), $"saída: {Visible(result.Output)}");
        });

        await run.CheckAsync("Linha repintada no lugar mostra cada valor, e o que vem depois é o veredito", async () =>
        {
            var updates = new List<RepairProgressUpdate>();
            var tracker = new RepairProgressTracker(new Recorder(updates));
            var raw = new StringBuilder();
            const string script = "foreach ($i in 1..4) { [Console]::Write([char]13 + 'Etapa ' + ($i * 25) + '%'); Start-Sleep -Milliseconds 400 }; [Console]::WriteLine(); [Console]::WriteLine('pronto')";

            var result = await PseudoConsoleRunner.RunAsync(
                Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"),
                $"-NoProfile -NonInteractive -Command \"{script}\"",
                tracker.ReportScreen,
                onRawOutput: text => raw.Append(text)) ?? throw new InvalidOperationException("o pseudoconsole não foi criado");

            Console.WriteLine($"      fluxo do console: {Visible(raw.ToString(), 900)}");
            Expect.Equal(0, result.ExitCode, "código de saída");
            Expect.Lines(Percents(updates), "25", "50", "75", "100");
            Expect.Equal("pronto", tracker.Summary, "veredito");
        });

        await run.CheckAsync("Cancelar encerra o processo", async () =>
        {
            using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(1.5));
            var clock = Stopwatch.StartNew();
            var result = await Run(Cmd, "/d /c ping -n 60 127.0.0.1", cancellationToken: cancellation.Token);
            Expect.True(clock.Elapsed < TimeSpan.FromSeconds(15), $"levou {clock.Elapsed.TotalSeconds:0.0} s para voltar");
            Expect.True(result.Failure is not null && !result.Success, "o resultado não indica o cancelamento");
        });

        await run.CheckAsync("Programa que não existe é falha de início, não de pseudoconsole", async () =>
        {
            var result = await Run(Path.Combine(Environment.SystemDirectory, "aetheris-nao-existe.exe"), string.Empty);
            Expect.True(!result.Started, "o resultado diz que o processo iniciou");
        });

        if (!ProcessRunner.IsAdministrator())
        {
            run.Skip("SFC, DISM e CHKDSK informam a porcentagem enquanto rodam", "precisa de administrador");
            return;
        }

        await run.CheckAsync("SFC informa a porcentagem enquanto verifica", () => ExpectLiveProgress("sfc.exe", "/scannow", 150));
        await run.CheckAsync("CHKDSK informa a porcentagem enquanto verifica", () => ExpectLiveProgress("chkdsk.exe", $"{SystemDrive} /scan", 90));
        await run.CheckAsync("DISM informa a porcentagem enquanto verifica", () => ExpectLiveProgress("DISM.exe", "/Online /Cleanup-Image /ScanHealth", 150));

        // Medida, não teste: interromper o DISM deixa o serviço de reparo do Windows ocupado, e o
        // SFC iniciado em seguida pode ficar à espera sem escrever nenhuma porcentagem.
        WriteServicingProcesses("depois de interromper o DISM");
        var afterDism = await MeasureLiveProgress("sfc.exe", "/scannow", 75);
        Console.WriteLine($"      medida: SFC logo depois do DISM interrompido: primeira porcentagem aos {Seconds(afterDism.FirstPercent)}");
        Console.WriteLine($"      tela ao encerrar: {Visible(afterDism.Screen, 700)}");
        WriteServicingProcesses("no fim da medida");
    }

    /// <summary>Os processos do serviço de reparo do Windows e o tempo de processador de cada um.</summary>
    private static void WriteServicingProcesses(string moment)
    {
        var found = new List<string>();
        foreach (var name in new[] { "TiWorker", "TrustedInstaller", "DismHost" })
        {
            foreach (var process in Process.GetProcessesByName(name))
            {
                using (process)
                {
                    try { found.Add($"{name} ({process.Id}, {process.TotalProcessorTime.TotalSeconds:0.0} s de processador)"); }
                    catch (Exception exception) when (exception is InvalidOperationException or System.ComponentModel.Win32Exception)
                    {
                        found.Add($"{name} ({process.Id})");
                    }
                }
            }
        }

        Console.WriteLine($"      serviço de reparo {moment}: {(found.Count == 0 ? "nenhum processo" : string.Join("; ", found))}");
    }

    private static string Seconds(TimeSpan? elapsed) => elapsed is null ? "nunca" : $"{elapsed.Value.TotalSeconds:0.0} s";

    private static string SystemDrive => Environment.GetEnvironmentVariable("SystemDrive") ?? "C:";

    /// <summary>
    /// Roda a ferramenta até a primeira porcentagem, ou até o prazo, e a encerra. Registra em
    /// quanto tempo o andamento chegou e o começo do fluxo que o console entregou.
    /// </summary>
    private static async Task ExpectLiveProgress(string tool, string arguments, int limitSeconds)
    {
        var measured = await MeasureLiveProgress(tool, arguments, limitSeconds);
        Console.WriteLine($"      {tool}: primeira porcentagem aos {Seconds(measured.FirstPercent)}; avisos: {string.Join(", ", measured.Percents)}");
        Console.WriteLine($"      tela ao encerrar: {Visible(measured.Screen, 700)}");
        Console.WriteLine($"      fluxo do console: {Visible(measured.Stream, 700)}");

        Expect.True(measured.FirstPercent is not null, $"nenhuma porcentagem em {limitSeconds} s");
    }

    private sealed record LiveProgress(TimeSpan? FirstPercent, IReadOnlyList<string> Percents, string Screen, string Stream);

    private static async Task<LiveProgress> MeasureLiveProgress(string tool, string arguments, int limitSeconds)
    {
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(limitSeconds));
        var updates = new List<RepairProgressUpdate>();
        var clock = Stopwatch.StartNew();
        TimeSpan? firstPercent = null;
        var raw = new StringBuilder();

        // Três segundos depois da primeira porcentagem já mostram se ela continua chegando.
        var tracker = new RepairProgressTracker(new Recorder(updates, () =>
        {
            if (firstPercent is not null) return;
            firstPercent = clock.Elapsed;
            cancellation.CancelAfter(TimeSpan.FromSeconds(3));
        }));

        var result = await PseudoConsoleRunner.RunAsync(
            Path.Combine(Environment.SystemDirectory, tool),
            arguments,
            tracker.ReportScreen,
            cancellation.Token,
            text => { lock (raw) if (raw.Length < 4000) raw.Append(text); }) ?? throw new InvalidOperationException("o pseudoconsole não foi criado");

        string head;
        lock (raw) head = raw.ToString();
        return new LiveProgress(firstPercent, Percents(updates), result.Output, head);
    }

    private static async Task<ProcessRunResult> Run(
        string fileName,
        string arguments,
        Action<IReadOnlyList<string>>? onScreen = null,
        CancellationToken cancellationToken = default) =>
        await PseudoConsoleRunner.RunAsync(fileName, arguments, onScreen ?? (_ => { }), cancellationToken)
        ?? throw new InvalidOperationException("o pseudoconsole não foi criado");

    private static List<string> Percents(List<RepairProgressUpdate> updates)
    {
        lock (updates) return updates.Select(update => $"{update.Percent}").ToList();
    }

    /// <summary>Mostra os caracteres de controle de um texto, para o registro do teste.</summary>
    private static string Visible(string text, int limit = 400)
    {
        var builder = new StringBuilder();
        foreach (var character in text.Length > limit ? text[..limit] : text)
        {
            builder.Append(character switch
            {
                '\u001b' => "<ESC>",
                '\r' => "<CR>",
                '\n' => "<LF>",
                '\b' => "<BS>",
                '\a' => "<BEL>",
                < ' ' => $"<{(int)character:X2}>",
                _ => character.ToString()
            });
        }

        return text.Length > limit ? builder.Append('…').ToString() : builder.ToString();
    }

    private sealed class Recorder(List<RepairProgressUpdate> updates, Action? onReport = null) : IProgress<RepairProgressUpdate>
    {
        public void Report(RepairProgressUpdate value)
        {
            lock (updates) updates.Add(value);
            onReport?.Invoke();
        }
    }
}
