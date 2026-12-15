# Estrutura e manutenção do Aetheris

## Mapa da arquitetura ativa

- `app/`: aplicação desktop WPF em C#/.NET 8.
  - `Presentation/`: telas, view models e apresentação.
  - `Infrastructure/`: integração com o núcleo nativo e recursos de infraestrutura.
  - `Services/`: operações de sistema e coordenação de casos de uso.
  - `Themes/`: estilos e recursos visuais.
  - `Tweaks/`: definições e execução das opções de otimização.
  - `Assets/`: apenas recursos visuais usados pela aplicação.
  - `native/`: staging da DLL gerada pelo build; não é a fonte C++ canônica.
- `native-core/`: fonte C++20 canônica, ABI C e implementação nativa.
- `tests/`: smoke tests, testes de integração e automação de interface.
- `scripts/`: build híbrido, testes e assinatura de release.
- `docs/`: decisões arquiteturais, auditorias e procedimentos.
- `installer/`: arquivos do instalador.
- `archives/`: versões históricas, backups e logs de manutenção; nada aqui faz parte do build ativo.
- `dist/`: distribuição atual. O build híbrido entrega o executável e a DLL necessária lado a lado.

## Fluxo recomendado de build

Abra o Developer PowerShell do Visual Studio 2022 com as ferramentas C++ instaladas e execute:

```powershell
.\scripts\build-all.ps1 -Configuration Release -Runtime win-x64
```

O script é o caminho canônico para compilar e validar a aplicação híbrida. Não substitua esse fluxo por uma compilação apenas de C# quando precisar validar o produto completo.

Para uma verificação rápida da interface:

```powershell
dotnet build .\app\Aetheris.csproj -c Release
```

Esse segundo comando não valida, sozinho, a DLL C++ nem a publicação híbrida.

## Regras de organização

1. Não colocar arquivos de backup dentro de `app/`, `native-core/src/` ou outras pastas de código ativo.
2. Guardar snapshots e versões antigas em `archives/`, preservando seus nomes e conteúdo.
3. Não excluir `bin/` ou `obj/` durante uma limpeza comum; eles podem acelerar builds e conter estado local necessário para diagnóstico.
4. Não excluir `app/native/dlrow-core.dll` manualmente durante o build: ela é staging gerado pelo pipeline. O build completo deve recriá-la.
5. Não tratar `native/` nem `app/Services/DlrowNativeBridge.cs` como a implementação C++ canônica. A fonte escolhida é `native-core/`; o legado exige auditoria de dependências antes de remoção.
6. Renomear tipos, arquivos, namespaces ou assemblies somente em mudanças coordenadas, atualizando referências XAML, testes, scripts e metadados no mesmo conjunto.
7. Não declarar otimização aplicada sem verificar o estado posterior. Falha de DLL, API ou privilégio deve ser apresentada como falha, nunca como sucesso.
8. A distribuição atual deve conter apenas os artefatos necessários para executar o aplicativo. Backups e instaladores antigos ficam em `archives/`, não em `dist/`.

## Limpeza realizada em 17/10/2026

- Os 16 arquivos `*.bak` que estavam diretamente em `app/` foram movidos para `archives/maintenance-20261017/app-backups/`.
- Dez diretórios históricos de backup foram movidos para `archives/historical-backups/`; nenhum snapshot foi apagado.
- Sete imagens de marca sem referência textual e o ícone legado `logo.ico` foram arquivados. A pasta ativa de assets caiu para aproximadamente 0,55 MB.
- `crosshair-white-fine.png` era um arquivo de zero bytes apesar de estar referenciado pela interface. O arquivo original vazio foi preservado no arquivo histórico e o recurso ativo foi recriado como PNG válido.
- `.gitignore` agora exclui o staging da DLL nativa, os arquivos `*.bak` e os arquivos históricos locais.

## Validação após a limpeza e refatoração

Build híbrido Release concluído em 18/10/2026 com código de saída 0 após a remoção do método `BuildPostInstallScript`, que não tinha referências, e do `using System.Text` que só era usado por ele.

- Compilação C++20 e WPF: concluídas sem erros ou avisos.
- Smoke tests nativos/gerenciados: 28 aprovados, 0 falhas.
- Automação de interface: 40 aprovados, 0 falhas, incluindo navegação, componentes e controles de entrada.
- EXE e DLL do pacote publicado: hashes SHA-256 verificados.
- Distribuição final: `dist/Aetheris.exe` (2.229.087 bytes) e `dist/dlrow-core.dll` (17.920 bytes).
- `MainWindow.xaml.cs` foi reduzido de 989 para 888 linhas ao remover 5.612 caracteres de código morto. O original está preservado em `archives/maintenance-20261018/pre-refactor/`.
- O alvo de limpeza de `build.bat` agora preserva `dist/`, evitando apagar a última versão válida ao limpar artefatos de build.
- `docs/BENCHMARK_PROTOCOL.md` estabelece como medir FPS, frametime, 1%/0,1% low, DPC/ISR e consumo sem inventar resultados.

Essa validação confirma compilação, carregamento, consultas nativas de leitura e fluxos cobertos pela automação. Não substitui testes manuais de todas as operações que alteram o Windows, benchmarks de desempenho reais nem a validação de instalação limpa antes de uma publicação comercial.
