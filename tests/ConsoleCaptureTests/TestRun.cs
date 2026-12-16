/// <summary>Conta e imprime o resultado de cada verificação, no formato dos outros testes do projeto.</summary>
internal sealed class TestRun
{
    public int Passed { get; private set; }

    public int Failed { get; private set; }

    public int Skipped { get; private set; }

    public void Check(string name, Action test)
    {
        try
        {
            test();
            Pass(name);
        }
        catch (Exception exception)
        {
            Fail(name, exception);
        }
    }

    public async Task CheckAsync(string name, Func<Task> test)
    {
        try
        {
            await test();
            Pass(name);
        }
        catch (Exception exception)
        {
            Fail(name, exception);
        }
    }

    public void Skip(string name, string reason)
    {
        Console.WriteLine($"SKIP: {name}: {reason}");
        Skipped++;
    }

    private void Pass(string name)
    {
        Console.WriteLine($"PASS: {name}");
        Passed++;
    }

    private void Fail(string name, Exception exception)
    {
        Console.WriteLine($"FAIL: {name}: {exception.Message}");
        Failed++;
    }
}

internal static class Expect
{
    public static void True(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    public static void Lines(IReadOnlyList<string> actual, params string[] expected)
    {
        if (actual.SequenceEqual(expected)) return;
        throw new InvalidOperationException($"esperado [{Show(expected)}], veio [{Show(actual)}]");
    }

    public static void Equal<T>(T expected, T actual, string what)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
            throw new InvalidOperationException($"{what}: esperado '{expected}', veio '{actual}'");
    }

    private static string Show(IEnumerable<string> lines) => string.Join(" | ", lines.Select(line => $"\"{line}\""));
}
