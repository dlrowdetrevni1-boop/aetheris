using System.Windows;
using System.Windows.Media.Animation;

namespace DlrowOptimizer;

/// <summary>Janela que escurece o próprio conteúdo enquanto uma caixa de diálogo dela está aberta.</summary>
public interface IModalHost
{
    /// <summary>Escurece a janela. Descartar o retorno devolve a luz.</summary>
    IDisposable DimForDialog();
}

/// <summary>
/// O véu atrás das caixas de diálogo: com a janela escurecida, a pergunta é a única coisa
/// acesa e o botão principal da tela não disputa com o da caixa.
/// </summary>
public partial class MainWindow : IModalHost
{
    private int _openDialogs;

    public IDisposable DimForDialog()
    {
        if (_openDialogs++ == 0) FadeModalScrim(visible: true);
        return new DialogDim(this);
    }

    private void FadeModalScrim(bool visible)
    {
        var target = visible ? 1.0 : 0.0;
        if (visible) ModalScrim.Visibility = Visibility.Visible;

        if (!SystemParameters.ClientAreaAnimation)
        {
            ModalScrim.BeginAnimation(OpacityProperty, null);
            ModalScrim.Opacity = target;
            if (!visible) ModalScrim.Visibility = Visibility.Collapsed;
            return;
        }

        var fade = new DoubleAnimation(target, TimeSpan.FromMilliseconds(visible ? 140 : 180))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        // Outra caixa pode ter aberto antes de a saída terminar; nesse caso o véu fica.
        if (!visible) fade.Completed += (_, _) => { if (_openDialogs == 0) ModalScrim.Visibility = Visibility.Collapsed; };
        ModalScrim.BeginAnimation(OpacityProperty, fade);
    }

    private sealed class DialogDim(MainWindow window) : IDisposable
    {
        private bool _disposed;

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            if (--window._openDialogs == 0) window.FadeModalScrim(visible: false);
        }
    }
}
