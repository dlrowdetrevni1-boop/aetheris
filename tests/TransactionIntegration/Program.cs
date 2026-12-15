using System.Reflection;
using System.Text;
using DlrowOptimizer;
using Microsoft.Win32;

internal static class Program
{
    private static int _passed;
    private static int _failed;

    private static async Task<int> Main()
    {
        var unique = Guid.NewGuid().ToString("N");
        var subKey = $@"Software\Aetheris\IntegrationTests\{unique}";
        var backupRoot = Path.Combine(Path.GetTempPath(), $"Aetheris-TransactionTests-{unique}");
        var fileTestRoot = Path.Combine(Path.GetTempPath(), $"Aetheris-FileTests-{unique}");

        try
        {
            using (var key = Registry.CurrentUser.CreateSubKey(subKey, writable: true)
                ?? throw new InvalidOperationException("Could not create isolated HKCU test key."))
            {
                key.SetValue("DwordValue", 17, RegistryValueKind.DWord);
                key.SetValue("QwordValue", 1234567890123L, RegistryValueKind.QWord);
                key.SetValue("StringValue", "before", RegistryValueKind.String);
                key.SetValue("ExpandValue", "%TEMP%\\before", RegistryValueKind.ExpandString);
                key.SetValue("MultiValue", new[] { "one", "two" }, RegistryValueKind.MultiString);
                key.SetValue("BinaryValue", new byte[] { 0, 1, 2, 255 }, RegistryValueKind.Binary);
                key.DeleteValue("AbsentValue", throwOnMissingValue: false);
            }
            Pass("Created isolated HKCU sandbox with six registry types and one absent value");

            var targets = new List<(RegistryKey root, string subKey, string valueName)>
            {
                (Registry.CurrentUser, subKey, "DwordValue"),
                (Registry.CurrentUser, subKey, "QwordValue"),
                (Registry.CurrentUser, subKey, "StringValue"),
                (Registry.CurrentUser, subKey, "ExpandValue"),
                (Registry.CurrentUser, subKey, "MultiValue"),
                (Registry.CurrentUser, subKey, "BinaryValue"),
                (Registry.CurrentUser, subKey, "AbsentValue")
            };

            var transaction = new TweakTransactionService(backupRoot);
            var backup = await transaction.CreateValidatedBackupAsync(
                new List<string> { "integration-test-only" }, targets, new List<string>());

            if (!backup.Success)
            {
                Fail($"Validated snapshot failed: {backup.ErrorMessage}");
                return Finish();
            }
            Pass("Validated snapshot created in isolated temporary directory");

            var manifestPath = Path.Combine(backupRoot, backup.OperationId, "manifest.json");
            var regPath = Path.Combine(backupRoot, backup.OperationId, "rollback.reg");
            if (File.Exists(manifestPath) && File.Exists(regPath))
                Pass("Transaction manifest and standalone rollback file exist");
            else
                Fail("Transaction manifest or rollback file is missing");

            var regText = File.ReadAllText(regPath, System.Text.Encoding.Unicode);
            if (regText.Contains("hex(b):", StringComparison.OrdinalIgnoreCase) &&
                regText.Contains("hex(2):", StringComparison.OrdinalIgnoreCase) &&
                regText.Contains("hex(7):", StringComparison.OrdinalIgnoreCase) &&
                regText.Contains("hex:", StringComparison.OrdinalIgnoreCase))
                Pass("Rollback .reg serializes QWORD, expandable string, multi-string and binary types");
            else
                Fail("Rollback .reg is missing one or more typed registry encodings");

            using (var key = Registry.CurrentUser.OpenSubKey(subKey, writable: true)
                ?? throw new InvalidOperationException("Sandbox key disappeared before mutation."))
            {
                key.SetValue("DwordValue", 99, RegistryValueKind.DWord);
                key.SetValue("QwordValue", 3L, RegistryValueKind.QWord);
                key.SetValue("StringValue", "changed", RegistryValueKind.String);
                key.SetValue("ExpandValue", "%WINDIR%\\changed", RegistryValueKind.ExpandString);
                key.SetValue("MultiValue", new[] { "changed" }, RegistryValueKind.MultiString);
                key.SetValue("BinaryValue", new byte[] { 9, 9 }, RegistryValueKind.Binary);
                key.SetValue("AbsentValue", "created-after-snapshot", RegistryValueKind.String);
            }
            Pass("Applied controlled mutations to sandbox values only");

            var invalidId = await transaction.RollbackTransactionAsync(@"..\outside");
            if (!invalidId.Success && invalidId.Message.Contains("inválido", StringComparison.OrdinalIgnoreCase))
                Pass("Rollback rejects path-traversal transaction IDs");
            else
                Fail("Rollback did not reject an invalid transaction ID");

            var rollback = await transaction.RollbackTransactionAsync(backup.OperationId);
            if (rollback.Success)
                Pass("Rollback operation completed successfully");
            else
                Fail($"Rollback operation failed: {rollback.Message}");

            using (var key = Registry.CurrentUser.OpenSubKey(subKey, writable: false)
                ?? throw new InvalidOperationException("Sandbox key disappeared after rollback."))
            {
                Check(key.GetValueKind("DwordValue") == RegistryValueKind.DWord && (int)key.GetValue("DwordValue")! == 17,
                    "DWORD value restored with original type and value");
                Check(key.GetValueKind("QwordValue") == RegistryValueKind.QWord && (long)key.GetValue("QwordValue")! == 1234567890123L,
                    "QWORD value restored with original type and value");
                Check(key.GetValueKind("StringValue") == RegistryValueKind.String && (string)key.GetValue("StringValue")! == "before",
                    "String value restored");
                Check(key.GetValueKind("ExpandValue") == RegistryValueKind.ExpandString &&
                    (string)key.GetValue("ExpandValue", null, RegistryValueOptions.DoNotExpandEnvironmentNames)! == "%TEMP%\\before",
                    "Expandable string restored without expanding environment variables");
                Check(key.GetValueKind("MultiValue") == RegistryValueKind.MultiString &&
                    ((string[])key.GetValue("MultiValue")!).SequenceEqual(new[] { "one", "two" }),
                    "Multi-string restored with original elements and type");
                Check(key.GetValueKind("BinaryValue") == RegistryValueKind.Binary &&
                    ((byte[])key.GetValue("BinaryValue")!).SequenceEqual(new byte[] { 0, 1, 2, 255 }),
                    "Binary value restored byte-for-byte");
                Check(key.GetValue("AbsentValue") is null, "Value absent before snapshot was deleted during rollback");
            }

            // Game configuration backup/restore is exercised only in a temporary directory.
            Directory.CreateDirectory(fileTestRoot);
            var gameConfig = Path.Combine(fileTestRoot, "GameUserSettings.ini");
            const string originalIni = "[ScalabilityGroups]\nsg.ResolutionQuality=100.000000\nsg.ShadowQuality=2\n[/Script/Engine.GameUserSettings]\nbUseVSync=True\n";
            File.WriteAllText(gameConfig, originalIni, new UTF8Encoding(false));
            var fileBackups = new FileBackupService();
            var firstFileBackup = fileBackups.CreateBackup(gameConfig);
            Check(File.Exists(firstFileBackup) && File.Exists(firstFileBackup + ".sha256"),
                "Game configuration backup created with SHA-256 sidecar");

            File.WriteAllText(gameConfig, originalIni.Replace("100.000000", "70.000000"), new UTF8Encoding(false));
            var firstRestore = fileBackups.RestoreLatest(gameConfig);
            Check(firstRestore.Success && File.ReadAllText(gameConfig) == originalIni,
                "Game configuration file restored byte-for-byte from verified backup");

            File.WriteAllText(gameConfig, "second state before backup", new UTF8Encoding(false));
            var secondFileBackup = fileBackups.CreateBackup(gameConfig);
            File.WriteAllText(secondFileBackup, "tampered backup", new UTF8Encoding(false));
            File.WriteAllText(gameConfig, "do not leave this state", new UTF8Encoding(false));
            var fallbackRestore = fileBackups.RestoreLatest(gameConfig);
            Check(fallbackRestore.Success && File.ReadAllText(gameConfig) == originalIni,
                "Corrupted newest game backup rejected; older verified backup used");

            File.Delete(gameConfig);
            var missingFileRestore = fileBackups.RestoreLatest(gameConfig);
            Check(missingFileRestore.Success && File.ReadAllText(gameConfig) == originalIni,
                "Deleted game configuration can be restored from a verified backup");

            var setIniValue = typeof(GameOptimizationService).GetMethod("SetIniValue", BindingFlags.NonPublic | BindingFlags.Static)!;
            var transformedIni = (string)setIniValue.Invoke(null, new object[]
            {
                originalIni, "ScalabilityGroups", "sg.ResolutionQuality", "80.000000"
            })!;
            Check(transformedIni.Contains("sg.ResolutionQuality=80.000000", StringComparison.Ordinal) &&
                transformedIni.Contains("sg.ShadowQuality=2", StringComparison.Ordinal) &&
                transformedIni.Contains("bUseVSync=True", StringComparison.Ordinal),
                "INI transformation changes only the requested setting");

            var setVcfgValue = typeof(GameOptimizationService).GetMethod("SetVcfgValue", BindingFlags.NonPublic | BindingFlags.Static)!;
            var originalVcfg = "\"fps_max\" \"300\"\n\"engine_no_focus_sleep\" \"1\"";
            var transformedVcfg = (string)setVcfgValue.Invoke(null, new object[] { originalVcfg, "fps_max", "0" })!;
            Check(transformedVcfg.Contains("\"fps_max\"\t\t\"0\"", StringComparison.Ordinal) &&
                transformedVcfg.Contains("\"engine_no_focus_sleep\" \"1\"", StringComparison.Ordinal),
                "VCFG transformation updates the requested value and preserves other settings");

            var setCommandLineArg = typeof(GameOptimizationService).GetMethod("SetCommandLineArg", BindingFlags.NonPublic | BindingFlags.Static)!;
            var transformedCommandLine = (string)setCommandLineArg.Invoke(null, new object[]
            {
                "-frameLimit 60\n-grassQuality 2", "-frameLimit", "0"
            })!;
            Check(transformedCommandLine.Contains("-frameLimit" + Environment.NewLine + "0", StringComparison.Ordinal) &&
                transformedCommandLine.Contains("-grassQuality" + Environment.NewLine + "2", StringComparison.Ordinal),
                "Command-line transformation changes one argument and preserves unrelated options");

            var cleanup = new CleanupService();
            var logs = await cleanup.CleanAsync(CleanupTarget.EventLogs);
            if (!logs.Success && logs.Message.Contains("preserv", StringComparison.OrdinalIgnoreCase))
                Pass("Event log cleanup remains blocked and preserves audit records");
            else
                Fail("Event log cleanup safety guard did not return the expected refusal");

            var recycleBin = await cleanup.CleanAsync(CleanupTarget.RecycleBin, destructiveActionConfirmed: false);
            if (!recycleBin.Success && recycleBin.Message.Contains("confirma", StringComparison.OrdinalIgnoreCase))
                Pass("Recycle Bin cleanup requires explicit confirmation without running cleanup");
            else
                Fail("Recycle Bin confirmation guard did not block the unconfirmed action");

            foreach (var serviceName in new[] { "PcaSvc", "DPS", "DiagTrack", "SysMain", "Sysmon" })
            {
                try
                {
                    SystemSafeguard.EnsureServiceDisableAllowed(serviceName);
                    Fail($"Protected service {serviceName} was not blocked");
                }
                catch (InvalidOperationException)
                {
                    Pass($"Protected service disable blocked: {serviceName}");
                }
            }
        }
        catch (Exception ex)
        {
            Fail($"Unexpected integration test exception: {ex}");
        }
        finally
        {
            try { Registry.CurrentUser.DeleteSubKeyTree(subKey, throwOnMissingSubKey: false); } catch { }
            try { if (Directory.Exists(backupRoot)) Directory.Delete(backupRoot, recursive: true); } catch { }
            try { if (Directory.Exists(fileTestRoot)) Directory.Delete(fileTestRoot, recursive: true); } catch { }
        }

        return Finish();
    }

    private static void Check(bool condition, string label)
    {
        if (condition) Pass(label);
        else Fail(label);
    }

    private static void Pass(string label)
    {
        _passed++;
        Console.WriteLine($"PASS: {label}");
    }

    private static void Fail(string label)
    {
        _failed++;
        Console.WriteLine($"FAIL: {label}");
    }

    private static int Finish()
    {
        Console.WriteLine($"SUMMARY: {_passed} passed; {_failed} failed.");
        return _failed == 0 ? 0 : 1;
    }
}
