using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using FlaUI.Core;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using FlaUI.Core.Tools;
using FlaUI.UIA3;

internal static class Program
{
    private static readonly List<string> Failures = new();
    private static int _passed;

    private static int Main(string[] args)
    {
        var executable = args.Length > 0 ? Path.GetFullPath(args[0]) :
            Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "dist", "Aetheris.exe"));

        if (!File.Exists(executable))
        {
            Console.Error.WriteLine($"FAIL: executable not found: {executable}");
            return 2;
        }

        using var app = Application.Launch(executable);
        using var automation = new UIA3Automation();
        var desktop = automation.GetDesktop();
        var deadline = DateTime.UtcNow.AddSeconds(30);
        Window? window = null;

        while (DateTime.UtcNow < deadline)
        {
            // Match the process launched by this test. Matching only by title can
            // accidentally attach to a user's already-open copy and manipulate it.
            window = desktop.FindAllChildren(cf => cf.ByControlType(ControlType.Window))
                .Select(e => e.AsWindow())
                .FirstOrDefault(w =>
                    w.Properties.ProcessId.Value == app.ProcessId &&
                    (w.Title ?? "").Contains("Aetheris", StringComparison.OrdinalIgnoreCase));
            if (window is not null) break;
            Thread.Sleep(400);
        }

        if (window is null)
        {
            Console.Error.WriteLine("FAIL: main window did not appear within 30 seconds.");
            return 3;
        }

        Console.WriteLine($"APP_START: PASS | title='{window.Title}' | pid={app.ProcessId} | bounds={window.BoundingRectangle}");
        Pass("Application startup");

        // On a Windows profile that never opened Aetheris, the first-run notice takes the place
        // of the home page and the sidebar only exists after it is accepted.
        var firstRunAccept = window.FindFirstDescendant(cf => cf.ByAutomationId("FirstRunAcceptButton"));
        if (firstRunAccept is not null)
        {
            firstRunAccept.AsButton().Invoke();
            Thread.Sleep(600);
            if (FindButton(window, "Início") is null)
                Fail("The sidebar did not come back after the first-run notice was accepted.");
            else
                Pass("First-run notice accepted");
        }

        // Wait for the home dashboard's real status refresh before evaluating its appearance.
        if (WaitForStartupSettled(window, TimeSpan.FromSeconds(15)))
            Pass("Home dashboard status finished loading");
        else
            Fail("Home dashboard still shows loading placeholders after 15 seconds.");

        var visualAuditPath = args.Length > 1
            ? Path.GetFullPath(args[1])
            : Path.Combine(AppContext.BaseDirectory, "Aetheris-Visual-Audit.png");
        try
        {
            window.Focus();
            Thread.Sleep(500);
            WindowSnapshot.Save(window, visualAuditPath);
            if (File.Exists(visualAuditPath) && new FileInfo(visualAuditPath).Length > 10_000)
                Pass($"Visual screenshot captured ({new FileInfo(visualAuditPath).Length:N0} bytes)");
            else
                Fail("Visual screenshot file was not created or is unexpectedly small.");
        }
        catch (Exception ex)
        {
            Fail($"Visual screenshot capture failed: {ex.GetType().Name}: {ex.Message}");
        }

        var searchField = window.FindAllDescendants(cf => cf.ByControlType(ControlType.Edit))
            .FirstOrDefault(element => string.Equals(element.Name?.Trim(), "Pesquisar no painel", StringComparison.OrdinalIgnoreCase));
        if (searchField is not null) Pass("Global search has an accessible name");
        else Fail("Global search field was not exposed with its accessible name.");

        // Exercise every top-level route without activating any system-changing action.
        // This also catches pages that lock the dispatcher during their initial refresh.
        var topLevelPages = new[]
        {
            "Início", "Jogos", "Engenharia Pro", "Otimizações", "Debloat",
            "Rede", "Reparo", "Diagnóstico", "Perfil e ajustes", "Pós-formatação"
        };
        foreach (var pageName in topLevelPages)
        {
            var nav = FindButton(window, pageName);
            if (nav is null)
            {
                Fail($"Top-level navigation button '{pageName}' was not found.");
                continue;
            }

            try
            {
                nav.Invoke();
                Thread.Sleep(650);
                if (IsProcessResponsive(app.ProcessId, window))
                    Pass($"Top-level navigation: {pageName}");
                else
                    Fail($"Application became unavailable after opening '{pageName}'.");

                if (pageName.Equals("Otimizações", StringComparison.OrdinalIgnoreCase) && args.Length > 3)
                {
                    try
                    {
                        Thread.Sleep(900);
                        var optimizationScreenshot = Path.GetFullPath(args[3]);
                        WindowSnapshot.Save(window, optimizationScreenshot);
                        var optimizationBytes = new FileInfo(optimizationScreenshot).Length;
                        if (optimizationBytes > 10_000)
                            Pass($"Optimization page screenshot captured ({optimizationBytes:N0} bytes)");
                        else
                            Fail($"Optimization page screenshot is unexpectedly small ({optimizationBytes:N0} bytes).");
                    }
                    catch (Exception captureException)
                    {
                        Fail($"Optimization screenshot capture failed: {captureException.GetType().Name}: {captureException.Message}");
                    }
                }

                if (pageName.Equals("Jogos", StringComparison.OrdinalIgnoreCase))
                {
                    if (args.Length > 2)
                    {
                        try
                        {
                            Thread.Sleep(1200);
                            WindowSnapshot.Save(window, Path.GetFullPath(args[2]));
                            Pass($"Games page screenshot captured ({new FileInfo(Path.GetFullPath(args[2])).Length:N0} bytes)");
                        }
                        catch (Exception captureException)
                        {
                            Fail($"Games screenshot capture failed: {captureException.GetType().Name}: {captureException.Message}");
                        }
                    }

                }
            }
            catch (Exception ex)
            {
                Fail($"Top-level navigation '{pageName}' threw {ex.GetType().Name}: {ex.Message}");
            }
        }

        // SysMain may only be changed in the safe direction: if already altered,
        // the UI may offer restoration; at the Windows default, the toggle must be disabled.
        NavigateTo(window, "Otimizações");
        var sysMainToggle = window.FindAllDescendants()
            .FirstOrDefault(element => string.Equals(element.Name?.Trim(), "SysMain (protegido)", StringComparison.OrdinalIgnoreCase));
        var sysMainStatus = window.FindFirstDescendant(cf => cf.ByAutomationId("Opt24SysMainTag"));
        if (sysMainToggle is null || sysMainStatus is null)
        {
            Fail("Protected SysMain control or status was not exposed to UI Automation.");
        }
        else
        {
            var statusText = sysMainStatus.Name?.Trim() ?? string.Empty;
            if (!statusText.StartsWith("ATIVADO", StringComparison.OrdinalIgnoreCase) &&
                !statusText.StartsWith("DESATIVADO", StringComparison.OrdinalIgnoreCase))
            {
                Thread.Sleep(900);
                statusText = sysMainStatus.Name?.Trim() ?? string.Empty;
            }

            if (statusText.StartsWith("ATIVADO", StringComparison.OrdinalIgnoreCase) &&
                sysMainToggle.Properties.IsEnabled.Value)
                Pass("SysMain control permits restoration only when already altered");
            else if (statusText.StartsWith("DESATIVADO", StringComparison.OrdinalIgnoreCase) &&
                     !sysMainToggle.Properties.IsEnabled.Value)
                Pass("SysMain control is disabled while Windows default is preserved");
            else
                Fail($"SysMain control does not match its real state: status='{statusText}', enabled={sysMainToggle.Properties.IsEnabled.Value}.");
        }

        // Selecting a preset must not execute it. If a regression opens the confirmation
        // dialog, cancel it so the smoke test never applies system changes.
        var advancedPreset = window.FindAllDescendants(cf => cf.ByControlType(ControlType.Button))
            .FirstOrDefault(element => (element.Name ?? "").Contains("Avançado", StringComparison.OrdinalIgnoreCase));
        if (advancedPreset is null)
        {
            Fail("Advanced preset button was not found.");
        }
        else
        {
            advancedPreset.AsButton().Invoke();
            Thread.Sleep(450);
            var unexpectedDialog = desktop.FindAllChildren(cf => cf.ByControlType(ControlType.Window))
                .Select(element => element.AsWindow())
                .FirstOrDefault(candidate =>
                    candidate.Properties.ProcessId.Value == app.ProcessId &&
                    candidate.FindAllDescendants(cf => cf.ByControlType(ControlType.Text))
                        // The batch confirmation asks "Aplicar N alterações?" and, when Windows refuses
                        // the restore point, "Aplicar sem ponto de restauração?".
                        .Any(textElement =>
                            (textElement.Name ?? "").StartsWith("Aplicar ", StringComparison.Ordinal) &&
                            (textElement.Name ?? "").EndsWith('?')));
            if (unexpectedDialog is not null)
            {
                var cancel = FindButton(unexpectedDialog, "Cancelar");
                cancel?.Invoke();
                Fail("Selecting a preset opened a confirmation dialog before Apply; no optimization was executed.");
            }
            else
            {
                Pass("Preset selection waits for explicit Apply click");
            }
        }

        // The suite does not activate a preset, apply an optimization, change
        // registry/services/network, or invoke cleanup.
        NavigateTo(window, "Componentes");
        AssertVisible(window, "Visão geral", "Components overview");
        if (args.Length > 4)
        {
            if (WaitForComponentsSettled(window, TimeSpan.FromSeconds(10)))
                Pass("Components overview status finished loading");
            else
                Fail("Components overview still shows loading placeholders after 10 seconds.");

            try
            {
                Thread.Sleep(500);
                var componentsScreenshot = Path.GetFullPath(args[4]);
                WindowSnapshot.Save(window, componentsScreenshot);
                var componentsBytes = new FileInfo(componentsScreenshot).Length;
                if (componentsBytes > 10_000)
                    Pass($"Components page screenshot captured ({componentsBytes:N0} bytes)");
                else
                    Fail($"Components page screenshot is unexpectedly small ({componentsBytes:N0} bytes).");
            }
            catch (Exception captureException)
            {
                Fail($"Components screenshot capture failed: {captureException.GetType().Name}: {captureException.Message}");
            }
        }

        var pages = new (string Button, string ExpectedText)[]
        {
            ("Processador", "Processador"),
            ("Placa de vídeo", "GPU"),
            ("Memória", "Memória"),
            ("Armazenamento", "Armazenamento"),
            ("Entrada", "Mouse")
        };

        foreach (var page in pages)
        {
            NavigateTo(window, "Componentes");
            var button = FindButton(window, page.Button);
            if (button is null)
            {
                Fail($"Component subpage button '{page.Button}' was not found.");
                continue;
            }

            try
            {
                button.Invoke();
                Thread.Sleep(800);
                if (!WaitForText(window, page.ExpectedText, TimeSpan.FromSeconds(5)))
                    Fail($"'{page.Button}' did not display expected page text '{page.ExpectedText}'.");
                else
                    Pass($"Component subpage: {page.Button}");

                if (!IsProcessResponsive(app.ProcessId, window))
                    Fail($"Application became unavailable after opening '{page.Button}'.");

                if (page.Button == "Entrada")
                {
                    AssertVisible(window, "Repetição de teclas mais rápida", "Key repeat control label");
                    AssertVisible(window, "Velocidade do ponteiro", "Pointer speed control label");
                    var applyInput = FindButton(window, "Aplicar alterações");
                    if (applyInput is null) Fail("Input apply button was not found.");
                    else Pass("Input apply button is present");

                    var toggleElements = window.FindAllDescendants()
                        .Where(element => element.Patterns.Toggle.IsSupported)
                        .ToArray();
                    var inputToggles = toggleElements.Length;
                    if (inputToggles >= 2) Pass($"Input controls exposed to UI Automation ({inputToggles} toggle controls)");
                    else Fail($"Expected at least two input controls, found {inputToggles}.");

                    var keyboardFocusableToggles = toggleElements
                        .Count(element => element.Properties.IsKeyboardFocusable.Value);
                    if (keyboardFocusableToggles >= 2)
                        Pass($"Keyboard focus available on toggles ({keyboardFocusableToggles}/{inputToggles})");
                    else
                        Fail($"Expected at least two keyboard-focusable toggles, found {keyboardFocusableToggles}/{inputToggles}.");
                }
            }
            catch (Exception ex)
            {
                Fail($"Opening '{page.Button}' threw {ex.GetType().Name}: {ex.Message}");
            }
        }

        // Games page: the list carries every game of the catalog and the detail pane exposes its
        // two switches. Nothing here writes to a game file or changes a process.
        NavigateTo(window, "Jogos");
        var gameList = window.FindFirstDescendant(cf => cf.ByAutomationId("GameList"));
        if (gameList is null)
        {
            Fail("Games list is not accessible.");
        }
        else
        {
            var listed = gameList.FindAllDescendants(cf => cf.ByControlType(ControlType.ListItem)).Length;
            if (listed >= 10)
                Pass($"Games list shows the {listed} games of the catalog");
            else
                Fail($"Games list shows {listed} games; expected the 10 of the catalog.");
        }

        var priorityToggle = window.FindFirstDescendant(cf => cf.ByAutomationId("GamePriorityToggle"));
        var crosshairToggle = window.FindFirstDescendant(cf => cf.ByAutomationId("CrosshairToggle"));
        if (priorityToggle is not null && crosshairToggle is not null)
            Pass("Games detail exposes the priority and crosshair switches");
        else
            Fail("Games detail switches are not accessible.");

        Console.WriteLine($"SUMMARY: {_passed} passed; {Failures.Count} failed.");
        foreach (var failure in Failures) Console.WriteLine($"FAIL: {failure}");

        try { app.Close(); } catch { }
        return Failures.Count == 0 ? 0 : 1;
    }

    private static void NavigateTo(Window window, string name)
    {
        var button = FindButton(window, name);
        if (button is null)
        {
            Fail($"Navigation button '{name}' was not found.");
            return;
        }

        try
        {
            button.Invoke();
            Thread.Sleep(500);
            if (!IsWindowAvailable(window)) Fail($"Window became unavailable after navigation to '{name}'.");
            else Pass($"Navigation: {name}");
        }
        catch (Exception ex)
        {
            Fail($"Navigation to '{name}' threw {ex.GetType().Name}: {ex.Message}");
        }
    }

    private static Button? FindButton(Window window, string name)
    {
        var deadline = DateTime.UtcNow.AddSeconds(3);
        do
        {
            try
            {
                var element = window.FindAllDescendants(cf => cf.ByControlType(ControlType.Button))
                    .FirstOrDefault(e => string.Equals(e.Name?.Trim(), name, StringComparison.OrdinalIgnoreCase));
                if (element is null && name.Equals("Engenharia Pro", StringComparison.OrdinalIgnoreCase))
                    element = window.FindFirstDescendant(cf => cf.ByAutomationId("ProEngineeringNav"));
                if (element is not null) return element.AsButton();
            }
            catch { }
            Thread.Sleep(200);
        } while (DateTime.UtcNow < deadline);

        return null;
    }

    private static bool WaitForStartupSettled(Window window, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            try
            {
                var names = window.FindAllDescendants(cf => cf.ByControlType(ControlType.Text))
                    .Select(element => element.Name?.Trim() ?? string.Empty)
                    .ToArray();
                // A tela inicial mostra este texto até a primeira leitura do Windows terminar.
                var readPending = names.Any(name => name.Equals("Lendo o estado do Windows", StringComparison.OrdinalIgnoreCase));
                if (!readPending) return true;
            }
            catch { }
            Thread.Sleep(250);
        }
        return false;
    }

    private static bool WaitForComponentsSettled(Window window, TimeSpan timeout)
    {
        var ids = new[]
        {
            "ComponentsCpuNameText",
            "ComponentsGpuNameText",
            "ComponentsMemoryText",
            "ComponentsStorageText"
        };
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            try
            {
                var values = ids.Select(id => window.FindFirstDescendant(cf => cf.ByAutomationId(id))?.Name?.Trim())
                    .ToArray();
                if (values.All(value => !string.IsNullOrWhiteSpace(value) &&
                    !value.Equals("Consultando...", StringComparison.OrdinalIgnoreCase)))
                    return true;
            }
            catch { }
            Thread.Sleep(250);
        }
        return false;
    }

    private static bool WaitForText(Window window, string text, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            try
            {
                if (window.FindAllDescendants(cf => cf.ByControlType(ControlType.Text))
                    .Any(e => (e.Name ?? "").Contains(text, StringComparison.OrdinalIgnoreCase)))
                    return true;
            }
            catch { }
            Thread.Sleep(200);
        }
        return false;
    }

    private static void AssertVisible(Window window, string text, string label)
    {
        if (WaitForText(window, text, TimeSpan.FromSeconds(5))) Pass(label);
        else Fail($"Expected visible text '{text}' was not found for {label}.");
    }

    private static bool IsProcessResponsive(int processId, Window window)
    {
        try
        {
            using var process = Process.GetProcessById(processId);
            return !process.HasExited && IsWindowAvailable(window);
        }
        catch { return false; }
    }

    private static bool IsWindowAvailable(Window window)
    {
        try { return window.IsAvailable; } catch { return false; }
    }

    private static void Pass(string message)
    {
        _passed++;
        Console.WriteLine($"PASS: {message}");
    }

    private static void Fail(string message)
    {
        Failures.Add(message);
        Console.WriteLine($"FAIL: {message}");
    }
}

internal static class WindowSnapshot
{
    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool GetWindowRect(IntPtr handle, out NativeRect rect);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool PrintWindow(IntPtr handle, IntPtr deviceContext, uint flags);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr GetDC(IntPtr handle);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern int ReleaseDC(IntPtr handle, IntPtr deviceContext);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern bool BitBlt(IntPtr destination, int x, int y, int width, int height, IntPtr source, int sourceX, int sourceY, int rasterOperation);

    public static void Save(Window window, string path)
    {
        var handle = new IntPtr(window.Properties.NativeWindowHandle.Value);
        if (!GetWindowRect(handle, out var rect))
            throw new InvalidOperationException($"GetWindowRect failed: {Marshal.GetLastWin32Error()}");

        var width = rect.Right - rect.Left;
        var height = rect.Bottom - rect.Top;
        if (width <= 0 || height <= 0)
            throw new InvalidOperationException($"Invalid window bounds: {width}x{height}");

        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        using var bitmap = new Bitmap(width, height, PixelFormat.Format32bppArgb);
        using var graphics = Graphics.FromImage(bitmap);
        var hdc = graphics.GetHdc();
        bool captured = false;
        try
        {
            // The UI automation test keeps Aetheris visible. Prefer the actual desktop
            // pixels: PrintWindow may report success while producing a tiny/blank WPF image.
            var screenDc = GetDC(IntPtr.Zero);
            if (screenDc != IntPtr.Zero)
            {
                try
                {
                    captured = BitBlt(hdc, 0, 0, width, height, screenDc, rect.Left, rect.Top, 0x00CC0020);
                }
                finally
                {
                    ReleaseDC(IntPtr.Zero, screenDc);
                }
            }

            // Use PrintWindow only if desktop capture is unavailable.
            if (!captured)
                captured = PrintWindow(handle, hdc, 2u) || PrintWindow(handle, hdc, 0u);
        }
        finally
        {
            graphics.ReleaseHdc(hdc);
        }

        if (!captured)
            throw new InvalidOperationException($"Window capture failed: {Marshal.GetLastWin32Error()}");

        // BitBlt can report success while a WPF window is occluded or captured as a
        // blank surface. Validate dimensions and sampled pixel diversity, then retry
        // through PrintWindow before accepting an incomplete audit image.
        if (!HasVisualContent(bitmap))
        {
            using var fallbackGraphics = Graphics.FromImage(bitmap);
            var fallbackHdc = fallbackGraphics.GetHdc();
            bool fallbackCaptured;
            try
            {
                fallbackCaptured = PrintWindow(handle, fallbackHdc, 2u) || PrintWindow(handle, fallbackHdc, 0u);
            }
            finally
            {
                fallbackGraphics.ReleaseHdc(fallbackHdc);
            }

            if (!fallbackCaptured || !HasVisualContent(bitmap))
                throw new InvalidOperationException(
                    $"Captured image failed validation ({bitmap.Width}x{bitmap.Height}; visual content missing).");
        }

        bitmap.Save(path, ImageFormat.Png);
    }

    private static bool HasVisualContent(Bitmap bitmap)
    {
        if (bitmap.Width < 900 || bitmap.Height < 600)
            return false;

        var sampledColors = new HashSet<int>();
        var stepX = Math.Max(1, bitmap.Width / 24);
        var stepY = Math.Max(1, bitmap.Height / 24);
        for (var y = stepY / 2; y < bitmap.Height; y += stepY)
        {
            for (var x = stepX / 2; x < bitmap.Width; x += stepX)
            {
                sampledColors.Add(bitmap.GetPixel(x, y).ToArgb());
                if (sampledColors.Count >= 16)
                    return true;
            }
        }

        return false;
    }
}