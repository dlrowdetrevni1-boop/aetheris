using System.IO;
using System.Runtime.InteropServices;
using System.Security;
using Microsoft.Win32;

namespace DlrowOptimizer;

/// <summary>
/// Nome do Windows como as Configurações o mostram. O runtime só informa "Windows 10.0.26100",
/// que num Windows 11 parece ser o Windows 10; a edição e a versão estão no registro.
/// </summary>
internal static class WindowsVersion
{
    private const string CurrentVersionKey = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion";

    /// <summary>A primeira compilação do Windows 11.</summary>
    private const int FirstWindows11Build = 22000;

    private sealed record Reading(string Product, string? Release, string Build);

    /// <summary>Edição e versão, por exemplo "Windows 11 Pro 24H2".</summary>
    public static string Name()
    {
        var reading = Read();
        if (reading is null) return Fallback();
        return string.IsNullOrWhiteSpace(reading.Release) ? reading.Product : $"{reading.Product} {reading.Release}";
    }

    /// <summary>Edição, versão, compilação e arquitetura.</summary>
    public static string Describe()
    {
        var bits = Environment.Is64BitOperatingSystem ? "64 bits" : "32 bits";
        var reading = Read();
        return reading is null ? $"{Fallback()}, {bits}" : $"{Name()}, compilação {reading.Build}, {bits}";
    }

    private static Reading? Read()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(CurrentVersionKey);
            var product = key?.GetValue("ProductName") as string;
            var build = key?.GetValue("CurrentBuild") as string;
            if (string.IsNullOrWhiteSpace(product) || !int.TryParse(build, out var buildNumber)) return null;

            // O Windows 11 mantém "Windows 10" em ProductName; é a compilação que separa os dois.
            if (buildNumber >= FirstWindows11Build)
                product = product.Replace("Windows 10", "Windows 11", StringComparison.Ordinal);

            var revision = key?.GetValue("UBR") is int update ? $".{update}" : string.Empty;
            return new Reading(product.Trim(), key?.GetValue("DisplayVersion") as string, build + revision);
        }
        catch (Exception exception) when (exception is SecurityException or UnauthorizedAccessException or IOException)
        {
            return null;
        }
    }

    private static string Fallback() =>
        RuntimeInformation.OSDescription.Replace("Microsoft ", string.Empty, StringComparison.OrdinalIgnoreCase);
}
