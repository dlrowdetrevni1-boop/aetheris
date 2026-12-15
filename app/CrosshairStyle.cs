namespace DlrowOptimizer;

public sealed record CrosshairStyleDefinition(string Id, string Name, string Description, string AssetPath, string StrokeHex);

public static class CrosshairCatalog
{
    public static IReadOnlyList<CrosshairStyleDefinition> All { get; } = new CrosshairStyleDefinition[]
    {
        new("cyan-plus", "Ciano · plus", "Traço ciano simples para alto contraste.", "pack://application:,,,/Assets/crosshair-cyan-plus.png", "#00D5D5"),
        new("white-fine", "Branca · fina", "Mira branca compacta para cenários escuros.", "pack://application:,,,/Assets/crosshair-white-fine.png", "#FFFFFF"),
        new("black-dot", "Preta · precisa", "Traço preto discreto para fundos claros.", "pack://application:,,,/Assets/crosshair-black-dot.png", "#111111"),
        new("white-dot", "Branca · ponto", "Ponto central com braços curtos.", "pack://application:,,,/Assets/crosshair-white-dot.png", "#FFFFFF"),
        new("white-center", "Branca · central", "Variação com marca central para referência rápida.", "pack://application:,,,/Assets/crosshair-white-center.png", "#FFFFFF")
    };
}
