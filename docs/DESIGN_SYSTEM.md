# Aetheris — Sistema Visual

## Direção
Interface desktop WPF monocromática premium: preto, branco, cinza e prata, com transparência discreta e contraste alto.

## Hierarquia
- Uma ação primária por bloco.
- Títulos curtos e específicos.
- Estado real do Windows sempre separado de recomendação.
- N/D quando o backend não consegue medir um dado; nunca inventar métricas.

## Componentes
- Cards planos com borda de 1px e raio moderado.
- Botões primários pretos; secundários neutros.
- Navegação lateral em modo compacto e expandido.
- Feedback de operações por painel de progresso + toast.
- Estados obrigatórios: carregando, disponível, indisponível, sucesso, falha e confirmação.

## Movimento
- Animações curtas, com propósito funcional.
- Evitar timers contínuos para animações de UI.
- Evitar efeitos de sombra pesados e gradientes decorativos.
- Preferir RenderTransform para movimento que não precisa alterar layout.

## Performance
- Virtualizar listas grandes.
- Evitar mudanças repetidas de propriedades que invalidem layout.
- Atualizações do Windows devem ocorrer fora do thread da UI.

## Acessibilidade
- Todo controle acionável deve ter nome/tooltip quando o ícone não for autoexplicativo.
- Foco de teclado deve permanecer previsível.
- Texto secundário não pode ser usado como única indicação de estado.