namespace DlrowOptimizer;

public enum GameOptionKind
{
    FileSetting,
    NativeSetting,
    Diagnostic
}

public enum GameFpsPreset
{
    BalancedFps,
    Competitive,
    Quality
}

public sealed record GameOptimizationOption(
    string Id,
    string Title,
    string Description,
    string Effect,
    GameOptionKind Kind,
    bool DefaultSelected = true)
{
    public bool IsSelected { get; set; } = DefaultSelected;
    public string KindLabel => Kind switch
    {
        GameOptionKind.FileSetting => "ARQUIVO",
        GameOptionKind.NativeSetting => "NATIVO",
        _ => "DIAGNÓSTICO"
    };
}

public static class GameOptimizationCatalog
{
    public static IReadOnlyList<GameOptimizationOption> For(string gameId) => gameId switch
    {
        "Valorant" => new GameOptimizationOption[]
        {
            new("valorant-vsync-off", "VSync desativado", "Evita sincronização vertical no perfil local do VALORANT.", "Pode reduzir latência, mas pode permitir tearing.", GameOptionKind.FileSetting),
            new("valorant-resolution-quality", "Qualidade de resolução equilibrada", "Mantém 90% de resolução interna no perfil equilibrado.", "Reduz carga de GPU com impacto visual moderado.", GameOptionKind.FileSetting),
            new("valorant-low-effects", "Sombras e efeitos reduzidos", "Reduz sombras e efeitos no arquivo GameUserSettings.ini.", "Prioriza consistência de frametime em partidas competitivas.", GameOptionKind.FileSetting),
            new("valorant-reflex", "NVIDIA Reflex", "Abre a orientação de baixa latência para ativação dentro do VALORANT.", "Disponível apenas em GPU/jogo compatíveis.", GameOptionKind.NativeSetting)
        },
        "CS2" => new GameOptimizationOption[]
        {
            new("cs2-fps-unlimited", "Limite de FPS do jogo", "Define fps_max como 0 no arquivo de convars detectado.", "Remove o limite imposto pela própria variável do jogo; o usuário deve controlar o limite conforme o monitor.", GameOptionKind.FileSetting),
            new("cs2-focus-sleep-off", "Sem pausa ao perder foco", "Define engine_no_focus_sleep como 0.", "Evita que o motor reduza a cadência quando a janela perde foco.", GameOptionKind.FileSetting),
            new("cs2-telemetry", "Telemetria do jogo", "Abre a orientação para o HUD Telemetry nativo do CS2.", "Permite medir frame time e latência dentro do jogo.", GameOptionKind.NativeSetting),
            new("cs2-reflex", "NVIDIA Reflex", "Abre a orientação de baixa latência para ativação dentro do CS2.", "Disponível apenas em GPU/jogo compatíveis.", GameOptionKind.NativeSetting)
        },
        "Fortnite" => new GameOptimizationOption[]
        {
            new("fortnite-vsync-off", "VSync desativado", "Desativa VSync no GameUserSettings.ini do Fortnite.", "Pode reduzir latência, mas pode permitir tearing.", GameOptionKind.FileSetting),
            new("fortnite-shadows-effects", "Sombras e efeitos reduzidos", "Usa valores baixos nas ScalabilityGroups do Fortnite.", "Reduz carga de GPU para priorizar FPS.", GameOptionKind.FileSetting),
            new("fortnite-frame-limit", "Limite de FPS do perfil", "Remove o limite textual de FPS do arquivo local.", "Deixa o limite para a configuração nativa do jogo/monitor.", GameOptionKind.FileSetting),
            new("fortnite-performance-mode", "Performance Mode nativo", "Abre a orientação oficial para Rendering Mode = Performance.", "O modo integrado reduz fidelidade gráfica para ajudar em baixa taxa de quadros.", GameOptionKind.NativeSetting)
        },
        "Apex" => new GameOptimizationOption[]
        {
            new("apex-video-settings", "Vídeo avançado do Apex", "Abre as configurações de vídeo recomendadas para Apex Legends.", "Permite ajustar opções de vídeo e limite de FPS dentro do jogo.", GameOptionKind.NativeSetting),
            new("apex-reflex", "NVIDIA Reflex", "Abre a orientação de baixa latência para ativação dentro do Apex.", "Recurso nativo para GPUs compatíveis.", GameOptionKind.NativeSetting),
            new("apex-fps-diagnostic", "Diagnóstico de FPS", "Abre a documentação de exibição e limite de FPS do Apex.", "Ajuda a comparar FPS e frametime no próprio jogo.", GameOptionKind.Diagnostic)
        },
        "Warzone" => new GameOptimizationOption[]
        {
            new("warzone-reflex", "NVIDIA Reflex", "Abre a orientação de baixa latência para ativação dentro do Warzone.", "Recurso nativo para GPUs compatíveis.", GameOptionKind.NativeSetting),
            new("warzone-network-diagnostic", "Diagnóstico de rede", "Abre a orientação oficial de latência, ping e largura de banda.", "Distingue problema de rede de problema de renderização.", GameOptionKind.Diagnostic),
            new("warzone-driver-check", "Verificação de driver", "Abre o suporte oficial para driver de vídeo e problemas gráficos.", "Evita aplicar tweaks de registro não documentados.", GameOptionKind.Diagnostic)
        },
        "LoL" => new GameOptimizationOption[]
        {
            new("lol-video-settings", "Configurações de vídeo do LoL", "Abre a orientação da Riot para ajustar qualidade gráfica e FPS.", "Reduz opções dentro do jogo quando a taxa de quadros estiver baixa.", GameOptionKind.NativeSetting),
            new("lol-client-clean-start", "Inicialização limpa", "Abre as orientações da Riot para diagnosticar FPS e processos auxiliares.", "Ajuda a separar problema do jogo de problema do sistema.", GameOptionKind.Diagnostic)
        },
        "Roblox" => new GameOptimizationOption[]
        {
            new("roblox-graphics-mode", "Graphics Mode nativo", "Abre a orientação para Automatic/Manual e o slider Graphics Quality.", "Permite priorizar desempenho dentro da experiência.", GameOptionKind.NativeSetting),
            new("roblox-performance-diagnostic", "Diagnóstico de qualidade", "Mantém o ajuste no painel nativo para evitar flags internas não documentadas.", "Preserva compatibilidade com atualizações do Roblox.", GameOptionKind.Diagnostic)
        },
        "FiveM" => new GameOptimizationOption[]
        {
            new("fivem-performance-f8", "Monitor de performance nativo", "Abre a orientação para usar F8 > Performance.", "Exibe FPS com recurso nativo do FiveM.", GameOptionKind.NativeSetting),
            new("fivem-balanced-vram", "VRAM equilibrada", "Orienta manter o uso de VRAM dentro da faixa recomendada pelo jogo.", "Evita sobrecarga de textura e stutter por memória de vídeo.", GameOptionKind.Diagnostic),
            new("fivem-cache-safety", "Diagnóstico de cache", "Abre a discussão oficial de suporte sobre cache do cliente.", "A limpeza só deve ocorrer após confirmação e backup.", GameOptionKind.Diagnostic)
        },
        "GTAV" => new GameOptimizationOption[]
        {
            new("gtav-frame-limit", "Limite de frame time", "Oferece o parâmetro oficial frameLimit no commandline.txt.", "Controla sincronizações verticais conforme a documentação da Rockstar.", GameOptionKind.FileSetting),
            new("gtav-grass-shadow", "Grama e sombras reduzidas", "Oferece grassQuality e shadowQuality no commandline.txt.", "Reduz as opções de maior impacto em cenas densas.", GameOptionKind.FileSetting),
            new("gtav-postfx-reflection", "Pós-processamento e reflexos", "Oferece postFX e reflectionQuality no commandline.txt.", "Reduz carga de GPU com perda visual controlada.", GameOptionKind.FileSetting),
            new("gtav-benchmark", "Benchmark oficial", "Executa a orientação de benchmark do GTA V.", "Permite comparar antes/depois sem prometer um ganho fixo.", GameOptionKind.Diagnostic)
        },
        _ => Array.Empty<GameOptimizationOption>()
    };
}
