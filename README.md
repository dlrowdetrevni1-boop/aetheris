# Aetheris - Guia de desenvolvimento

## Estado atual

O Aetheris e um aplicativo desktop WPF em C#/.NET 10, com nucleo nativo C++20 e ABI C chamada por P/Invoke. O projeto principal e pp/Aetheris.csproj; a solucao e Aetheris.sln.

Em 17/10/2026, o pipeline Release passou na compilacao C++20/WPF, nos smoke tests de leitura, nos testes de reversao em sandbox (28/28) e na automacao de interface (40/40). Isso nao substitui a validacao manual de cada operacao real de aplicar/desfazer nem a revisao final antes da publicacao.

O status dos recursos deve ser confirmado no código e em testes reais. Não trate comentários, nomes de tela, simulações ou valores estimados como prova de que uma otimização foi aplicada.

## Arquitetura

- **Interface:** WPF/C#, navegação, apresentação de resultados e confirmações.
- **Core nativo canônico:** `native-core/`, C++20, APIs Win32 documentadas sempre que possível, handles geridos por RAII e retorno estruturado de erros.
- **Ponte:** `app/Infrastructure/NativeCoreBridge.cs`, ABI 1.0, chamada via P/Invoke.
- **DLL distribuída:** `dlrow-core.dll`, x64, ao lado de `Aetheris.exe`. A falha de carregamento deve ser reportada como indisponibilidade, nunca como sucesso.
- **Código legado:** `native/` e `app/Services/DlrowNativeBridge.cs` não são a implementação canônica. Não os integrar sem uma revisão específica: o código legado contém telemetria sintética e rotinas de risco elevado.

Detalhes e decisões: `docs/ARQUITETURA_HIBRIDA.md`.

## Pré-requisitos do build híbrido

- Windows 10/11 x64.
- .NET 10 SDK.
- Visual Studio 2022 Build Tools com **Desktop development with C++**.
- Windows SDK.
- CMake 3.25 ou superior.
- Inno Setup 6 apenas para gerar o instalador.

## Build híbrido recomendado

Abra o **Developer PowerShell for Visual Studio 2022** na raiz do repositório e execute:

```powershell
.\scripts\build-all.ps1 -Configuration Release -Runtime win-x64
```

O script configura e compila o core C++, copia a DLL para `app/native`, executa smoke tests nativos e C#↔C++, compila o WPF e publica primeiro em staging. A DLL do próprio pacote publicado também é testada antes de substituir `dist`; a distribuição anterior é preservada se uma etapa falhar.

O resultado é publicado em `dist/`. Distribua o EXE e `dlrow-core.dll` juntos; teste em uma máquina limpa antes de enviar aos usuários.

### Compilação somente da interface (não é um build híbrido)

Se o C++ toolchain ainda não estiver instalado, a interface pode ser compilada para desenvolvimento:

```powershell
dotnet restore .\app\Aetheris.csproj
dotnet build .\app\Aetheris.csproj -c Release
```

Essa compilação não produz nem valida o core C++ e não comprova que as funções nativas estejam integradas.

## Regras de qualidade para cada otimização

1. Ler e guardar o estado anterior antes de modificar o Windows.
2. Validar parâmetros, privilégios e compatibilidade do sistema.
3. Aplicar a alteração por uma API suportada sempre que possível.
4. Consultar o estado posterior para confirmar o resultado real.
5. Retornar resultado e códigos de erro específicos; não converter falha em sucesso.
6. Oferecer rollback quando for possível e registrar o resultado sem dados sensíveis.
7. Evitar alterações de BCD, prioridade REALTIME, MSI de PCI, C-States e SMT como padrões. Só disponibilizá-las após análise de risco, compatibilidade e reversão.
8. Não apresentar estimativas como medições de latência DPC/ISR. A telemetria precisa de um consumidor ETW que calcule as métricas a partir dos eventos reais.

## Critérios mínimos para publicação

- Navegação e todas as páginas testadas manualmente.
- Cada operação verificada em ambiente controlado, incluindo falhas e rollback.
- Build x64 reproduzível e dependências incluídas.
- Teste de instalação limpa, atualização e desinstalação.
- Logs e mensagens de erro compreensíveis.
- Assinatura digital e verificação do instalador antes da distribuição.
- Nenhuma promessa de FPS, ping ou latência sem medição reproduzível.

**Status recomendado: desenvolvimento e validação; não aprovado para publicação comercial ainda.**
