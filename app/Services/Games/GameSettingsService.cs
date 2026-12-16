using System.Globalization;
using System.IO;
using System.Text;

namespace DlrowOptimizer;

public enum GameConfigAvailability
{
    /// <summary>O Aetheris não conhece o arquivo de configuração deste jogo.</summary>
    NotSupported,

    /// <summary>O arquivo ainda não existe neste PC: o jogo o cria na primeira vez que abre.</summary>
    FileNotFound,

    /// <summary>O arquivo existe, mas o Windows não deixou lê-lo.</summary>
    Unreadable,

    Ready
}

/// <summary>Uma linha do arquivo: o que ela vale agora e o que passa a valer com o perfil escolhido.</summary>
public sealed record GameConfigRow(string Label, string Current, string Target, bool Changes);

/// <summary>O arquivo de configuração de um jogo, lido agora, diante de um perfil.</summary>
/// <param name="BackupTakenAt">Quando a cópia mais recente foi guardada, no horário local.</param>
/// <param name="CanRestore">Há uma cópia guardada e ela é diferente do arquivo atual.</param>
public sealed record GameConfigState(
    GameConfigAvailability Availability,
    string? FilePath,
    bool IsReadOnly,
    IReadOnlyList<GameConfigRow> Rows,
    DateTime? BackupTakenAt,
    bool CanRestore)
{
    public int PendingChanges => Rows.Count(row => row.Changes);

    public static GameConfigState Unavailable(GameConfigAvailability availability, string? filePath = null) =>
        new(availability, filePath, false, [], null, false);
}

public sealed record GameConfigResult(bool Success, string Message);

/// <summary>
/// Lê o arquivo de configuração de um jogo e aplica um perfil a ele.
///
/// A leitura vem primeiro: só aparecem as linhas que existem no arquivo deste PC, com o valor que
/// o jogo gravou, e aplicar troca só o valor dessas linhas, no formato em que estavam. Antes de
/// gravar, o arquivo inteiro é copiado para o lado. Desfazer volta à cópia mais recente e a
/// consome, então cada vez que se desfaz o arquivo recua uma aplicação.
///
/// O arquivo só é alterado com o jogo fechado: um jogo aberto regrava a configuração ao sair.
/// </summary>
public sealed class GameSettingsService
{
    private const int BackupsToKeep = 5;

    private readonly Func<GameEnvironment> _environment;
    private readonly FileBackupService _backups = new();

    public GameSettingsService()
        : this(GameEnvironment.Current)
    {
    }

    /// <summary>Para testes: as pastas vêm de quem chama.</summary>
    public GameSettingsService(Func<GameEnvironment> environment) => _environment = environment;

    public static string ProfileName(GameProfile profile) => profile switch
    {
        GameProfile.Performance => "Desempenho",
        GameProfile.Balanced => "Equilibrado",
        _ => "Qualidade"
    };

    /// <summary>Indica se o arquivo de configuração do jogo existe neste PC.</summary>
    public bool HasFile(GameDefinition game) => game.Config is { } source && FindFile(source) is not null;

    /// <summary>O estado do arquivo diante do perfil: nada é gravado.</summary>
    public GameConfigState Read(GameDefinition game, GameProfile profile)
    {
        if (game.Config is not { } source) return GameConfigState.Unavailable(GameConfigAvailability.NotSupported);

        var file = FindFile(source);
        if (file is null) return GameConfigState.Unavailable(GameConfigAvailability.FileNotFound);

        try
        {
            var text = ConfigDocument.Load(file).Text;
            var backup = _backups.FindLatest(file);
            var canRestore = backup is not null &&
                             !FileBackupService.ComputeSha256(backup.Path).Equals(FileBackupService.ComputeSha256(file), StringComparison.OrdinalIgnoreCase);

            return new GameConfigState(
                GameConfigAvailability.Ready,
                file,
                IsReadOnly(file),
                BuildRows(source, text, profile),
                backup?.TakenAtUtc.ToLocalTime(),
                canRestore);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            AppLogger.Warning("O arquivo de configuração do jogo não foi lido", new { jogo = game.Id, erro = exception.Message });
            return GameConfigState.Unavailable(GameConfigAvailability.Unreadable, file);
        }
    }

    /// <summary>Grava no arquivo os valores do perfil, depois de guardar uma cópia dele.</summary>
    public GameConfigResult Apply(GameDefinition game, GameProfile profile, bool gameIsRunning)
    {
        if (Refusal(game, gameIsRunning, out var source, out var file) is { } refusal) return refusal;

        // Depois de gravar, um erro não pode mais dizer que o arquivo ficou como estava.
        var saved = false;
        try
        {
            var document = ConfigDocument.Load(file);
            var changed = 0;
            var text = document.Text;
            foreach (var setting in source.Settings)
            {
                if (setting.Target(profile) is not { } target) continue;
                text = GameConfigText.Write(source.Format, text, setting.Key, raw =>
                {
                    var replacement = Format(setting, raw, target);
                    if (replacement is null || replacement == raw) return null;
                    changed++;
                    return replacement;
                });
            }

            if (changed == 0)
                return new GameConfigResult(true, $"O arquivo já está igual ao perfil {ProfileName(profile)}. Nada foi alterado.");

            _backups.CreateBackup(file);
            document.Save(text);
            saved = true;

            if (ConfigDocument.Load(file).Text != text)
            {
                var restored = _backups.RestoreLatest(file);
                AppLogger.Error("O arquivo de configuração não ficou como foi gravado", data: new { jogo = game.Id, restaurado = restored.Success, motivo = restored.Message });
                return new GameConfigResult(false,
                    restored.Success ? "O arquivo não ficou como o Aetheris gravou, então a cópia de antes foi restaurada." :
                    restored.TargetModified ? "O arquivo não ficou como o Aetheris gravou. A cópia de antes foi posta no lugar, mas o Aetheris não confirmou que o arquivo ficou igual a ela. A cópia continua na mesma pasta." :
                    "O arquivo não ficou como o Aetheris gravou e a cópia de antes não pôde ser restaurada. Ela está na mesma pasta do arquivo.");
            }

            try
            {
                _backups.Prune(file, BackupsToKeep);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                AppLogger.Warning("As cópias antigas do arquivo de configuração não foram apagadas", new { jogo = game.Id, erro = exception.Message });
            }

            AppLogger.Info("Perfil aplicado ao arquivo de configuração", new { jogo = game.Id, perfil = profile.ToString(), linhas = changed, arquivo = file });
            return new GameConfigResult(true, changed == 1
                ? $"1 linha alterada em {Path.GetFileName(file)}. A cópia de antes ficou na mesma pasta."
                : $"{changed.ToString(CultureInfo.InvariantCulture)} linhas alteradas em {Path.GetFileName(file)}. A cópia de antes ficou na mesma pasta.");
        }
        catch (Exception exception) when (saved && exception is IOException or UnauthorizedAccessException)
        {
            AppLogger.Error("O arquivo de configuração do jogo foi gravado, mas não foi conferido", exception, new { jogo = game.Id });
            return new GameConfigResult(false, "O arquivo foi alterado, mas o Aetheris não conseguiu conferir o resultado. A cópia de antes está na mesma pasta.");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            AppLogger.Error("O arquivo de configuração do jogo não foi gravado", exception, new { jogo = game.Id });
            return new GameConfigResult(false, "O Windows não deixou gravar o arquivo de configuração. Ele ficou como estava.");
        }
    }

    /// <summary>Volta o arquivo à cópia guardada antes da última aplicação.</summary>
    public GameConfigResult Restore(GameDefinition game, bool gameIsRunning)
    {
        if (Refusal(game, gameIsRunning, out _, out var file) is { } refusal) return refusal;

        var result = _backups.RestoreLatest(file);
        if (result.Success)
        {
            // O arquivo agora é igual à cópia, conferido por SHA-256: ela não guarda mais nada.
            if (result.BackupPath is { } restored) _backups.Discard(restored);
            AppLogger.Info("Cópia do arquivo de configuração restaurada", new { jogo = game.Id, arquivo = file });
            return new GameConfigResult(true, $"{Path.GetFileName(file)} voltou ao que era antes da última aplicação.");
        }

        if (result.TargetModified)
        {
            // A cópia já está no lugar do arquivo, mas sem conferência: ela fica guardada, e o próximo desfazer a tenta de novo.
            AppLogger.Warning("A cópia do arquivo de configuração foi posta no lugar, mas não foi conferida", new { jogo = game.Id, motivo = result.Message });
            return new GameConfigResult(false, "O arquivo foi substituído pela cópia guardada, mas o Aetheris não confirmou que ele ficou igual a ela. A cópia continua na mesma pasta.");
        }

        AppLogger.Warning("A cópia do arquivo de configuração não foi restaurada", new { jogo = game.Id, motivo = result.Message });
        return new GameConfigResult(false, "A cópia guardada não pôde ser restaurada. O arquivo ficou como estava.");
    }

    /// <summary>O motivo para não gravar agora, ou nulo com o arquivo e a origem prontos para uso.</summary>
    private GameConfigResult? Refusal(GameDefinition game, bool gameIsRunning, out GameConfigSource source, out string file)
    {
        source = game.Config!;
        file = string.Empty;

        if (game.Config is null)
            return new GameConfigResult(false, $"O Aetheris não altera a configuração do {game.Name}.");
        if (gameIsRunning)
            return new GameConfigResult(false, $"Feche o {game.Name} antes. Um jogo aberto regrava o arquivo ao sair e desfaria a mudança.");
        if (FindFile(game.Config) is not { } found)
            return new GameConfigResult(false, "O arquivo de configuração não está neste PC. O jogo o cria na primeira vez que abre.");
        if (IsReadOnly(found))
            return new GameConfigResult(false, "O arquivo está marcado como somente leitura e ficou como estava. Desmarque essa opção nas propriedades do arquivo para o Aetheris poder alterá-lo.");

        file = found;
        return null;
    }

    /// <summary>O arquivo em uso: entre os que existem, o gravado por último.</summary>
    private string? FindFile(GameConfigSource source)
    {
        try
        {
            return source.Candidates(_environment())
                .OrderByDescending(File.GetLastWriteTimeUtc)
                .FirstOrDefault();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static List<GameConfigRow> BuildRows(GameConfigSource source, string text, GameProfile profile)
    {
        var rows = new List<GameConfigRow>();
        foreach (var setting in source.Settings)
        {
            if (GameConfigText.Read(source.Format, text, setting.Key) is not { } raw) continue;

            if (ReadValue(setting, raw) is not { } current)
            {
                // Um valor que o Aetheris não entende aparece como está e nunca é alterado.
                rows.Add(new GameConfigRow(setting.Label, raw, raw, false));
                continue;
            }

            var target = setting.Target(profile) ?? current;
            rows.Add(new GameConfigRow(setting.Label, Display(setting, current), Display(setting, target), target != current));
        }

        return rows;
    }

    private static int? ReadValue(GameSetting setting, string raw)
    {
        if (setting.Kind == GameSettingKind.Toggle)
            return GameConfigValue.ReadToggle(raw) is { } on ? (on ? 1 : 0) : null;
        return GameConfigValue.TryReadLevel(raw, out var level) ? level : null;
    }

    /// <summary>O novo valor no formato do atual, ou nulo quando o atual não é um valor conhecido.</summary>
    private static string? Format(GameSetting setting, string raw, int target)
    {
        if (ReadValue(setting, raw) is null) return null;
        return setting.Kind == GameSettingKind.Toggle
            ? GameConfigValue.FormatToggle(raw, target != 0)
            : GameConfigValue.FormatLevel(raw, target);
    }

    private static string Display(GameSetting setting, int value)
    {
        var number = value.ToString(CultureInfo.InvariantCulture);
        if (setting.ValueNames is not null && setting.ValueNames.TryGetValue(value, out var name))
            return setting.Kind == GameSettingKind.Toggle ? name : $"{name} ({number})";
        if (setting.Kind == GameSettingKind.Toggle) return value != 0 ? "Ligado" : "Desligado";
        return number;
    }

    private static bool IsReadOnly(string file) => (File.GetAttributes(file) & FileAttributes.ReadOnly) != 0;

    /// <summary>
    /// O texto de um arquivo com a codificação em que ele estava, para gravar de volta os mesmos
    /// bytes em tudo o que não foi alterado.
    /// </summary>
    private sealed class ConfigDocument
    {
        private readonly string _path;
        private readonly Encoding _encoding;

        private ConfigDocument(string path, string text, Encoding encoding)
        {
            _path = path;
            Text = text;
            _encoding = encoding;
        }

        public string Text { get; }

        public static ConfigDocument Load(string path)
        {
            var bytes = File.ReadAllBytes(path);
            if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
                return Decode(path, bytes, 3, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
            if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
                return Decode(path, bytes, 2, new UnicodeEncoding(bigEndian: false, byteOrderMark: true));
            if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
                return Decode(path, bytes, 2, new UnicodeEncoding(bigEndian: true, byteOrderMark: true));

            try
            {
                return Decode(path, bytes, 0, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true));
            }
            catch (DecoderFallbackException)
            {
                // Não é UTF-8: Latin-1 leva cada byte a um caractere e de volta ao mesmo byte.
                return Decode(path, bytes, 0, Encoding.Latin1);
            }
        }

        public void Save(string text)
        {
            var temporary = _path + ".aetheris-" + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    stream.Write(_encoding.GetPreamble());
                    stream.Write(_encoding.GetBytes(text));
                    stream.Flush(flushToDisk: true);
                }

                try
                {
                    // Mantém as permissões e os atributos do arquivo original.
                    File.Replace(temporary, _path, destinationBackupFileName: null);
                }
                catch (Exception exception) when (exception is IOException or PlatformNotSupportedException)
                {
                    File.Move(temporary, _path, overwrite: true);
                }
            }
            finally
            {
                try { if (File.Exists(temporary)) File.Delete(temporary); } catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { }
            }
        }

        private static ConfigDocument Decode(string path, byte[] bytes, int offset, Encoding encoding) =>
            new(path, encoding.GetString(bytes, offset, bytes.Length - offset), encoding);
    }
}
