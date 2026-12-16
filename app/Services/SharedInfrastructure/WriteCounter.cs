namespace DlrowOptimizer;

/// <summary>
/// Conta as gravações de um controlador, para uma leitura do estado saber se envelheceu no
/// caminho. O número avança quando uma gravação começa e quando termina; a leitura que o encontra
/// diferente do que viu ao começar cruzou uma gravação e pode trazer o valor de antes. Levada à
/// tela, ela desfaria o que a gravação acabou de mostrar.
/// </summary>
public sealed class WriteCounter
{
    private int _count;

    private int Current => Volatile.Read(ref _count);

    /// <summary>Roda uma gravação e avança o número antes e depois dela, também quando ela falha.</summary>
    public T Track<T>(Func<T> write)
    {
        Interlocked.Increment(ref _count);
        try { return write(); }
        finally { Interlocked.Increment(ref _count); }
    }

    /// <summary>
    /// Lê o estado e repete a leitura enquanto alguma gravação começar ou terminar no meio dela.
    /// Quem chama da thread da interface recebe a resposta nessa mesma thread, logo depois da
    /// última conferência do número.
    /// </summary>
    public async Task<T> ReadAsync<T>(Func<Task<T>> read)
    {
        while (true)
        {
            var before = Current;
            var state = await read();
            if (before == Current) return state;
        }
    }
}
