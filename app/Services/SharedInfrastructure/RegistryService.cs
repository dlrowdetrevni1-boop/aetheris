using System.Diagnostics;
using System.Security.AccessControl;
using Microsoft.Win32;

namespace DlrowOptimizer;

/// <summary>
/// Resultado de uma gravação no registro. Nunca lança: o chamador decide se
/// converte a falha em mensagem de UI ou em exceção.
/// </summary>
public sealed record RegistryWriteResult(bool Success, string Message)
{
    public static RegistryWriteResult Ok(string message) => new(true, message);
    public static RegistryWriteResult Fail(string message) => new(false, message);
}

/// <summary>
/// Ponto único de acesso ao registro do Windows para todo o Aetheris.
///
/// Antes da refatoração existiam 4+ implementações duplicadas de ReadDword/SetDword
/// espalhadas por OptimizationController, CustomizationController,
/// HardwareOptimizationService, AdvancedHardwareService e MainWindow.xaml.cs, cada uma
/// com semântica ligeiramente diferente (algumas engoliam exceções, outras não; algumas
/// devolviam 0 no lugar de null). Esta classe consolida tudo:
///
/// * Métodos <c>Read*</c> nunca lançam — devolvem <c>null</c> (ou o fallback informado).
/// * Métodos <c>Set*</c>/<c>Restore*</c>/<c>Delete*</c> nunca lançam — devolvem
///   <see cref="RegistryWriteResult"/>.
/// * Métodos <c>*OrThrow</c> lançam, para os chamadores que já usam fluxo de exceção.
/// </summary>
public static class RegistryService
{
    // ---------------------------------------------------------------- leitura

    /// <summary>Lê um valor bruto sem expandir variáveis de ambiente. Nunca lança.</summary>
    public static object? ReadValue(RegistryKey root, string subKey, string valueName)
    {
        try
        {
            using var key = root.OpenSubKey(subKey);
            return key?.GetValue(valueName, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
        }
        catch (Exception exception)
        {
            Trace.WriteLine($"[dlrow] RegistryService.ReadValue falhou em {subKey}\\{valueName}: {exception.Message}");
            return null;
        }
    }

    /// <summary>
    /// Lê um DWORD tolerando os tipos que o Windows pode devolver (int/uint/long/string).
    /// Devolve <c>null</c> quando a chave, o valor ou a permissão não existem.
    /// </summary>
    public static int? ReadDword(RegistryKey root, string subKey, string valueName) => ReadValue(root, subKey, valueName) switch
    {
        int value => value,
        uint value => unchecked((int)value),
        long value => unchecked((int)value),
        string text when int.TryParse(text, out var parsed) => parsed,
        _ => null
    };

    /// <summary>Lê um DWORD devolvendo <paramref name="fallback"/> quando ausente.</summary>
    public static int ReadDwordOrDefault(RegistryKey root, string subKey, string valueName, int fallback) =>
        ReadDword(root, subKey, valueName) ?? fallback;

    /// <summary>Lê um valor como texto. Devolve <c>null</c> quando ausente.</summary>
    public static string? ReadString(RegistryKey root, string subKey, string valueName) =>
        ReadValue(root, subKey, valueName)?.ToString();

    /// <summary>Lê um valor como texto devolvendo <paramref name="fallback"/> quando ausente.</summary>
    public static string ReadStringOrDefault(RegistryKey root, string subKey, string valueName, string fallback) =>
        ReadString(root, subKey, valueName) ?? fallback;

    /// <summary>Lê um valor binário (REG_BINARY). Devolve <c>null</c> quando ausente.</summary>
    public static byte[]? ReadBinary(RegistryKey root, string subKey, string valueName) =>
        ReadValue(root, subKey, valueName) as byte[];

    /// <summary>Indica se a subchave existe e é legível.</summary>
    public static bool KeyExists(RegistryKey root, string subKey)
    {
        try
        {
            using var key = root.OpenSubKey(subKey);
            return key is not null;
        }
        catch { return false; }
    }

    /// <summary>Indica se o valor existe dentro da subchave.</summary>
    public static bool ValueExists(RegistryKey root, string subKey, string valueName) =>
        ReadValue(root, subKey, valueName) is not null;

    /// <summary>Enumera nomes de subchaves. Devolve lista vazia em qualquer falha.</summary>
    public static IReadOnlyList<string> EnumerateSubKeyNames(RegistryKey root, string subKey)
    {
        try
        {
            using var key = root.OpenSubKey(subKey, RegistryKeyPermissionCheck.ReadSubTree);
            return key?.GetSubKeyNames() ?? Array.Empty<string>();
        }
        catch (Exception exception)
        {
            Trace.WriteLine($"[dlrow] RegistryService.EnumerateSubKeyNames falhou em {subKey}: {exception.Message}");
            return Array.Empty<string>();
        }
    }

    // ---------------------------------------------------------------- escrita

    /// <summary>Grava um DWORD criando a chave quando necessário. Nunca lança.</summary>
    public static RegistryWriteResult SetDword(RegistryKey root, string subKey, string valueName, int value) =>
        Write(root, subKey, valueName, value, RegistryValueKind.DWord);

    /// <summary>Grava um QWORD criando a chave quando necessário. Nunca lança.</summary>
    public static RegistryWriteResult SetQword(RegistryKey root, string subKey, string valueName, long value) =>
        Write(root, subKey, valueName, value, RegistryValueKind.QWord);

    /// <summary>Grava um REG_SZ criando a chave quando necessário. Nunca lança.</summary>
    public static RegistryWriteResult SetString(RegistryKey root, string subKey, string valueName, string value) =>
        Write(root, subKey, valueName, value, RegistryValueKind.String);

    /// <summary>Grava um REG_BINARY criando a chave quando necessário. Nunca lança.</summary>
    public static RegistryWriteResult SetBinary(RegistryKey root, string subKey, string valueName, byte[] value) =>
        Write(root, subKey, valueName, value, RegistryValueKind.Binary);

    /// <summary>Remove um valor. Nunca lança e considera sucesso quando o valor já não existe.</summary>
    public static RegistryWriteResult DeleteValue(RegistryKey root, string subKey, string valueName)
    {
        try
        {
            SystemSafeguard.EnsureRegistryWriteAllowed(subKey);
            using var key = root.OpenSubKey(subKey, writable: true);
            if (key is null) return RegistryWriteResult.Ok($"{subKey} não existe; nada a remover.");
            key.DeleteValue(valueName, throwOnMissingValue: false);
            SystemChangeLog.Record("registry-delete", $"{Describe(root, subKey)}\\{valueName}");
            return RegistryWriteResult.Ok($"{valueName} removido de {subKey}.");
        }
        catch (UnauthorizedAccessException)
        {
            return RegistryWriteResult.Fail(AccessDeniedMessage(root, subKey));
        }
        catch (Exception exception)
        {
            Trace.WriteLine($"[dlrow] RegistryService.DeleteValue falhou em {subKey}\\{valueName}: {exception}");
            return RegistryWriteResult.Fail(exception.Message);
        }
    }

    /// <summary>
    /// Restaura um DWORD ao valor original capturado antes da alteração.
    /// <c>null</c> significa "o valor não existia" e portanto ele é removido.
    /// Nunca lança — é usado em blocos de rollback.
    /// </summary>
    public static RegistryWriteResult RestoreDword(RegistryKey root, string subKey, string valueName, int? originalValue) =>
        originalValue.HasValue
            ? SetDword(root, subKey, valueName, originalValue.Value)
            : DeleteValue(root, subKey, valueName);

    /// <summary>
    /// Restaura um REG_SZ ao valor original. <c>null</c> remove o valor.
    /// Nunca lança — é usado em blocos de rollback.
    /// </summary>
    public static RegistryWriteResult RestoreString(RegistryKey root, string subKey, string valueName, string? originalValue) =>
        originalValue is not null
            ? SetString(root, subKey, valueName, originalValue)
            : DeleteValue(root, subKey, valueName);

    /// <summary>Restaura um valor bruto preservando o tipo original. Nunca lança.</summary>
    public static RegistryWriteResult RestoreValue(RegistryKey root, string subKey, string valueName, object? originalValue, object? fallback = null)
    {
        var target = originalValue ?? fallback;
        if (target is null) return DeleteValue(root, subKey, valueName);
        return target switch
        {
            int value => SetDword(root, subKey, valueName, value),
            long value => SetQword(root, subKey, valueName, value),
            byte[] value => SetBinary(root, subKey, valueName, value),
            string[] value => Write(root, subKey, valueName, value, RegistryValueKind.MultiString),
            _ => SetString(root, subKey, valueName, target.ToString() ?? string.Empty)
        };
    }

    /// <summary>
    /// Restores a registry value using its original registry kind. Used by transaction
    /// rollback so REG_EXPAND_SZ, REG_MULTI_SZ and other supported values keep their type.
    /// </summary>
    public static RegistryWriteResult RestoreRawValue(
        RegistryKey root,
        string subKey,
        string valueName,
        object? originalValue,
        RegistryValueKind originalKind)
    {
        if (originalValue is null) return DeleteValue(root, subKey, valueName);
        return Write(root, subKey, valueName, originalValue, originalKind);
    }

    // ------------------------------------------------------- escrita com exceção

    /// <summary>Grava um DWORD lançando <see cref="InvalidOperationException"/> em caso de falha.</summary>
    public static void SetDwordOrThrow(RegistryKey root, string subKey, string valueName, int value) =>
        Throw(SetDword(root, subKey, valueName, value), root, subKey, valueName);

    /// <summary>Grava um REG_SZ lançando <see cref="InvalidOperationException"/> em caso de falha.</summary>
    public static void SetStringOrThrow(RegistryKey root, string subKey, string valueName, string value) =>
        Throw(SetString(root, subKey, valueName, value), root, subKey, valueName);

    /// <summary>Grava um REG_BINARY lançando <see cref="InvalidOperationException"/> em caso de falha.</summary>
    public static void SetBinaryOrThrow(RegistryKey root, string subKey, string valueName, byte[] value) =>
        Throw(SetBinary(root, subKey, valueName, value), root, subKey, valueName);

    /// <summary>Remove um valor lançando <see cref="InvalidOperationException"/> em caso de falha.</summary>
    public static void DeleteValueOrThrow(RegistryKey root, string subKey, string valueName) =>
        Throw(DeleteValue(root, subKey, valueName), root, subKey, valueName);

    // ---------------------------------------------------------------- interno

    /// <summary>
    /// O valor como texto para o registro de alterações: listas e bytes sairiam como o nome do
    /// tipo. Um valor binário longo é cortado, porque a linha é para leitura, não para restauração.
    /// </summary>
    private static string FormatValue(object value) => value switch
    {
        string[] items => string.Join("; ", items),
        byte[] { Length: <= 16 } bytes => Convert.ToHexString(bytes),
        byte[] bytes => $"{Convert.ToHexString(bytes, 0, 16)}… ({bytes.Length} bytes)",
        _ => Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty
    };

    private static RegistryWriteResult Write(RegistryKey root, string subKey, string valueName, object value, RegistryValueKind kind)
    {
        try
        {
            // Só a gravação de um valor conhecido pode passar pela lista de exceções; apagar continua bloqueado.
            SystemSafeguard.EnsureRegistryWriteAllowed(subKey, ReferenceEquals(root, Registry.LocalMachine) ? valueName : null);
            using var key = root.CreateSubKey(subKey, writable: true);
            if (key is null) return RegistryWriteResult.Fail($"O Windows não permitiu abrir ou criar {Describe(root, subKey)}.");
            key.SetValue(valueName, value, kind);
            var readBack = key.GetValue(valueName, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
            if (readBack is null)
            {
                return RegistryWriteResult.Fail($"Falha de integridade: {valueName} foi gravado mas não persistiu em {Describe(root, subKey)} (possível bloqueio por antivírus/política do Windows).");
            }
            var written = FormatValue(value);
            SystemChangeLog.Record("registry-write", $"{Describe(root, subKey)}\\{valueName}={written}");
            return RegistryWriteResult.Ok($"{valueName}={written} gravado e verificado em {Describe(root, subKey)}.");
        }
        catch (UnauthorizedAccessException)
        {
            return RegistryWriteResult.Fail(AccessDeniedMessage(root, subKey));
        }
        catch (System.Security.SecurityException)
        {
            return RegistryWriteResult.Fail(AccessDeniedMessage(root, subKey));
        }
        catch (Exception exception)
        {
            Trace.WriteLine($"[dlrow] RegistryService.Write falhou em {subKey}\\{valueName}: {exception}");
            return RegistryWriteResult.Fail(exception.Message);
        }
    }

    private static void Throw(RegistryWriteResult result, RegistryKey root, string subKey, string valueName)
    {
        if (result.Success) return;
        throw new InvalidOperationException($"{Describe(root, subKey)}\\{valueName}: {result.Message}");
    }

    private static string AccessDeniedMessage(RegistryKey root, string subKey) =>
        ReferenceEquals(root, Registry.LocalMachine) || ReferenceEquals(root, Registry.ClassesRoot)
            ? $"Permissão negada em {Describe(root, subKey)}. Execute o Aetheris como Administrador."
            : $"Permissão negada em {Describe(root, subKey)}.";

    private static string Describe(RegistryKey root, string subKey) => $"{ShortName(root)}\\{subKey}";

    private static string ShortName(RegistryKey root) => root.Name switch
    {
        "HKEY_LOCAL_MACHINE" => "HKLM",
        "HKEY_CURRENT_USER" => "HKCU",
        "HKEY_CLASSES_ROOT" => "HKCR",
        "HKEY_USERS" => "HKU",
        "HKEY_CURRENT_CONFIG" => "HKCC",
        var name => name
    };

    /// <summary>
    /// Abre subchaves de <paramref name="parentPath"/> que já possuem
    /// <paramref name="valueName"/> definido, em modo leitura/escrita.
    /// Usado para tocar apenas valores existentes de drivers (AMD/NVIDIA) sem inventar chaves.
    /// O chamador é responsável por descartar cada chave devolvida.
    /// </summary>
    public static IReadOnlyList<RegistryKey> OpenWritableSubKeysWithValue(RegistryKey root, string parentPath, string valueName)
    {
        var matches = new List<RegistryKey>();
        RegistryKey? parent = null;
        try
        {
            parent = root.OpenSubKey(parentPath, RegistryKeyPermissionCheck.ReadSubTree);
            if (parent is null) return matches;
            foreach (var name in parent.GetSubKeyNames())
            {
                RegistryKey? child = null;
                try
                {
                    child = parent.OpenSubKey(name, RegistryKeyPermissionCheck.ReadWriteSubTree, RegistryRights.ReadKey | RegistryRights.WriteKey);
                    if (child?.GetValue(valueName) is not null) { matches.Add(child); child = null; }
                }
                catch (UnauthorizedAccessException) { }
                catch (Exception exception)
                {
                    Trace.WriteLine($"[dlrow] RegistryService.OpenWritableSubKeysWithValue ignorou {name}: {exception.Message}");
                }
                finally { child?.Dispose(); }
            }
        }
        catch (Exception exception)
        {
            Trace.WriteLine($"[dlrow] RegistryService.OpenWritableSubKeysWithValue falhou em {parentPath}: {exception.Message}");
        }
        finally { parent?.Dispose(); }
        return matches;
    }
}
