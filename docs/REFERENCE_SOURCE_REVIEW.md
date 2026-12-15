# Revisão da fonte de referência — Framework / Synapse OS

## Objetivo
Usar `source.zip` como referência técnica para evoluir o Aetheris, sem copiar cegamente scripts, interface ou lógica de autenticação.

## Recursos de referência que merecem aproveitamento
- Perfis de otimização agrupados por nível, com explicação do impacto antes de aplicar.
- Diagnóstico de hardware e sistema operacional numa área única.
- Testes de rede com resultados medidos no momento da execução.
- Ferramentas de manutenção e limpeza com escopo explícito.
- Operações com estados claros, confirmação, log e caminho de reversão.
- Recursos de jogos com perfis específicos e detecção verificável do processo/jogo.

## Problemas identificados na referência
- `FrameworkPanel/app.go` contém métodos que retornam sucesso constante para ações como presets de GPU/CPU, otimizações agressivas, otimização de input lag e monitoramento de jogos, sem executar o trabalho anunciado.
- `TestNetworkLatency` devolve ping/jitter fixos e `MeasureDPCLatency` devolve valores fixos. Esses dados não são medições válidas.
- O launcher injeta respostas simuladas de autenticação/licença e altera o comportamento do frontend para contornar a tela de licença. Isso não deve ser incorporado ao Aetheris; a decisão vigente do Aetheris é não usar o sistema de keys/login.
- O conjunto de scripts contém alterações potencialmente disruptivas de Registro, serviços, BCD/boot, componentes AppX, telemetria e configurações de rede. Não importar nem executar em lote sem revisão individual, backup e rollback testado.
- Alguns comandos constroem scripts com valores concatenados diretamente; qualquer implementação equivalente deve validar entradas e evitar injeção de comandos.

## Critérios obrigatórios para incorporar qualquer recurso
1. Identificar a fonte real da informação ou da alteração.
2. Ler e registrar o estado anterior antes de modificar o Windows.
3. Validar parâmetros e permissões antes de executar.
4. Solicitar confirmação para ações com impacto relevante.
5. Executar fora da thread de interface e aplicar timeout/cancelamento quando possível.
6. Relê o estado após a ação e só declarar sucesso se o resultado for confirmado.
7. Tratar indisponibilidade separadamente de falha; nunca substituir uma falha por métrica inventada.
8. Implementar rollback individual quando tecnicamente possível e testar a reversão.
9. Preservar serviços críticos e não desativar segurança do Windows como preset genérico.
10. Registrar resultado e erro sem armazenar dados sensíveis desnecessários.

## Priorização sugerida
- P0 — Identidade Aetheris consistente em janela, executável, metadados e instalador; build e inicialização verificáveis.
- P1 — Auditoria de cada ação existente: estado anterior/posterior, sucesso real, falha, confirmação e rollback.
- P2 — Consolidar diagnóstico de hardware, perfil de jogo e testes reais de rede sem valores simulados.
- P3 — Adicionar somente recursos novos que tenham benefício demonstrável e teste automatizado.

## Limite desta revisão
Esta análise estática não executa scripts da referência nem comprova que suas otimizações melhoram FPS, latência ou estabilidade. Resultados de desempenho precisam de benchmark reproduzível no hardware-alvo.
