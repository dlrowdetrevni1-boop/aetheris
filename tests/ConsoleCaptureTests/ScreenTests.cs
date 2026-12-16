using DlrowOptimizer;

/// <summary>
/// A tela de terminal e a leitura do andamento, sem depender do Windows: cada caso entrega um
/// fluxo como o console o escreveria e confere as linhas que saem.
/// </summary>
internal static class ScreenTests
{
    private const string Esc = "\u001b";

    public static void Run(TestRun run)
    {
        run.Check("Linhas simples viram linhas", () =>
            Expect.Lines(Screen("um\r\ndois\r\n"), "um", "dois"));

        run.Check("Retorno de carro repinta a mesma linha", () =>
            Expect.Lines(Screen("Verification 1% complete.\rVerification 2% complete."), "Verification 2% complete."));

        run.Check("Backspace repinta o fim da linha", () =>
            Expect.Lines(Screen("10%\b\b\b11%"), "11%"));

        run.Check("Posicionamento troca só o caractere que mudou", () =>
            Expect.Lines(Screen($"Verification 12% complete.{Esc}[1;15H3"), "Verification 13% complete."));

        run.Check("Apagar até o fim da linha", () =>
            Expect.Lines(Screen($"abcdef\r{Esc}[Kxy"), "xy"));

        run.Check("Limpar a tela e voltar ao início", () =>
            Expect.Lines(Screen($"lixo\r\nmais{Esc}[2J{Esc}[Hok"), "ok"));

        run.Check("Sequência partida entre dois trechos", () =>
        {
            var screen = new TerminalScreen(40, 5);
            screen.Write("abc\r" + Esc);
            screen.Write("[");
            screen.Write("2");
            screen.Write("Kz");
            Expect.Lines(screen.Lines(), "z");
        });

        run.Check("Título da janela não vira texto", () =>
        {
            Expect.Lines(Screen($"{Esc}]0;C:\\Windows\\system32\\sfc.exe\atexto"), "texto");
            Expect.Lines(Screen($"{Esc}]0;título{Esc}\\texto"), "texto");
        });

        run.Check("Cores e modos privados são ignorados", () =>
            Expect.Lines(Screen($"{Esc}[?25l{Esc}[38;2;1;2;3mverde{Esc}[m{Esc}[?25h{Esc}[?9001h{Esc}[1 q"), "verde"));

        run.Check("Conjunto de caracteres não vira texto", () =>
            Expect.Lines(Screen($"{Esc}(Babc{Esc}=def"), "abcdef"));

        run.Check("Rolagem guarda as linhas que saíram por cima", () =>
        {
            var screen = new TerminalScreen(20, 3);
            screen.Write("1\r\n2\r\n3\r\n4\r\n5");
            Expect.Lines(screen.Lines(), "1", "2", "3", "4", "5");
        });

        run.Check("Última coluna não gera linha em branco", () =>
        {
            var screen = new TerminalScreen(5, 4);
            screen.Write("abcde\r\nfg");
            Expect.Lines(screen.Lines(), "abcde", "fg");
        });

        run.Check("Texto maior que a largura continua na linha seguinte", () =>
        {
            var screen = new TerminalScreen(5, 4);
            screen.Write("abcdefg");
            Expect.Lines(screen.Lines(), "abcde", "fg");
        });

        run.Check("Apagar caracteres no meio", () =>
            Expect.Lines(Screen($"abcdef{Esc}[1;3H{Esc}[2X"), "ab  ef"));

        run.Check("Remover e inserir caracteres", () =>
        {
            Expect.Lines(Screen($"abcdef{Esc}[1;2H{Esc}[2P"), "adef");
            Expect.Lines(Screen($"abcdef{Esc}[1;2H{Esc}[2@"), "a  bcdef");
        });

        run.Check("Inserir e remover linhas", () =>
        {
            var screen = new TerminalScreen(20, 6);
            screen.Write($"1\r\n2\r\n3{Esc}[2;1H{Esc}[L");
            Expect.Lines(screen.Lines(), "1", "", "2", "3");
            screen.Write($"{Esc}[M");
            Expect.Lines(screen.Lines(), "1", "2", "3");
        });

        run.Check("Margens limitam a rolagem", () =>
        {
            var screen = new TerminalScreen(20, 4);
            screen.Write($"a\r\nb\r\nc\r\nd{Esc}[2;3r{Esc}[3;1H\n");
            Expect.Lines(screen.Lines(), "a", "c", "", "d");
        });

        run.Check("Quebra de linha sem retorno mantém a coluna", () =>
            Expect.Lines(Screen("ab\ncd"), "ab", "  cd"));

        run.Check("Modo 20 faz a quebra voltar à primeira coluna", () =>
            Expect.Lines(Screen($"{Esc}[20hab\ncd"), "ab", "cd"));

        run.Check("Movimentos relativos do cursor", () =>
            Expect.Lines(Screen($"abc\r\ndef{Esc}[A{Esc}[2DX{Esc}[B{Esc}[GY{Esc}[2CZ"), "aXc", "YefZ"));

        run.Check("Salvar e restaurar o cursor", () =>
            Expect.Lines(Screen($"ab{Esc}7\r\nlinha{Esc}8c"), "abc", "linha"));

        run.Check("Pedidos de estado recebem resposta", () =>
        {
            var replies = new List<string>();
            var screen = new TerminalScreen(40, 5) { Reply = replies.Add };
            screen.Write($"ab\r\ncde{Esc}[6n{Esc}[c{Esc}[5n{Esc}[>c");
            Expect.Lines(replies, $"{Esc}[2;4R", $"{Esc}[?1;0c", $"{Esc}[0n");
        });

        run.Check("Sequência sem fim não engole o texto", () =>
        {
            var screen = new TerminalScreen(300, 5);
            screen.Write(Esc + "[" + new string('1', 200) + "texto");
            var lines = screen.Lines();
            Expect.True(lines.Count == 1 && lines[0].EndsWith("texto", StringComparison.Ordinal), $"veio: {string.Join(" | ", lines)}");
        });

        run.Check("Barra do DISM repintada no lugar", () =>
            Expect.Lines(
                Screen("[=====                      10.0%                          ] \r[===========                20.0%                          ] "),
                "[===========                20.0%                          ]"));

        run.Check("Quadro inicial do console seguido de texto", () =>
            Expect.Lines(
                Screen($"{Esc}[?25l{Esc}[2J{Esc}[m{Esc}[H\r\nBeginning system scan.{Esc}]0;sfc{Esc}\\{Esc}[?25h\r\n\r\nVerification 7% complete.{Esc}[4;14H8"),
                "", "Beginning system scan.", "", "Verification 8% complete."));
    }

    private static IReadOnlyList<string> Screen(string stream)
    {
        var screen = new TerminalScreen(80, 10);
        screen.Write(stream);
        return screen.Lines();
    }
}

/// <summary>O andamento e o veredito tirados da saída do SFC, do DISM e do CHKDSK.</summary>
internal static class ProgressTests
{
    public static void Run(TestRun run)
    {
        run.Check("SFC na tela: a porcentagem sobe e o veredito é a frase depois dela", () =>
        {
            var (tracker, updates) = Tracker();
            string[] header = ["", "Beginning system scan.  This process will take some time.", "", "Beginning verification phase of system scan."];

            tracker.ReportScreen(header);
            Expect.Equal(0, updates.Count, "avisos antes da primeira porcentagem");
            Expect.Equal(null, tracker.Summary, "veredito antes da primeira porcentagem");

            tracker.ReportScreen([.. header, "Verification 4% complete."]);
            tracker.ReportScreen([.. header, "Verification 100% complete.", "", "Windows Resource Protection did not find any integrity violations."]);

            Expect.Lines(updates.Select(update => $"{update.Message}/{update.Percent}").ToList(), "4%/4", "100%/100");
            Expect.Equal("Windows Resource Protection did not find any integrity violations.", tracker.Summary, "veredito");
        });

        run.Check("A barra não volta quando a ferramenta recomeça a contagem", () =>
        {
            var (tracker, updates) = Tracker();
            tracker.ReportScreen(["[====  40.0%      ]"]);
            tracker.ReportScreen(["[=     12.0%      ]"]);
            tracker.ReportScreen(["[====  41.5%      ]"]);
            Expect.Lines(updates.Select(update => update.Message).ToList(), "40%", "41%");
        });

        run.Check("O mesmo ponto percentual não repete o aviso", () =>
        {
            var (tracker, updates) = Tracker();
            tracker.ReportScreen(["[==  12,1%  ]"]);
            tracker.ReportScreen(["[==  12,9%  ]"]);
            Expect.Lines(updates.Select(update => update.Message).ToList(), "12%");
        });

        run.Check("CHKDSK: vale o total, não o estágio", () =>
        {
            var (tracker, updates) = Tracker();
            tracker.ReportScreen(["Stage 1: Examining basic file system structure ...", "Progress: 2561 of 1392384 done; Stage: 32%; Total: 11%; ETA:   1:06:54 .."]);
            Expect.Lines(updates.Select(update => update.Message).ToList(), "11%");
        });

        run.Check("DISM: o veredito vem na linha da barra", () =>
        {
            var (tracker, _) = Tracker();
            tracker.ReportScreen(
            [
                "Deployment Image Servicing and Management tool",
                "[==========================100.0%==========================] The restore operation completed successfully.",
                "The operation completed successfully."
            ]);
            Expect.Equal("The restore operation completed successfully.", tracker.Summary, "veredito");
        });

        run.Check("DISM com erro: o veredito traz o código e a explicação", () =>
        {
            var (tracker, _) = Tracker();
            tracker.ReportScreen(
            [
                "[===========================84.9%=================         ]",
                "",
                "Error: 0x800f081f",
                "",
                "The source files could not be found.",
                "Use the \"Source\" option to specify the location of the files."
            ]);
            Expect.Equal("Error: 0x800f081f The source files could not be found.", tracker.Summary, "veredito");
        });

        run.Check("Sem porcentagem não há aviso nem veredito", () =>
        {
            var (tracker, updates) = Tracker();
            tracker.ReportScreen(["You must be an administrator running a console session in order to", "use the sfc utility."]);
            Expect.Equal(0, updates.Count, "avisos");
            Expect.Equal(null, tracker.Summary, "veredito");
        });

        run.Check("Leitura por pipe: linha a linha dá o mesmo resultado", () =>
        {
            var (tracker, updates) = Tracker();
            foreach (var line in new[]
                     {
                         "Beginning verification phase of system scan.",
                         "Verification 50% complete.",
                         "\b\b\bVerification 100% complete.\r",
                         "",
                         "Windows Resource Protection found corrupt files and successfully repaired them.",
                         "For online repairs, details are included in the CBS log file."
                     })
            {
                tracker.ReportLine(line);
            }

            Expect.Lines(updates.Select(update => update.Message).ToList(), "50%", "100%");
            Expect.Equal("Windows Resource Protection found corrupt files and successfully repaired them.", tracker.Summary, "veredito");
        });
    }

    private static (RepairProgressTracker Tracker, List<RepairProgressUpdate> Updates) Tracker()
    {
        var updates = new List<RepairProgressUpdate>();
        return (new RepairProgressTracker(new Recorder(updates)), updates);
    }

    /// <summary>Guarda cada aviso na hora, na ordem. O Progress do .NET os entregaria depois, por outra thread.</summary>
    private sealed class Recorder(List<RepairProgressUpdate> updates) : IProgress<RepairProgressUpdate>
    {
        public void Report(RepairProgressUpdate value)
        {
            lock (updates) updates.Add(value);
        }
    }
}
