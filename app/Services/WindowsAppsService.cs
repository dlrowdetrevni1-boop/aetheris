using System.IO;
using System.Text;
using Microsoft.Win32;

namespace DlrowOptimizer;

/// <summary>Definição de um alvo de debloat. <see cref="PackagePattern"/> é o filtro passado ao PowerShell.</summary>
public sealed record WindowsAppDefinition(string Id, string DisplayName, string PackagePattern, bool IsAppx = true);

/// <summary>Estado de instalação lido do sistema.</summary>
public sealed record WindowsAppState(string Id, bool Installed, string Detail);

/// <summary>Resultado de uma remoção.</summary>
public sealed record WindowsAppActionResult(bool Success, string Message);

/// <summary>
/// Listagem e remoção de pacotes AppX.
///
/// Todo o estado é lido em uma única chamada ao PowerShell: iniciar o processo custa
/// centenas de milissegundos e a versão anterior fazia isso uma vez por pacote,
/// deixando a aba parada por vários segundos.
///
/// Itens que não são AppX (OneDrive, sugestões do Windows) são tratados pelo caminho
/// próprio de cada um, sem inventar chave de Registro.
/// </summary>
public sealed class WindowsAppsService
{
    /// <summary>
    /// Item que não é um pacote: desliga os aplicativos sugeridos no menu Iniciar e o conteúdo
    /// sugerido nas Configurações, para o usuário atual.
    /// </summary>
    public const string WindowsSuggestionsId = "WindowsSuggestions";

    private const string ContentDeliveryPath = @"Software\Microsoft\Windows\CurrentVersion\ContentDeliveryManager";
    private static readonly string[] SuggestionValues = { "SubscribedContent-338393Enabled", "SystemPaneSuggestionsEnabled" };

    /// <summary>Alvos suportados. Os Ids são os mesmos usados pelos toggles da aba.</summary>
    public static IReadOnlyList<WindowsAppDefinition> Definitions { get; } = new List<WindowsAppDefinition>
    {
        new("Xbox", "Xbox Game Bar e apps Xbox", "*Xbox*"),
        new("OneDrive", "OneDrive", "*OneDrive*", IsAppx: false),
        new(WindowsSuggestionsId, "Sugestões do Windows", string.Empty, IsAppx: false),
        new("Maps", "Mapas do Windows", "*WindowsMaps*"),
        new("News", "Notícias e Interesses", "*BingNews*"),
        new("PhoneLink", "Vincular ao Celular", "*YourPhone*"),
        new("Groove", "Groove Música", "*ZuneMusic*"),
        new("Copilot", "Copilot", "*Copilot*"),
        new("Cortana", "Cortana", "*549981C3F5F10*"),
        new("Tips", "Dicas do Windows", "*Getstarted*"),
        new("MailCalendar", "Email e Calendário", "*windowscommunicationsapps*"),
        new("Weather", "Clima", "*BingWeather*"),
        new("Solitaire", "Microsoft Solitaire Collection", "*MicrosoftSolitaireCollection*"),
        new("Teams", "Microsoft Teams pessoal", "*MicrosoftTeams*"),
        new("Movies", "Filmes e TV", "*ZuneVideo*"),
        new("Clipchamp", "Clipchamp", "*Clipchamp*")
    };

    /// <summary>Lê o estado de instalação de todos os alvos em uma única consulta.</summary>
    public async Task<IReadOnlyList<WindowsAppState>> ReadStateAsync(CancellationToken cancellationToken = default)
    {
        var instalados = await ListarPacotesAsync(cancellationToken).ConfigureAwait(false);
        var estados = new List<WindowsAppState>(Definitions.Count);

        foreach (var definicao in Definitions)
        {
            if (definicao.IsAppx)
            {
                var alvo = definicao.PackagePattern.Trim('*');
                var presente = instalados.Any(nome => nome.Contains(alvo, StringComparison.OrdinalIgnoreCase));
                estados.Add(new WindowsAppState(definicao.Id, presente, presente ? "Pacote AppX instalado." : "Pacote não encontrado."));
                continue;
            }

            estados.Add(definicao.Id switch
            {
                "OneDrive" => new WindowsAppState(definicao.Id, OneDriveInstalado(), OneDriveInstalado() ? "OneDrive instalado." : "OneDrive não encontrado."),
                WindowsSuggestionsId => new WindowsAppState(definicao.Id, SugestoesLigadas(), SugestoesLigadas() ? "Sugestões ligadas." : "Sugestões desligadas."),
                _ => new WindowsAppState(definicao.Id, false, "Alvo não suportado nesta versão.")
            });
        }

        return estados;
    }

    private static async Task<IReadOnlyList<string>> ListarPacotesAsync(CancellationToken cancellationToken)
    {
        var resultado = await ProcessRunner.RunPowerShellAsync(
            "Get-AppxPackage | Select-Object -ExpandProperty Name",
            elevated: false,
            timeoutMs: 60000,
            cancellationToken).ConfigureAwait(false);

        if (!resultado.Success)
            throw new InvalidOperationException($"Não foi possível consultar os pacotes AppX: {resultado.FriendlyMessage}");

        return string.IsNullOrWhiteSpace(resultado.Output)
            ? Array.Empty<string>()
            : resultado.Output
                .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .ToList();
    }

    private static bool OneDriveInstalado()
    {
        var path = RegistryService.ReadString(Registry.CurrentUser, @"Software\Microsoft\OneDrive", "CurrentVersionPath")?.Trim().Trim('"');
        if (!string.IsNullOrWhiteSpace(path))
        {
            if (File.Exists(path)) return true;
            if (Directory.Exists(path) && File.Exists(Path.Combine(path, "OneDrive.exe"))) return true;
        }

        var candidates = new[]
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "OneDrive", "OneDrive.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Microsoft OneDrive", "OneDrive.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Microsoft OneDrive", "OneDrive.exe")
        };
        return candidates.Any(File.Exists);
    }

    /// <summary>Remove o alvo informado. Falhas devolvem a mensagem exata do sistema.</summary>
    public async Task<WindowsAppActionResult> RemoveAsync(string id, CancellationToken cancellationToken = default)
    {
        var definicao = Definitions.FirstOrDefault(d => d.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
        if (definicao is null) return new WindowsAppActionResult(false, $"Alvo desconhecido: {id}.");

        return definicao.Id switch
        {
            "OneDrive" => await RemoverOneDriveAsync(cancellationToken).ConfigureAwait(false),
            WindowsSuggestionsId => DesativarSugestoes(),
            _ => await RemoverAppxAsync(definicao, cancellationToken).ConfigureAwait(false)
        };
    }

    private static async Task<WindowsAppActionResult> RemoverAppxAsync(WindowsAppDefinition definicao, CancellationToken cancellationToken)
    {
        // Remove para o usuário atual e também o pacote provisionado, depois confirma a ausência.
        // Não usar SilentlyContinue aqui: isso permitia retornar sucesso mesmo quando a remoção falhava.
        var pattern = definicao.PackagePattern.Replace("'", "''", StringComparison.Ordinal);
        var script = $$"""
            $ErrorActionPreference = 'Stop'
            $pattern = '{{pattern}}'
            $userPackages = @(Get-AppxPackage -Name $pattern -ErrorAction SilentlyContinue)
            $provisionedPackages = @(Get-AppxProvisionedPackage -Online | Where-Object { $_.DisplayName -like $pattern })
            if ($userPackages.Count -eq 0 -and $provisionedPackages.Count -eq 0) {
                throw "Nenhum pacote correspondente foi encontrado para remoção."
            }
            foreach ($package in $userPackages) {
                Remove-AppxPackage -Package $package.PackageFullName -ErrorAction Stop
            }
            foreach ($package in $provisionedPackages) {
                Remove-AppxProvisionedPackage -Online -PackageName $package.PackageName -ErrorAction Stop | Out-Null
            }
            $remainingUser = @(Get-AppxPackage -Name $pattern -ErrorAction SilentlyContinue)
            $remainingProvisioned = @(Get-AppxProvisionedPackage -Online | Where-Object { $_.DisplayName -like $pattern })
            if ($remainingUser.Count -gt 0 -or $remainingProvisioned.Count -gt 0) {
                throw "Um ou mais pacotes correspondentes continuam instalados ou provisionados."
            }
            Write-Output "DLROW_REMOVAL_VERIFIED"
            """;

        var resultado = await ProcessRunner.RunPowerShellAsync(script, elevated: true, timeoutMs: 120000, cancellationToken).ConfigureAwait(false);

        if (!resultado.Started)
        {
            return new WindowsAppActionResult(false, $"{definicao.DisplayName}: não foi possível iniciar o PowerShell. {resultado.Failure}");
        }
        if (resultado.TimedOut)
        {
            return new WindowsAppActionResult(false, $"{definicao.DisplayName}: a remoção excedeu o tempo limite.");
        }
        if (resultado.ExitCode != 0)
        {
            var detalhe = string.IsNullOrWhiteSpace(resultado.Error) ? resultado.Output : resultado.Error;
            return new WindowsAppActionResult(false, $"{definicao.DisplayName}: {detalhe.Trim()}");
        }
        return new WindowsAppActionResult(true, $"{definicao.DisplayName} removido.");
    }

    private static async Task<WindowsAppActionResult> RemoverOneDriveAsync(CancellationToken cancellationToken)
    {
        var setup = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "OneDriveSetup.exe");
        if (!File.Exists(setup))
        {
            setup = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.SystemX86), "OneDriveSetup.exe");
        }
        if (!File.Exists(setup))
        {
            return new WindowsAppActionResult(false, "OneDrive: instalador de desinstalação não encontrado no Windows.");
        }

        await ProcessRunner.RunCommandAsync("taskkill.exe", "/f /im OneDrive.exe", elevated: true, timeoutMs: 15000, cancellationToken: cancellationToken).ConfigureAwait(false);
        var resultado = await ProcessRunner.RunCommandAsync(setup, "/uninstall", elevated: true, timeoutMs: 120000, cancellationToken: cancellationToken).ConfigureAwait(false);

        if (!resultado.Started || resultado.TimedOut || resultado.ExitCode is not (0 or 3010))
            return new WindowsAppActionResult(false, $"OneDrive: falha na desinstalação (código {resultado.ExitCode}). {resultado.FriendlyMessage}".Trim());

        var stillInstalled = OneDriveInstalado();
        return stillInstalled
            ? new WindowsAppActionResult(false, "O instalador terminou, mas o OneDrive ainda aparece instalado; a remoção não será declarada como concluída.")
            : new WindowsAppActionResult(true, "OneDrive desinstalado e ausência verificada.");
    }

    /// <summary>Ligadas enquanto algum dos dois valores não estiver gravado como 0; ausente é o padrão do Windows, ligado.</summary>
    private static bool SugestoesLigadas() =>
        SuggestionValues.Any(value => RegistryService.ReadDword(Registry.CurrentUser, ContentDeliveryPath, value) != 0);

    private static WindowsAppActionResult DesativarSugestoes()
    {
        foreach (var value in SuggestionValues)
        {
            var gravacao = RegistryService.SetDword(Registry.CurrentUser, ContentDeliveryPath, value, 0);
            if (!gravacao.Success) return new WindowsAppActionResult(false, $"Sugestões do Windows: {gravacao.Message}");
        }

        return SugestoesLigadas()
            ? new WindowsAppActionResult(false, "Sugestões do Windows: a gravação terminou, mas o Windows não confirmou o novo estado.")
            : new WindowsAppActionResult(true, "Sugestões do Windows desligadas para o usuário atual.");
    }
}
