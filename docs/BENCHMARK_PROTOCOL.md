# Protocolo de benchmark — Aetheris

## Objetivo

Medir se uma configuração produz uma melhoria reproduzível no computador avaliado. O aplicativo não deve declarar ganhos universais de FPS, latência ou estabilidade com base apenas em alterações do Registro ou em testes de leitura do Windows.

## Regras de comparação

1. Registrar a configuração inicial e salvar um snapshot das opções alteradas.
2. Usar o mesmo computador, plano de energia, resolução, driver, versão do jogo, cena e configurações gráficas nos dois cenários.
3. Aquecer o sistema e o jogo antes da medição. Evitar downloads, atualizações e processos concorrentes durante a coleta.
4. Alternar cenários A/B e repetir cada cenário pelo menos cinco vezes. Comparar medianas e dispersão, não somente o melhor resultado.
5. Não aplicar mudanças que alterem segurança, integridade do sistema ou estabilidade apenas para perseguir um número.
6. Reverter as opções testadas e verificar o estado restaurado após cada conjunto de medições.
7. Se o resultado estiver dentro da variação normal entre execuções, registrar como inconclusivo, não como melhoria.

## Métricas mínimas

- FPS médio e distribuição de FPS.
- Frametime em milissegundos: mediana, percentil 95/99 e contagem de picos.
- 1% low e 0,1% low, indicando a ferramenta e o método usados.
- Uso e frequência de CPU/GPU, memória e temperatura quando disponíveis.
- Consumo de energia, quando houver um sensor confiável.
- Latência DPC/ISR somente quando medida por ferramenta especializada e com duração definida.
- Erros, travamentos, stutter percebido e regressões funcionais.

DPC/ISR não é uma medida direta de latência de rede ou de input lag. Não misturar essas grandezas num único indicador.

## Metadados obrigatórios

- ID do ensaio, data/hora e cenário A/B.
- CPU, GPU, RAM, armazenamento e versão do driver.
- Edição/build do Windows e versão do Aetheris.
- Jogo/aplicação, versão, cena, resolução e preset gráfico.
- Plano de energia e opções Aetheris alteradas.
- Ferramenta de captura, versão, duração e quantidade de repetições.
- Resultado bruto de cada repetição e notas sobre anomalias.

## Formato CSV sugerido

`run_id,scenario,iteration,game,scene,resolution,avg_fps,one_percent_low,point_one_percent_low,frametime_p50_ms,frametime_p95_ms,frametime_p99_ms,cpu_avg_pct,gpu_avg_pct,ram_used_mb,dpc_max_us,driver_version,windows_build,notes`

Use campo vazio quando uma métrica não estiver disponível; nunca preencher com zero para simular uma medição.

## Critério de conclusão

Um tweak só pode ser rotulado como melhoria comprovada para uma configuração específica quando a diferença for consistente entre repetições, superar o ruído de medição, não introduzir regressões relevantes e puder ser revertida. O resultado deve identificar o hardware e o cenário testados; não generalizar para todos os PCs.

## Estado atual

Este documento define o método de validação. Ele não representa resultados de benchmark já medidos e não deve ser apresentado como evidência de ganho de desempenho.
