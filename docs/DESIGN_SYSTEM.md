# Aetheris — Sistema Visual

Os valores moram em `app/App.xaml`. Este documento diz o que eles são e as regras de uso; quando os dois discordarem, vale o `App.xaml` e este arquivo é corrigido.

## Direção
Um campo de grafite quase neutro, uma única luz de destaque e três cores de estado na mesma luminosidade. As superfícies se separam por tom, não por contorno. Não há cartões: as seções são feitas de tipografia, espaço e um fio entre as linhas. Tema único, sem alternância.

## Cores
| Papel | Chave | Valor |
| --- | --- | --- |
| Fundo da janela | `ThemeWindowBg` | `#0C0D10` |
| Superfície (barras de ação) | `ThemeSurface` | `#14151A` |
| Superfície alternativa (trilhos e seletores) | `ThemeSurfaceAlt` | `#1B1D24` |
| Linha sob o ponteiro | `ThemeRowHover` | `#22242C` |
| Item escolhido | `ThemeSelected` | `#282A33` |
| Menus, dicas, lista da busca e caixas de diálogo | `ThemeOverlay` | `#181A20` |
| Fio entre linhas | `ThemeHairline` | branco a 8% |
| Texto principal | `ThemeTextStrong` | `#EEEFF3` |
| Texto de apoio | `ThemeTextMid` | `#A9ACB8` |
| Texto discreto | `ThemeTextMuted` | `#7D808D` |
| Destaque | `ThemeAccent` | `#AEB9FF` |
| Texto sobre o destaque | `ThemeOnAccent` | `#0C0D10` |
| Sucesso | `SuccessBrush` | `#79D9AD` |
| Atenção | `WarningBrush` | `#E8C177` |
| Perigo | `DangerBrush` | `#F2828A` |

- O destaque marca o que está ativo e a ação principal da tela. Não é decoração.
- Cor de estado sempre acompanha uma palavra ("Ativado", "Atenção"); nunca é a única indicação.
- Borda só onde é estrutura: campos de texto, o contorno da janela e o anel de foco.

## Tipografia
Geist, incluída em `app/Assets/Fonts` sob a licença OFL, com Segoe UI como reserva. Texto de console em Cascadia Mono.

| Tamanho | Uso | Estilo |
| --- | --- | --- |
| 44 | Leitura grande da tela inicial | `Readout` |
| 28 | Título de um detalhe aberto, frase da tela inicial | `DetailTitle` |
| 22 | Título da tela | `PageTitle` |
| 16 | Título de seção | `SectionTitle` |
| 13,5 | Título de linha, valor, frase de abertura | `RowTitle`, `FieldValue`, `PageLead` |
| 12,5 | Detalhe de linha, rótulo, botão | `RowDetail`, `FieldLabel`, `SectionLead` |
| 11,5 | Palavra de estado, rótulo pequeno | `RowState`, `SmallLabel` |

Nenhum texto da interface usa tamanho fora desta escala; o texto de console (`MonoText`) usa 12. Peso médio só em títulos e na ação principal; peso leve só em 28 e 44.

## Texto da interface
- Português, em caixa normal. Sem caixa alta em rótulos.
- Palavra ou expressão de estado sem ponto final ("Ativado", "Aplicando ajuste"); frase completa com ponto.
- Sem ponto mediano e sem travessão como separador.
- O título de um ajuste diz o que acontece ao ligar o interruptor; o detalhe, o que muda para quem usa o PC.
- Um botão diz o que faz ("Criar ponto de restauração"), e a confirmação repete esse verbo.
- O resultado de uma ação traz o nome do ajuste e o estado que o Windows confirmou. Nomes de chaves do Registro ficam no log.
- N/D ou "Estado não lido" quando o dado não pôde ser medido; nunca um número inventado.

## Componentes
- **Linha** (`ListRow`): título, uma frase, a palavra de estado lida do Windows e o controle à direita. É a unidade de todas as telas.
- **Botões:** `PrimaryButton` (um por tela ou barra, na cor de destaque), `SecondaryButton`, `QuietButton`.
- **Interruptor** (`ToggleSwitch`): aplica na hora, exceto onde a tela diz que espera o botão de aplicar.
- **Abas** (`TabButton`, `TabButtonActive`) e **escolha segmentada** (`SegmentTrack`, `SegmentRadio`).
- **Barra de ação** (`ActionBar`): reúne a contagem e a ação de uma lista; é a única superfície preenchida dentro de uma tela.
- **Aviso** (`Notice`, `NoticeText`): só para o que pede atenção antes de agir.
- **Rolagem** (`PageScroll`) e **listas longas** (`VirtualList`), sempre virtualizadas.
- Raios: 12 na janela e nas caixas de diálogo; 10 em barras, trilhos e menus; 8 em botões, campos, avisos e no realce de uma linha; 6 nos itens de menu e de lista e nas dicas.

## Retorno das ações
- Todo resultado vai para a linha de estado do rodapé (`Notify` e `SetStatus` em `MainWindow.Feedback.cs`), com um ponto verde ou âmbar.
- O aviso flutuante fica para falhas e para tarefas longas que terminam com a pessoa em outra tela.
- Uma tarefa longa mostra o andamento na própria linha. Porcentagem só quando a ferramenta informa uma.
- Uma caixa de confirmação escurece a janela atrás dela e nomeia a ação no botão.
- Uma linha mostra "Verificando" até a primeira leitura e depois o estado lido. "Pendente" marca uma alteração que um perfil escolheu e ainda não foi aplicada. Um ajuste que não existe neste Windows não aparece.

## Regras de produto
- Não manter um controle que não faz nada.
- Não afirmar o que o código não faz.
- Um lugar por função: cada ajuste tem uma tela dona. Outra tela que o use chama o mesmo controlador, e o resultado aparece e se desfaz na tela dona.
- O estado mostrado é sempre o que foi lido do Windows depois da ação, não o que foi pedido.

## Movimento
- Troca de tela: a tela nova aparece em 180 ms e sobe 6 px em 220 ms. Troca de aba, véu das caixas de diálogo e lista da busca seguem a mesma curva de saída suave.
- O resultado de uma ação chega com um aceno de 260 ms na linha de estado.
- Controles respondem na hora: a lavagem de cor sob o ponteiro entra em 120 ms e sai em 180 ms, o botão cede 2% em 80 ms ao ser pressionado e volta em 140 ms, o polegar do interruptor desliza em 160 ms.
- Com as animações desativadas no Windows (`SystemParameters.ClientAreaAnimation`), as trocas de tela e de aba, o véu, a lista da busca e o aceno acontecem sem movimento. As respostas curtas dos controles continuam.
- Sem sombras pesadas, sem gradientes decorativos, sem efeito que mova o texto vizinho. Preferir `RenderTransform` para o que não precisa mudar o layout.

## Performance
- Sem animação contínua de fundo. Parada, a janela só redesenha o que muda, como as leituras de uso a cada segundo. A luz do alto só se move quando a carga do processador muda uns 7 pontos, e chega ao brilho novo em 800 ms, antes da leitura seguinte. Uma barra de progresso escondida não pulsa.
- Minimizada, a janela não lê o uso do computador; ao voltar, lê na hora.
- Virtualizar listas grandes.
- Evitar mudanças repetidas de propriedades que invalidem o layout.
- Leituras e alterações do Windows acontecem fora da thread da interface.

## Acessibilidade
- Todo controle acionável tem nome para leitores de tela; um ícone sozinho tem nome e dica.
- O foco do teclado usa um anel único na cor de destaque (`FocusRing`; `RowFocusRing` dentro de listas) e segue a ordem da tela.
- Um controle que se desliga enquanto trabalha perde o foco para a janela, porque o WPF não deixa o foco num controle desligado. Quando ele volta a ficar disponível, o foco volta para ele se a pessoa está no teclado e não foi para outro lugar (`MainWindow.Focus.cs`).
- Uma mudança de texto longe do controle que a causou é anunciada: além de `AutomationProperties.LiveSetting`, o código dispara `LiveRegionChanged` no elemento.
- Um `TextBlock` dentro de um `ControlTemplate` não aparece para a automação de interface; o nome vai no controle.
- Uma chave de recurso que falta só quebra ao abrir a tela: conferir as chaves antes de enviar.
