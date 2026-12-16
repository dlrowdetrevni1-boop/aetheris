using DlrowOptimizer;

/// <summary>A frase que a tela de Reparo mostra depois de religar os serviços.</summary>
internal static class RepairTextTests
{
    public static void Run(TestRun run)
    {
        run.Check("Serviços: todos já rodando, nada alterado", () =>
        {
            var result = RepairService.DescribeGuardedServices("PcaSvc;Running;0\r\nPlugPlay;Running;0\r\nDPS;Running;0\r\nDiagTrack;Running;0\r\nSysMain;Running;0\r\nEventLog;Running;0\r\n", 0);
            Expect.True(result.Success, result.Message);
            Expect.Equal("Os 6 serviços já estavam rodando. Nada foi alterado.", result.Message, "frase");
        });

        run.Check("Serviços: um religado", () =>
        {
            var result = RepairService.DescribeGuardedServices("PcaSvc;Running;0\nSysMain;Running;1\n", 0);
            Expect.True(result.Success, result.Message);
            Expect.Equal("1 serviço foi religado. Os 2 serviços estão rodando.", result.Message, "frase");
        });

        run.Check("Serviços: o que o Windows não iniciou aparece pelo nome e o resultado é falha", () =>
        {
            var result = RepairService.DescribeGuardedServices("PcaSvc;Running;0\nDPS;failed;0\nSysMain;Stopped;1\nEventLog;Running;0\n", 0);
            Expect.True(!result.Success, "o resultado veio como sucesso");
            Expect.Equal("O Windows não iniciou DPS e SysMain. Os outros 2 estão rodando.", result.Message, "frase");
        });

        run.Check("Serviços: o que não existe neste Windows fica fora da conta", () =>
        {
            var result = RepairService.DescribeGuardedServices("PcaSvc;missing;0\nDPS;Running;0\n", 0);
            Expect.True(result.Success, result.Message);
            Expect.Equal("O serviço já estava rodando. Nada foi alterado.", result.Message, "frase");
        });

        run.Check("Serviços: sem nenhuma linha reconhecida nada é confirmado", () =>
        {
            var result = RepairService.DescribeGuardedServices("texto qualquer\nOutro;Running;0\n", 1);
            Expect.True(!result.Success, "o resultado veio como sucesso");
        });
    }
}
