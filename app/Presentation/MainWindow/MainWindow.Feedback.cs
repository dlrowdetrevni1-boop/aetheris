using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Media.Animation;

namespace DlrowOptimizer;

/// <summary>
/// Onde o Aetheris responde a uma ação. O resultado aparece em um lugar só, a linha de estado
/// do rodapé, que vale em qualquer tela. O aviso flutuante fica para o que não pode passar
/// despercebido: uma falha, ou uma tarefa demorada que termina com a pessoa em outra tela.
/// </summary>
public partial class MainWindow
{
    private enum StatusTone
    {
        /// <summary>Algo em andamento, ou uma informação sem resultado a marcar.</summary>
        Neutral,
        Done,
        Failed
    }

    /// <summary>Escreve na linha de estado o que está em andamento. Texto vazio limpa a linha.</summary>
    private void SetStatus(string status) => ShowStatus(status, StatusTone.Neutral);

    /// <summary>
    /// Resultado de uma ação. Vai para a linha de estado; a falha também vira aviso flutuante.
    /// </summary>
    /// <param name="failed">A ação não fez o que foi pedido.</param>
    /// <param name="floating">Mostra o aviso flutuante mesmo no sucesso.</param>
    private void Notify(string message, bool failed = false, bool floating = false)
    {
        ShowStatus(message, failed ? StatusTone.Failed : StatusTone.Done);
        if (failed || floating) _toastManager.Show(message, failed);
    }

    private void ShowStatus(string status, StatusTone tone)
    {
        var text = status.Trim();
        var marked = tone != StatusTone.Neutral && text.Length > 0;

        StatusText.Text = text;
        // A linha corta o texto que não cabe; a dica devolve a frase inteira.
        StatusText.ToolTip = text.Length > 0 ? text : null;
        StatusText.Foreground = marked ? ThemeBrush("ThemeTextMid", "#A9ACB8") : ThemeBrush("ThemeTextMuted", "#7D808D");
        StatusMark.Visibility = marked ? Visibility.Visible : Visibility.Collapsed;
        if (marked)
            StatusMark.Fill = tone == StatusTone.Failed ? ThemeBrush("WarningBrush", "#E8C177") : ThemeBrush("SuccessBrush", "#79D9AD");

        // Um resultado chega com um aceno curto; o que está em andamento só troca o texto.
        if (marked && SystemParameters.ClientAreaAnimation)
        {
            StatusLine.BeginAnimation(OpacityProperty, new DoubleAnimation(0.25, 1, TimeSpan.FromMilliseconds(260))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            });
        }

        // Um leitor de tela só anuncia uma região viva quando o programa avisa que ela mudou.
        if (text.Length > 0)
            UIElementAutomationPeer.FromElement(StatusText)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }
}
