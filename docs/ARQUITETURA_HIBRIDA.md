# Arquitetura híbrida — Dlrow Optimizer

## Decisão arquitetural

- Interface e fluxo de produto: C# + WPF (.NET 8).
- Operações nativas selecionadas: C++20 em DLL x64, exportando uma ABI C estável.
- Comunicação: P/Invoke com tipos blittable/estruturas explícitas, retorno de erro estruturado e strings UTF-16.
- Não criar driver de kernel. O núcleo opera em user mode usando APIs documentadas do Windows sempre que possível.
- Não usar C++ por micro-otimizações sem medição: a fronteira nativa existe para acesso à API, isolamento de responsabilidades e controle de recursos, não para prometer FPS ou latência menor.

## Fonte nativa canônica

`native-core/` é a implementação escolhida. Ela define `dlrow-core.dll` e exporta ABI 1.0. A ponte C# correspondente está em `app/Infrastructure/NativeCoreBridge.cs`.

A implementação antiga `native/` foi movida para `archives/legacy-and-obsolete/native-legacy-20261022/`. Ela não faz parte do build canônico. O núcleo antigo contém valores de telemetria calculados por fórmulas e operações de alto risco (prioridade REALTIME, alterações de BCD/SMT, MSI de dispositivos, comandos de clocks de GPU). Não integrar essas rotinas no produto nem apresentar seus valores como medições reais. O backup foi preservado para recuperação e consulta histórica.

## Pipeline de build

Use `scripts/build-all.ps1` em um Developer PowerShell do Visual Studio 2022 com Desktop development with C++, Windows SDK, CMake e .NET 8 SDK. O script:
1. valida versões mínimas de ferramentas e configura `native-core` em x64;
2. compila o C++ e copia `dlrow-core.dll` para `app/native`;
3. restaura dependências para `win-x64` e compila o WPF;
4. publica primeiro numa pasta temporária e valida EXE/DLL antes de trocar `dist`, preservando a distribuição anterior se algo falhar.

O pipeline executa dois níveis de smoke test: `scripts/test-native-core.ps1` valida ABI 1.0 e exports nativos; `tests/NativeCoreSmoke/` valida também a ponte P/Invoke real do C# para timer, plano de energia e serviço EventLog. São consultas somente de leitura e não alteram serviços, timer ou plano de energia.

A máquina de desenvolvimento tem Visual Studio 2022 Build Tools, MSVC, Windows SDK e CMake funcionais. O core C++ x64 foi recompilado de uma pasta de build limpa; os testes nativos e gerenciados de ABI/PInvoke passaram; o WPF compilou sem avisos nem erros; e os testes de transação/rollback passaram (28/28). A execução completa do pipeline `build-all.ps1` e a validação atual do pacote publicado ainda precisam ser concluídas. Ainda faltam testes funcionais de todas as telas/operações e instalação limpa antes da aprovação comercial.

## Limites de segurança e confiabilidade

- Não informar sucesso com base apenas no retorno da chamada: consultar o estado posterior quando houver API de consulta.
- Preservar estado anterior antes de alterações e oferecer rollback.
- Não parar/desativar serviços críticos sem allowlist explícita, explicação, confirmação e recuperação.
- Não executar prioridade REALTIME como padrão; pode degradar responsividade do sistema.
- Não alterar BCD, MSI de PCI, C-States ou SMT sem compatibilidade específica, plano de reversão e teste em VM/máquina de laboratório.
- A resolução de timer é uma solicitação global compartilhada: liberar exatamente o que foi solicitado e sempre consultar o valor atual. Não prometer redução de input lag.
- A sessão ETW pode exigir privilégios e conflito com outra sessão de kernel logger. Não exibir latência DPC/ISR como métrica real até implementar um consumidor ETW que calcule duração e percentis a partir dos eventos.
- DLL x64 e aplicativo x64 precisam corresponder. Falha ou ausência do core deve produzir diagnóstico explícito; não deve declarar uma operação aplicada se nenhum fallback realmente a executou.

## Fases de implementação

### Fase 1 — infraestrutura (iniciada)
- [x] Escolher um core nativo canônico.
- [x] Criar pipeline de build x64.
- [x] Configurar cópia condicional da DLL para build/publish.
- [x] Roteamento de timer, consulta/alteração do plano de energia e tipo de inicialização de serviços para o core quando a ABI nativa está disponível, mantendo fallback Win32 real.
- [x] Remover o retorno de sucesso falso do timer; agora o resultado vem de NTSTATUS/consulta real.
- [x] Instalar/verificar toolchain C++ e compilar a DLL de build limpo.
- [ ] Testar ABI e presença da DLL em publish limpo.

### Fase 2 — integração controlada
- [x] Adicionar roteamento inicial para timer, plano de energia e tipo de inicialização de serviços; a implementação C# continua como fallback quando o core não está instalado.
- [x] Usar resultados estruturados e códigos de erro do core.
- [ ] Adicionar teste automatizado de ABI/versionamento e health check do core.
- [ ] Verificar o estado posterior de cada alteração antes de declarar sucesso.
- [ ] Validar em execução real que a DLL x64 carrega e que ausência/falha do core é reportada corretamente.

### Fase 3 — qualidade de produto
- [ ] Testes unitários para resultados/validação de parâmetros.
- [ ] Testes de integração em VM com permissões padrão e elevadas.
- [ ] Logs com códigos Win32/NTSTATUS, sem segredos.
- [ ] Testes de rollback, atualização, instalação limpa e desinstalação.
- [ ] Revisão independente de cada tweak e documentação do risco.

## Status

Infraestrutura inicial preparada. **Não declarar a arquitetura híbrida concluída nem publicar a DLL nativa até que o toolchain, a compilação e os testes de integração sejam executados.**

