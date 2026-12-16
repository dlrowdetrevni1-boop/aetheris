using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Management;
using System.Runtime.InteropServices;
using DlrowOptimizer;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

/// <summary>
/// O que só o Windows desta máquina responde: o menu Iniciar, os processos de um jogo aberto, a
/// prioridade deles e o início de um programa a partir de um processo elevado.
///
/// No lugar dos jogos entram cópias deste programa com o nome do executável de cada um.
/// </summary>
internal static class WindowsTests
{
    private static readonly TimeSpan AppearLimit = TimeSpan.FromSeconds(20);

    public static void Run(TestRun run)
    {
        Machine(run);

        if (StandIn.HostPath is null)
        {
            run.Skip("Processos, prioridade e início de programas", "os testes precisam rodar pelo GameLibraryTests.exe, que serve de processo de jogo");
            return;
        }

        Recognition(run);
        Priority(run);
        Launching(run);
    }

    private static void Machine(TestRun run)
    {
        run.Check("Este Windows: as pastas onde os jogos guardam arquivos são resolvidas", () =>
        {
            var folders = GameEnvironment.Current();
            Expect.True(Directory.Exists(folders.LocalAppData), $"dados locais: '{folders.LocalAppData}'");
            Expect.True(Directory.Exists(folders.RoamingAppData), $"dados do perfil: '{folders.RoamingAppData}'");
            Expect.True(Directory.Exists(folders.ProgramData), $"dados de todos os usuários: '{folders.ProgramData}'");
            Expect.True(Path.IsPathFullyQualified(folders.SavedGames), $"Jogos Salvos: '{folders.SavedGames}'");
            Expect.True(folders.SteamRoots.All(Directory.Exists), "pasta da Steam que não existe: " + string.Join(", ", folders.SteamRoots));
        });

        run.Check("Este Windows: o menu Iniciar é lido", () =>
        {
            var (apps, complete) = StartMenuApps.ReadAll();
            Expect.True(complete, "a leitura não terminou");
            Expect.True(apps.Count > 0, "nenhum item foi lido");
            Expect.True(apps.All(app => app.Name.Length > 0 && app.AppId.Length > 0), "item sem nome ou sem identificador");
            Console.WriteLine($"  {apps.Count} itens no menu Iniciar");
        });

        run.Check("Este Windows: a procura devolve um resultado por jogo do catálogo", () =>
        {
            var scan = new GameLibraryService().Scan();
            Expect.Lines(scan.Select(entry => entry.Game.Id).ToList(), GameCatalog.Library.Select(game => game.Id).ToArray());
            var found = scan.Where(entry => entry.Install is not null).Select(entry => $"{entry.Game.Name} ({entry.Install!.Evidence})").ToList();
            Console.WriteLine("  encontrados neste PC: " + (found.Count == 0 ? "nenhum" : string.Join(", ", found)));
        });
    }

    private static void Recognition(TestRun run)
    {
        run.Check("Processos: o executável de um jogo aberto é reconhecido pelo nome", () =>
        {
            using var game = StandIn.Start("cs2");
            Expect.True(Running("CS2").Contains(game.Id), "o cs2.exe aberto não foi reconhecido como Counter-Strike 2");

            var watched = GameProcesses.OpenFirstWatched() ?? throw new InvalidOperationException("o acompanhamento não viu nenhum jogo aberto");
            using (watched.Handle)
            {
                Expect.Equal(game.Id, watched.Pid, "processo que o acompanhamento mostra");
                Expect.Equal("Counter-Strike 2", watched.Name, "nome que o acompanhamento mostra");
                Expect.True(GameProcesses.HasEnded(watched.Handle) == false, "o jogo aberto aparece como fechado");

                game.Process.Kill();
                game.Process.WaitForExit();
                Expect.True(GameProcesses.HasEnded(watched.Handle) == true, "o jogo fechado continua aparecendo como aberto");
            }
        });

        run.Check("Processos: nome com trecho variável, como FiveM_b3095_GTAProcess", () =>
        {
            using var game = StandIn.Start("FiveM_b3095_GTAProcess");
            Expect.True(Running("FiveM").Contains(game.Id), "o processo do FiveM não foi reconhecido");
        });

        run.Check("Processos: o emulador aberto conta como o Free Fire aberto", () =>
        {
            using var emulator = StandIn.Start("HD-Player");
            Expect.True(Running("FreeFire").Contains(emulator.Id), "o HD-Player aberto não foi reconhecido");

            var watched = GameProcesses.OpenFirstWatched() ?? throw new InvalidOperationException("o acompanhamento não viu o emulador");
            using (watched.Handle)
            {
                Expect.Equal(emulator.Id, watched.Pid, "processo que o acompanhamento mostra");
                Expect.Equal("Emulador Android", watched.Name, "nome que o acompanhamento mostra");
            }
        });

        run.Check("Processos: javaw só é o Minecraft quando a linha de comando diz", () =>
        {
            using var other = StandIn.Start("javaw", "-jar servidor.jar");
            using var minecraft = StandIn.Start("javaw", "-cp cliente.jar net.minecraft.client.main.Main");

            var running = Running("Minecraft");
            Expect.True(running.Contains(minecraft.Id), "o Minecraft em Java não foi reconhecido");
            Expect.True(!running.Contains(other.Id), "outro programa em Java foi tomado pelo Minecraft");
        });

        run.Check("Processos: depois de fechado, o jogo sai da lista", () =>
        {
            int pid;
            using (var game = StandIn.Start("cs2"))
            {
                pid = game.Id;
                Expect.True(Running("CS2").Contains(pid), "o jogo aberto não foi reconhecido");
            }

            Expect.True(!Running("CS2").Contains(pid), "o processo fechado continua na lista");
        });
    }

    private static void Priority(TestRun run)
    {
        run.Check("Prioridade: ligar põe o jogo acima do normal, desligar devolve ao normal", () =>
        {
            using var game = StandIn.Start("cs2");
            int[] pids = [game.Id];
            Expect.Equal(GamePriorityState.Normal, GameProcesses.ReadPriority(pids), "estado inicial");

            Expect.Equal(new GamePriorityChange(GamePriorityState.Raised, Refused: false), GameProcesses.SetPriority(pids, raise: true), "ao ligar");
            Expect.Equal(ProcessPriorityClass.AboveNormal, game.PriorityClass, "prioridade lida do Windows depois de ligar");

            Expect.Equal(new GamePriorityChange(GamePriorityState.Normal, Refused: false), GameProcesses.SetPriority(pids, raise: false), "ao desligar");
            Expect.Equal(ProcessPriorityClass.Normal, game.PriorityClass, "prioridade lida do Windows depois de desligar");
        });

        run.Check("Prioridade: um processo que o jogo já deixou em prioridade alta não é rebaixado ao ligar", () =>
        {
            using var game = StandIn.Start("cs2");
            game.Process.PriorityClass = ProcessPriorityClass.High;

            Expect.Equal(new GamePriorityChange(GamePriorityState.Raised, Refused: false), GameProcesses.SetPriority([game.Id], raise: true), "ao ligar");
            Expect.Equal(ProcessPriorityClass.High, game.PriorityClass, "prioridade lida do Windows");
        });

        run.Check("Prioridade: com vários processos, só conta como ligada quando todos estão acima do normal", () =>
        {
            using var first = StandIn.Start("r5apex");
            using var second = StandIn.Start("r5apex_dx12");
            int[] pids = [first.Id, second.Id];

            Expect.Equal(GamePriorityState.Raised, GameProcesses.SetPriority(pids, raise: true).State, "ao ligar");
            Expect.Equal(ProcessPriorityClass.AboveNormal, first.PriorityClass, "primeiro processo");
            Expect.Equal(ProcessPriorityClass.AboveNormal, second.PriorityClass, "segundo processo");

            second.Process.PriorityClass = ProcessPriorityClass.Normal;
            Expect.Equal(GamePriorityState.Normal, GameProcesses.ReadPriority(pids), "com um dos processos de volta no normal");
        });

        run.Check("Prioridade: jogo fechado não tem prioridade para ler nem para mudar", () =>
        {
            Expect.Equal(GamePriorityState.NotRunning, GameProcesses.ReadPriority([]), "sem processos");

            using var game = StandIn.Start("cs2");
            game.Process.Kill();
            game.Process.WaitForExit();

            // O objeto Process ainda segura o processo encerrado, e por isso o identificador dele continua abrindo.
            Expect.Equal(GamePriorityState.NotRunning, GameProcesses.ReadPriority([game.Id]), "processo encerrado");
            Expect.Equal(new GamePriorityChange(GamePriorityState.NotRunning, Refused: false), GameProcesses.SetPriority([game.Id], raise: true), "mudança num processo encerrado");
        });
    }

    private static void Launching(TestRun run)
    {
        var host = StandIn.HostPath!;
        var elevated = ProcessRunner.IsAdministrator();
        var shell = ShellProcessId();

        run.Check("Início: o programa aberto herda as permissões do Explorador de Arquivos, não as do Aetheris", () =>
        {
            var marker = "inicio-" + Guid.NewGuid().ToString("N");
            var outcome = UnelevatedLauncher.Start(host, $"{Program.StandInArgument} 120 {marker}");
            Console.WriteLine($"  teste elevado: {(elevated ? "sim" : "não")}; Explorador de Arquivos: {(shell is { } id ? $"processo {id}" : "não há")}");
            if (elevated && shell is null)
            {
                // Sem Explorador não há de quem herdar, e o programa não começa com a elevação do teste.
                Console.WriteLine("  rota: nenhuma, não há Explorador de Arquivos para servir de pai");
                Expect.True(!outcome.Started, "o programa iniciou com a elevação do teste");
                Expect.True(!string.IsNullOrWhiteSpace(outcome.Failure), "a falha veio sem explicação");
                Expect.True(WaitForCommandLine(marker) is null, "o programa apareceu entre os processos");
                return;
            }

            Expect.True(outcome.Started, outcome.Failure ?? "o programa não iniciou");
            var launched = WaitForCommandLine(marker)
                ?? throw new InvalidOperationException("o programa iniciado não apareceu entre os processos. " + DescribeTestProcesses());
            try
            {
                if (elevated && shell is { } shellId)
                {
                    var shellElevated = IsElevated(shellId);
                    Console.WriteLine($"  rota: filho do Explorador de Arquivos, que roda {(shellElevated ? "elevado nesta máquina (sem UAC)" : "sem elevação")}");
                    Expect.Equal(shellId, launched.ParentId, "processo pai");
                    Expect.Equal(shellElevated, IsElevated(launched.Id), "elevação do programa iniciado, que deve ser a do Explorador");
                }
                else
                {
                    // Sem elevação não há o que tirar.
                    Console.WriteLine("  rota: início direto (o teste não está elevado)");
                    Expect.Equal(Environment.ProcessId, launched.ParentId, "processo pai");
                }
            }
            finally
            {
                Kill(launched.Id);
            }
        });

        run.Check("Início: um endereço registrado, como steam://, abre o programa dele", () =>
        {
            var scheme = "aetheris-teste-" + Guid.NewGuid().ToString("N")[..12];
            var classKey = $@"Software\Classes\{scheme}";
            Expect.True(!GameLibraryService.IsProtocolRegistered(scheme), "o endereço de teste já estava registrado");

            using (var key = Registry.CurrentUser.CreateSubKey(classKey))
            {
                key.SetValue(string.Empty, "URL:Aetheris teste");
                key.SetValue("URL Protocol", string.Empty);
                using var command = key.CreateSubKey(@"shell\open\command");
                command.SetValue(string.Empty, $"\"{host}\" {Program.StandInArgument} 120 \"%1\"");
            }

            try
            {
                Expect.True(GameLibraryService.IsProtocolRegistered(scheme), "o endereço registrado não foi reconhecido");

                var outcome = UnelevatedLauncher.OpenShellTarget($"{scheme}://abrir");
                if (elevated && shell is null)
                {
                    // Sem Explorador não há de quem herdar, e o endereço não abre com a elevação do teste.
                    Expect.True(!outcome.Started, "o endereço abriu com a elevação do teste");
                    Expect.True(!string.IsNullOrWhiteSpace(outcome.Failure), "a falha veio sem explicação");
                    return;
                }

                Expect.True(outcome.Started, outcome.Failure ?? "o endereço não abriu");
                var launched = WaitForCommandLine(scheme)
                    ?? throw new InvalidOperationException("o programa do endereço não apareceu entre os processos. " + DescribeTestProcesses());
                Console.WriteLine($"  o programa do endereço abriu como filho do processo {launched.ParentId}");
                Kill(launched.Id);
            }
            finally
            {
                Registry.CurrentUser.DeleteSubKeyTree(classKey, throwOnMissingSubKey: false);
            }
        });

        const string startMenuCheck = "Início: um item do menu Iniciar abre por shell:AppsFolder";
        var apps = StartMenuApps.ReadAll().Apps;
        var notepad = apps.FirstOrDefault(app => app.AppId.EndsWith(@"\notepad.exe", StringComparison.OrdinalIgnoreCase))
                      ?? apps.FirstOrDefault(app => app.AppId.StartsWith("Microsoft.WindowsNotepad_", StringComparison.OrdinalIgnoreCase));
        if (notepad is null)
        {
            run.Skip(startMenuCheck, "o Bloco de Notas não está no menu Iniciar deste Windows");
        }
        else if (ProcessIds("notepad").Count > 0)
        {
            run.Skip(startMenuCheck, "o Bloco de Notas já está aberto");
        }
        else
        {
            run.Check(startMenuCheck, () =>
            {
                var outcome = UnelevatedLauncher.OpenShellTarget(@"shell:AppsFolder\" + notepad.AppId);
                if (elevated && shell is null)
                {
                    // Sem Explorador o item não abre com a elevação do teste.
                    Expect.True(!outcome.Started, "o item abriu com a elevação do teste");
                    Expect.True(!string.IsNullOrWhiteSpace(outcome.Failure), "a falha veio sem explicação");
                    return;
                }

                Expect.True(outcome.Started, outcome.Failure ?? "o item não abriu");

                var limit = Stopwatch.StartNew();
                List<int> opened;
                while ((opened = ProcessIds("notepad")).Count == 0 && limit.Elapsed < AppearLimit) Thread.Sleep(250);
                foreach (var pid in opened) Kill(pid);
                Expect.True(opened.Count > 0, $"o item {notepad.Name} ({notepad.AppId}) não abriu");
            });
        }

        run.Check("Início: programa que não existe volta como falha, sem exceção", () =>
        {
            var missing = Path.Combine(Path.GetTempPath(), "aetheris-nao-existe-" + Guid.NewGuid().ToString("N") + ".exe");
            var outcome = UnelevatedLauncher.Start(missing);
            Expect.True(!outcome.Started, "o resultado veio como iniciado");
            Expect.True(!string.IsNullOrWhiteSpace(outcome.Failure), "a falha veio sem explicação");
        });
    }

    private static IReadOnlyList<int> Running(string gameId) =>
        GameProcesses.ReadLibrary().TryGetValue(gameId, out var pids) ? pids : [];

    private static List<int> ProcessIds(string processName)
    {
        var processes = Process.GetProcessesByName(processName);
        try
        {
            return processes.Select(process => process.Id).ToList();
        }
        finally
        {
            foreach (var process in processes) process.Dispose();
        }
    }

    private sealed record Launched(int Id, int ParentId);

    /// <summary>Espera aparecer uma cópia deste programa com o trecho dado na linha de comando.</summary>
    private static Launched? WaitForCommandLine(string marker)
    {
        var limit = Stopwatch.StartNew();
        while (limit.Elapsed < AppearLimit)
        {
            using var searcher = new ManagementObjectSearcher("SELECT ProcessId, ParentProcessId, CommandLine FROM Win32_Process WHERE Name = 'GameLibraryTests.exe'");
            using var results = searcher.Get();
            foreach (var result in results)
            {
                using (result)
                {
                    if (result["CommandLine"] is string commandLine && commandLine.Contains(marker, StringComparison.Ordinal))
                    {
                        return new Launched(
                            Convert.ToInt32(result["ProcessId"], CultureInfo.InvariantCulture),
                            Convert.ToInt32(result["ParentProcessId"], CultureInfo.InvariantCulture));
                    }
                }
            }

            Thread.Sleep(250);
        }

        return null;
    }

    /// <summary>As cópias deste programa que o Windows lista agora, para explicar uma espera que não terminou.</summary>
    private static string DescribeTestProcesses()
    {
        using var searcher = new ManagementObjectSearcher("SELECT ProcessId, ParentProcessId, CommandLine FROM Win32_Process WHERE Name = 'GameLibraryTests.exe'");
        using var results = searcher.Get();
        var copies = new List<string>();
        foreach (var result in results)
        {
            using (result)
            {
                copies.Add($"{result["ProcessId"]} (pai {result["ParentProcessId"]}): {result["CommandLine"] ?? "linha de comando não lida"}");
            }
        }

        return "Cópias do programa de teste abertas: " + (copies.Count == 0 ? "nenhuma" : string.Join(" | ", copies));
    }

    private static void Kill(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            process.Kill();
            process.WaitForExit(5000);
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or Win32Exception)
        {
            // Já fechou.
        }
    }

    /// <summary>O processo dono da área de trabalho: o Explorador de Arquivos, quando é ele a shell.</summary>
    private static int? ShellProcessId()
    {
        var window = GetShellWindow();
        if (window == IntPtr.Zero) return null;
        GetWindowThreadProcessId(window, out var pid);
        return pid == 0 ? null : pid;
    }

    private static bool IsElevated(int pid)
    {
        const uint processQueryLimitedInformation = 0x1000;
        const uint tokenQuery = 0x0008;
        const int tokenElevation = 20;

        using var process = OpenProcess(processQueryLimitedInformation, false, pid);
        if (process.IsInvalid) throw new Win32Exception(Marshal.GetLastWin32Error(), $"o processo {pid} não abriu");
        if (!OpenProcessToken(process, tokenQuery, out var token)) throw new Win32Exception(Marshal.GetLastWin32Error(), $"o token do processo {pid} não abriu");
        using (token)
        {
            if (!GetTokenInformation(token, tokenElevation, out var isElevated, sizeof(uint), out _))
                throw new Win32Exception(Marshal.GetLastWin32Error(), $"a elevação do processo {pid} não foi lida");
            return isElevated != 0;
        }
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetShellWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out int lpdwProcessId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern SafeProcessHandle OpenProcess(uint dwDesiredAccess, bool bInheritHandle, int dwProcessId);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool OpenProcessToken(SafeProcessHandle processHandle, uint desiredAccess, out SafeAccessTokenHandle tokenHandle);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetTokenInformation(SafeAccessTokenHandle tokenHandle, int tokenInformationClass, out uint tokenInformation, int tokenInformationLength, out int returnLength);
}

/// <summary>
/// Uma cópia deste programa com o nome do executável de um jogo. Ela só espera; o Dispose a
/// encerra e apaga a cópia.
/// </summary>
internal sealed class StandIn : IDisposable
{
    private const int LifetimeSeconds = 120;
    private readonly string _copy;

    private StandIn(string copy, Process process)
    {
        _copy = copy;
        Process = process;
        Id = process.Id;
    }

    /// <summary>O executável destes testes, quando é ele que está rodando, e não o dotnet.exe.</summary>
    public static string? HostPath { get; } =
        Environment.ProcessPath is { } path && Path.GetFileNameWithoutExtension(path).Equals("GameLibraryTests", StringComparison.OrdinalIgnoreCase)
            ? path
            : null;

    public Process Process { get; }

    public int Id { get; }

    /// <summary>A prioridade do processo agora, perguntada ao Windows.</summary>
    public ProcessPriorityClass PriorityClass
    {
        get
        {
            Process.Refresh();
            return Process.PriorityClass;
        }
    }

    public static StandIn Start(string processName, string extraArguments = "")
    {
        var host = HostPath ?? throw new InvalidOperationException("os testes não estão rodando pelo GameLibraryTests.exe");
        var copy = Path.Combine(Path.GetDirectoryName(host)!, processName + ".exe");
        try
        {
            File.Copy(host, copy, overwrite: true);
        }
        catch (IOException) when (File.Exists(copy))
        {
            // Outro processo com o mesmo nome já está rodando a partir desta cópia.
        }

        var process = Process.Start(new ProcessStartInfo(copy, $"{Program.StandInArgument} {LifetimeSeconds} {extraArguments}".TrimEnd())
        {
            UseShellExecute = false,
            CreateNoWindow = true
        }) ?? throw new InvalidOperationException($"o Windows não iniciou {copy}");
        return new StandIn(copy, process);
    }

    public void Dispose()
    {
        try
        {
            if (!Process.HasExited)
            {
                Process.Kill();
                Process.WaitForExit(5000);
            }
        }
        catch (Exception exception) when (exception is InvalidOperationException or Win32Exception)
        {
            // Já fechou.
        }

        Process.Dispose();
        try
        {
            File.Delete(_copy);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Ainda em uso por outro processo com o mesmo nome; quem fechar por último apaga.
        }
    }
}
