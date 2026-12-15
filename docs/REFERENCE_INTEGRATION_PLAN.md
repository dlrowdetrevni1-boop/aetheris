# Aetheris — Plano de integração de design e funcionalidades

## Objetivo
Evoluir o Aetheris usando o pacote Framework / Synapse OS como referência de organização e cobertura de recursos, sem copiar seus defeitos, identidade visual ou scripts indiscriminadamente. O Aetheris continua sendo WPF/.NET 8 com núcleo C++ nativo, identidade monocromática clara e sem autenticação por chave.

## Padrões de produto que serão incorporados

### 1. Organização por tarefa
Cada página deve responder, nesta ordem:
1. Qual é o estado real do sistema?
2. O que o usuário pode fazer nesta página?
3. Qual é o impacto e o risco?
4. Como aplicar, verificar e reverter?
5. Onde consultar o resultado e o histórico?

Não misturar diagnóstico, recomendação e alteração aplicada no mesmo indicador.

### 2. Catálogo de ajustes
Agrupar recursos por objetivo e risco, não apenas por tecnologia:
- **Diagnóstico** — leitura somente, sem pedir elevação quando não necessária.
- **Desempenho** — ajustes reversíveis e específicos, com impacto explicado.
- **Jogos** — detecção de jogo/processo, perfil selecionado e estado do perfil.
- **Rede** — latência medida, perda de pacotes, DNS e estado TCP/IP.
- **Manutenção** — limpeza com prévia do escopo, contagem e tamanho estimado antes de apagar.
- **Segurança e privacidade** — opções explícitas, sem desativar proteções essenciais como preset genérico.
- **Relatórios** — resultado, erro, estado anterior/posterior e reversão disponível.

### 3. Padrão de operação confiável
Toda ação mutável deve passar pelo mesmo ciclo:
1. Validar entrada, compatibilidade e permissões.
2. Ler o estado anterior e salvar backup quando reversível.
3. Mostrar confirmação proporcional ao risco.
4. Executar fora da thread da UI, com timeout/cancelamento quando viável.
5. Reler o estado do Windows.
6. Marcar sucesso somente se a pós-condição foi confirmada.
7. Exibir erro acionável e oferecer rollback quando disponível.
8. Registrar resultado sem armazenar dados sensíveis desnecessários.

Um processo encerrado com código zero não é, por si só, prova suficiente de que a alteração foi aplicada.

## Padrões visuais incorporados ao sistema global
- Manter a paleta já aprovada: branco, carvão, cinza e prata; cores semânticas discretas somente para estados.
- Reutilizar recursos globais de App.xaml (ThemeSurface, ThemeSurfaceAlt, ThemeBorderSubtle, ThemeTextStrong, ThemeTextMid, ThemeTextMuted, ThemeAccent).
- Um cartão deve ter uma função clara; não aninhar cartões apenas para decoração.
- Uma ação primária por grupo; ações destrutivas ou de risco ficam visualmente secundárias até confirmação.
- Cartões: superfície branca, raio consistente de 14–16 px, borda sutil e sombra mínima.
- Campos e botões: alturas, raio, foco de teclado e estados hover/pressed/disabled consistentes.
- Métricas: unidade visível, origem do dado e estado de disponibilidade; nunca mostrar valores de exemplo como medições reais.
- Operações longas: painel de progresso com título, etapa atual, resultado e opção de cancelar quando suportada.
- Layouts com listas longas devem ser virtualizados; dados técnicos densos podem usar Cascadia Mono.
- Manter a sidebar aprovada e não alterar seu comportamento sem teste de navegação.

## O que NÃO copiar da fonte
A análise estática encontrou métodos que retornam sucesso sem executar ações, medições fixas de ping/jitter e contornos de autenticação que simulam licença. Não incorporar esses padrões. Scripts que alteram BCD/boot, serviços, AppX, Defender, Registro, rede ou telemetria exigem revisão individual e não devem ser executados em lote.

## Plano de implementação por prioridade
### P0 — Integridade e identidade
- Confirmar título Aetheris, assembly, metadados e nome do executável.
- Build Release sem erros/avisos.
- Abrir o executável publicado e confirmar título, handle da janela e estado responsivo.

### P1 — Auditoria funcional
- Inventariar botões, handlers, serviços e comandos de sistema.
- Marcar cada recurso como leitura, alteração reversível, alteração sem rollback ou indisponível.
- Remover falsos positivos de sucesso e dados simulados.
- Testar estados anterior/posterior e rollback individual.

### P2 — Sistema visual global
- Migrar estilos de páginas para recursos compartilhados em App.xaml.
- Padronizar cabeçalho, descrição, cartões, rótulos, campos, botões, switches, badges e feedback.
- Preservar a sidebar e nomes x:Name/handlers.
- Testar janela em tamanhos comuns, foco de teclado, conteúdo cortado e navegação.

### P3 — Integrações de recursos
- Melhorar biblioteca e perfis de jogos com detecção real e compatibilidade explícita.
- Consolidar diagnóstico de hardware e rede com medidas feitas na hora.
- Manutenção com prévia do que será removido e tamanho estimado; não apagar arquivos sem confirmação.
- Relatórios de operação e recuperação.

### P4 — Validação de publicação
- Build limpo, testes unitários/integração e automação de UI.
- Verificar aplicação publicada, não apenas executável de desenvolvimento.
- Testar falha de permissão, timeout, reinício, rollback e indisponibilidade de hardware.
- Só declarar pronto após evidência verificável.

## Critérios de aceite
- Nenhuma métrica falsa ou sucesso simulado.
- Nenhuma alteração de sistema sem explicação, validação e confirmação apropriada.
- Estado final verificado após cada mudança.
- Erros apresentados com mensagem útil.
- Interface consistente com a paleta aprovada e sem controles cortados.
- Build e testes registrados em log com data, comando e resultado.

## Registro de execução — 2026-10-21

### Aplicado nesta etapa
- Criado este plano de integração para registrar como a organização e os padrões de produto da referência serão adaptados ao Aetheris.
- Padronizado o diálogo de hardware de jogos para a paleta global clara: superfícies brancas/cinza, texto carvão, bordas sutis, sombra leve e ação primária carvão. Os acentos azul/rosa/laranja da versão anterior foram removidos do diálogo, mantendo verde discreto apenas no estado seguro.
- Padronizados os diálogos de confirmação de limpeza e pós-instalação para os recursos globais de superfície, texto, borda e ação, reduzindo sombras pesadas.
- Backups pré-alteração dos três XAML foram preservados em archives/design-integration-20261021.
- Build Release executado após as alterações: sucesso, 0 erros e 0 avisos.

### Ainda não validado
- A janela da compilação atual não foi confirmada como aberta. O manifesto exige elevação administrativa e a tentativa automatizada de abertura não forneceu evidência de janela visível; portanto, não marcar P0 como concluído.
- Não foi executado teste visual interativo dos três diálogos. O build confirma a compilação, não a qualidade visual em runtime.
- A auditoria de todas as ações de sistema e seus rollbacks continua pendente.

### Correções funcionais adicionais nesta etapa
- O botão de impulso de jogos não afirma mais que limpou caches de shader; o serviço existente só eleva a prioridade de processos detectados. Quando nenhum processo é alterado, o perfil não é marcado como 100% otimizado e a interface orienta a abrir o jogo/tentar novamente.
- A janela de hardware não marca o perfil como aplicado quando nenhum processo do jogo foi alterado. Agora distingue opções pendentes, alteração confirmada e perfil sem restrições de afinidade.
- As opções de afinidade de CPU passaram a ser identificadas como experimentais; as descrições deixam claro que o resultado depende da CPU e pode piorar o desempenho. Isso evita apresentar hipóteses de afinidade como ganho garantido.
- Build Release após as correções funcionais: sucesso, 0 erros e 0 avisos.
- Teste TransactionIntegration: 28 passaram, 0 falharam; o teste usou chaves isoladas de HKCU e arquivos temporários.
- Verificação estática de recursos XAML: os três diálogos usam apenas recursos compartilhados existentes; nenhuma referência ausente foi encontrada.

### Bloqueio restante
A abertura visual da compilação atual ainda não foi confirmada. O manifesto solicita privilégios de administrador e a tentativa remota não retornou uma janela verificável. Não foi contornado o UAC; o teste de interface precisa ser realizado em uma sessão interativa autorizada.
