namespace DlrowOptimizer.Tweaks;

/// <summary>Contrato para um ajuste de sistema isolado e reversível.</summary>
public interface ITweak
{
    /// <summary>Identificador estável exibido em logs e persistência.</summary>
    string Id { get; }
    /// <summary>Nome legível do ajuste.</summary>
    string DisplayName { get; }
    /// <summary>Indica se o ajuste está aplicado no sistema.</summary>
    Task<bool> IsAppliedAsync(CancellationToken cancellationToken = default);
    /// <summary>Aplica o ajuste sem bloquear a thread de interface.</summary>
    Task<TweakResult> ApplyAsync(CancellationToken cancellationToken = default);
    /// <summary>Restaura o comportamento padrão quando suportado.</summary>
    Task<TweakResult> RevertAsync(CancellationToken cancellationToken = default);
}

/// <summary>Resultado padronizado de uma operação de tweak.</summary>
public sealed record TweakResult(bool Success, string Message, bool RequiresRestart = false, string? Detail = null);
