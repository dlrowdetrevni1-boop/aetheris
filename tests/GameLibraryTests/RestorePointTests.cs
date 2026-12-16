using DlrowOptimizer;

/// <summary>
/// A frase que a tela mostra depois de pedir um ponto de restauração. O pedido em si só roda
/// em um Windows de cliente; aqui entra a leitura da linha que o script devolve.
/// </summary>
internal static class RestorePointTests
{
    private const string NextStep = "Confira se a Proteção do Sistema está ligada no disco do Windows.";

    private static readonly DateTime Now = new(2026, 12, 16, 18, 30, 0, DateTimeKind.Local);

    public static void Run(TestRun run)
    {
        run.Check("Ponto de restauração: um ponto novo na lista é o único caso de criado", () =>
        {
            var result = RestorePointService.Interpret(true, "AETHERIS-RP created\r\n", string.Empty, Now);
            Expect.Equal(RestorePointOutcome.Created, result.Outcome, "resultado");
            Expect.True(result.Usable, "um ponto criado veio como inutilizável");
            Expect.Equal("Ponto de restauração criado pelo Windows.", result.Message, "frase");
        });

        run.Check("Ponto de restauração: o Windows não cria outro no mesmo dia e a tela diz de quando é o que existe", () =>
        {
            var result = RestorePointService.Interpret(true, "AETHERIS-RP existing 2026-12-16T14:05:00.0000000\r\n", string.Empty, Now);
            Expect.Equal(RestorePointOutcome.AlreadyRecent, result.Outcome, "resultado");
            Expect.True(result.Usable, "um ponto de hoje veio como inutilizável");
            Expect.Equal("O Windows não criou outro ponto de restauração: já existe um de hoje às 14:05, e ele aceita um novo a cada 24 horas.", result.Message, "frase");
        });

        run.Check("Ponto de restauração: um ponto da noite anterior aparece como de ontem", () =>
        {
            var result = RestorePointService.Interpret(true, "AETHERIS-RP existing 2026-12-15T22:40:00.0000000\n", string.Empty, Now);
            Expect.Equal("O Windows não criou outro ponto de restauração: já existe um de ontem às 22:40, e ele aceita um novo a cada 24 horas.", result.Message, "frase");
        });

        run.Check("Ponto de restauração: uma hora marcada como UTC é mostrada na hora local", () =>
        {
            var local = new DateTime(2026, 12, 16, 17, 5, 0, DateTimeKind.Utc).ToLocalTime();
            var result = RestorePointService.Interpret(true, "AETHERIS-RP existing 2026-12-16T17:05:00.0000000Z\n", string.Empty, Now);
            Expect.Equal(RestorePointOutcome.AlreadyRecent, result.Outcome, "resultado");
            Expect.True(result.Message.Contains($"às {local:HH:mm},", StringComparison.Ordinal), result.Message);
        });

        run.Check("Ponto de restauração: sem conseguir ler a data, a frase não inventa uma", () =>
        {
            var result = RestorePointService.Interpret(true, "AETHERIS-RP existing data-ilegível\n", string.Empty, Now);
            Expect.Equal("O Windows não criou outro ponto de restauração: já existe um das últimas 24 horas, e ele aceita um novo a cada 24 horas.", result.Message, "frase");
        });

        run.Check("Ponto de restauração: a recusa mostra a resposta do Windows e o que conferir", () =>
        {
            var result = RestorePointService.Interpret(true, "AETHERIS-RP refused O serviço não pode ser iniciado porque está desabilitado.\r\n", string.Empty, Now);
            Expect.Equal(RestorePointOutcome.Failed, result.Outcome, "resultado");
            Expect.True(!result.Usable, "uma recusa veio como ponto utilizável");
            Expect.Equal($"Ponto de restauração não criado. O Windows respondeu: O serviço não pode ser iniciado porque está desabilitado. {NextStep}", result.Message, "frase");
        });

        run.Check("Ponto de restauração: a resposta do Windows ganha ponto final e é cortada quando é longa", () =>
        {
            var plain = RestorePointService.Interpret(true, "AETHERIS-RP refused Access is denied\n", string.Empty, Now);
            Expect.Equal($"Ponto de restauração não criado. O Windows respondeu: Access is denied. {NextStep}", plain.Message, "frase curta");

            // 60 palavras de 7 letras: o corte de 220 caracteres cai no meio da 28ª e volta ao fim da 27ª.
            var cut = RestorePointService.Interpret(true, $"AETHERIS-RP refused {string.Join(' ', Enumerable.Repeat("palavra", 60))}\n", string.Empty, Now);
            Expect.Equal($"Ponto de restauração não criado. O Windows respondeu: {string.Join(' ', Enumerable.Repeat("palavra", 27))}… {NextStep}", cut.Message, "frase longa");

            var block = RestorePointService.Interpret(true, $"AETHERIS-RP refused {new string('x', 300)}\n", string.Empty, Now);
            Expect.Equal($"Ponto de restauração não criado. O Windows respondeu: {new string('x', 220)}… {NextStep}", block.Message, "bloco sem espaços");
        });

        run.Check("Ponto de restauração: sem erro e sem ponto novo é falha", () =>
        {
            var result = RestorePointService.Interpret(true, "AETHERIS-RP missing\n", string.Empty, Now);
            Expect.Equal(RestorePointOutcome.Failed, result.Outcome, "resultado");
            Expect.Equal("O Windows não informou erro, mas nenhum ponto de restauração novo apareceu na lista.", result.Message, "frase");
        });

        run.Check("Ponto de restauração: aceito sem erro, mas sem lista para conferir, não é dado como criado", () =>
        {
            var result = RestorePointService.Interpret(true, "AETHERIS-RP unconfirmed\n", string.Empty, Now);
            Expect.Equal(RestorePointOutcome.Unconfirmed, result.Outcome, "resultado");
            Expect.True(result.Usable, "um pedido aceito veio como falha");
            Expect.Equal("O Windows aceitou o pedido do ponto de restauração, mas a lista de pontos não pôde ser lida para conferir.", result.Message, "frase");
        });

        run.Check("Ponto de restauração: o script que sai com erro vira falha com o texto do erro em uma linha", () =>
        {
            var result = RestorePointService.Interpret(false, "AETHERIS-RP created\n", "Get-Date : falha\r\n    At line:1 char:5", Now);
            Expect.Equal(RestorePointOutcome.Failed, result.Outcome, "resultado");
            Expect.Equal($"Ponto de restauração não criado. O Windows respondeu: Get-Date : falha At line:1 char:5. {NextStep}", result.Message, "frase");
        });

        run.Check("Ponto de restauração: sem veredito e sem erro, a frase diz que o Windows não explicou", () =>
        {
            var result = RestorePointService.Interpret(true, "uma linha qualquer\n", "  \r\n", Now);
            Expect.Equal(RestorePointOutcome.Failed, result.Outcome, "resultado");
            Expect.Equal($"Ponto de restauração não criado. O Windows não disse o motivo. {NextStep}", result.Message, "frase");
        });

        run.Check("Ponto de restauração: vale a última linha de veredito, e uma palavra desconhecida é falha", () =>
        {
            var last = RestorePointService.Interpret(true, "aviso do PowerShell\nAETHERIS-RP missing\nAETHERIS-RP created\n\n", string.Empty, Now);
            Expect.Equal(RestorePointOutcome.Created, last.Outcome, "última linha");

            var unknown = RestorePointService.Interpret(true, "AETHERIS-RP talvez\n", string.Empty, Now);
            Expect.Equal(RestorePointOutcome.Failed, unknown.Outcome, "palavra desconhecida");
        });
    }
}
