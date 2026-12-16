using DlrowOptimizer;

/// <summary>
/// A regra que impede uma leitura velha de desfazer na tela o que uma gravação acabou de mostrar:
/// a leitura do estado que cruza o começo ou o fim de uma gravação é refeita.
/// </summary>
internal static class WriteCounterTests
{
    public static void Run(TestRun run)
    {
        run.Check("Leitura do estado: sem gravação no meio, roda uma vez", () =>
        {
            var writes = new WriteCounter();
            var reads = 0;
            var state = Read(writes, () => { reads++; return Task.FromResult("lido"); });
            Expect.Equal("lido", state, "estado");
            Expect.Equal(1, reads, "leituras");
        });

        run.Check("Leitura do estado: uma gravação inteira no meio dela faz ler de novo", () =>
        {
            var writes = new WriteCounter();
            var value = "antes";
            var reads = 0;
            var state = Read(writes, () =>
            {
                reads++;
                var seen = value;
                // A gravação acontece depois de o valor ter sido lido: a primeira leitura traz o de antes.
                if (reads == 1) writes.Track(() => value = "depois");
                return Task.FromResult(seen);
            });
            Expect.Equal("depois", state, "estado");
            Expect.Equal(2, reads, "leituras");
        });

        run.Check("Leitura do estado: uma gravação que começou antes e termina no meio dela faz ler de novo", () =>
        {
            var writes = new WriteCounter();
            var value = "antes";
            using var started = new ManualResetEventSlim();
            using var finish = new ManualResetEventSlim();
            var write = Task.Run(() => writes.Track(() =>
            {
                started.Set();
                finish.Wait();
                return value = "depois";
            }));
            Expect.True(started.Wait(TimeSpan.FromSeconds(10)), "a gravação não começou");

            var reads = 0;
            var state = Read(writes, async () =>
            {
                reads++;
                var seen = value;
                if (reads == 1)
                {
                    finish.Set();
                    await write;
                }
                return seen;
            });
            Expect.Equal("depois", state, "estado");
            Expect.Equal(2, reads, "leituras");
        });

        run.Check("Leitura do estado: uma gravação que falha no meio dela também faz ler de novo", () =>
        {
            var writes = new WriteCounter();
            var reads = 0;
            Read(writes, () =>
            {
                reads++;
                if (reads == 1)
                {
                    try { writes.Track<int>(() => throw new InvalidOperationException("gravação recusada")); }
                    catch (InvalidOperationException) { }
                }
                return Task.FromResult(reads);
            });
            Expect.Equal(2, reads, "leituras");
        });

        // O limite da regra: a leitura que cabe inteira dentro de uma gravação não vê o número
        // mudar. A linha que está sendo gravada fica com quem a grava; a tela não a repinta.
        run.Check("Leitura do estado: dentro de uma gravação que ainda não terminou, volta sem repetir", () =>
        {
            var writes = new WriteCounter();
            using var started = new ManualResetEventSlim();
            using var finish = new ManualResetEventSlim();
            var write = Task.Run(() => writes.Track(() =>
            {
                started.Set();
                finish.Wait();
                return 0;
            }));
            Expect.True(started.Wait(TimeSpan.FromSeconds(10)), "a gravação não começou");

            var reads = 0;
            Read(writes, () => { reads++; return Task.FromResult(reads); });
            finish.Set();
            write.GetAwaiter().GetResult();
            Expect.Equal(1, reads, "leituras");
        });
    }

    private static T Read<T>(WriteCounter writes, Func<Task<T>> read) => writes.ReadAsync(read).GetAwaiter().GetResult();
}
