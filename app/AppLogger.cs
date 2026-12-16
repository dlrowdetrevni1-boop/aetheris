using System.Diagnostics;
using System.IO;
using System.Text.Json;

namespace DlrowOptimizer;

/// <summary>Logger local estruturado com rotação diária e limite de tamanho.</summary>
public static class AppLogger
{
    private static readonly object Sync = new();
    private const long MaxBytes = 5 * 1024 * 1024;
    private static string Folder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Aetheris", "logs");

    /// <summary>A pasta dos arquivos de registro, um por dia.</summary>
    public static string FolderPath => Folder;

    public static void InitializeTraceListener()
    {
        try
        {
            Trace.Listeners.Add(new AppLoggerTraceListener());
        }
        catch { }
    }

    private sealed class AppLoggerTraceListener : TraceListener
    {
        public override void Write(string? message) { }
        public override void WriteLine(string? message)
        {
            if (!string.IsNullOrWhiteSpace(message))
            {
                Write("Trace", message);
            }
        }
    }

    public static void Info(string message, object? data = null) => Write("Information", message, data);
    public static void Warning(string message, object? data = null) => Write("Warning", message, data);
    public static void Warn(string message, object? data = null) => Warning(message, data);
    public static void Error(string message, Exception? exception = null, object? data = null) => Write("Error", message, data, exception);

    private static void Write(string level, string message, object? data = null, Exception? exception = null)
    {
        try
        {
            lock (Sync)
            {
                Directory.CreateDirectory(Folder);
                var path = Path.Combine(Folder, $"app-{DateTime.UtcNow:yyyy-MM-dd}.jsonl");
                if (File.Exists(path) && new FileInfo(path).Length > MaxBytes)
                    File.Move(path, path + ".1", overwrite: true);
                var entry = new
                {
                    timestampUtc = DateTimeOffset.UtcNow,
                    level,
                    message,
                    data,
                    exception = exception?.ToString()
                };
                File.AppendAllText(path, JsonSerializer.Serialize(entry) + Environment.NewLine);
            }
        }
        catch { /* logging nunca pode derrubar a aplicação */ }
    }
}
