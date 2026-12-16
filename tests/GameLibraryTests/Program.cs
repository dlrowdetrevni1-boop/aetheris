using System.Text;

/// <summary>
/// Testa o que a tela Jogos usa. Primeiro a lógica, com pastas temporárias no lugar das lojas e
/// dos jogos: leitura e escrita dos arquivos de configuração, cópia e desfazer, e a detecção de
/// instalações; junto vão as frases do Reparo e do ponto de restauração e a regra das leituras
/// que cruzam uma gravação, que são lógica pura também. Depois o Windows desta máquina: o menu
/// Iniciar, o reconhecimento de processos, a prioridade e o início de um programa sem herdar a
/// elevação.
/// </summary>
internal static class Program
{
    /// <summary>
    /// Com este argumento o programa só espera: uma cópia dele com o nome do executável de um
    /// jogo serve de processo de jogo para os testes.
    /// </summary>
    public const string StandInArgument = "--stand-in";

    private static int Main(string[] args)
    {
        if (args is [StandInArgument, var seconds, ..])
        {
            Thread.Sleep(TimeSpan.FromSeconds(int.Parse(seconds, System.Globalization.CultureInfo.InvariantCulture)));
            return 0;
        }

        Console.OutputEncoding = Encoding.UTF8;
        var run = new TestRun();

        ConfigTextTests.Run(run);
        SettingsTests.Run(run);
        LibraryTests.Run(run);
        RepairTextTests.Run(run);
        UninstallCommandTests.Run(run);
        RestorePointTests.Run(run);
        WriteCounterTests.Run(run);
        if (OperatingSystem.IsWindows()) WindowsTests.Run(run);
        else run.Skip("Menu Iniciar, processos, prioridade e início de programas", "precisa do Windows");

        Console.WriteLine($"\nResultado: {run.Passed} aprovados; {run.Failed} falharam; {run.Skipped} pulados.");
        return run.Failed == 0 ? 0 : 1;
    }
}
