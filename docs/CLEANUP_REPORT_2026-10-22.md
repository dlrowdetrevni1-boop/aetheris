# Relatório de limpeza e organização — 22/10/2026

## Objetivo
Reduzir a poluição da raiz sem apagar código, recursos de compilação necessários ou versões de recuperação.

## Movido para o arquivo histórico
- _legacy_duplicates/ → archives/historical-backups/legacy-duplicates-20261022/
- dist-backup-20261018-192913/ → archives/historical-backups/
- dist-backup-20261018-194039/ → archives/historical-backups/
- dist-backup-20261018-194423/ → archives/historical-backups/
- dist-backup-20261021-005133/ → archives/historical-backups/

Nenhum desses itens foi apagado; as cópias antigas foram preservadas.

## Mantido intencionalmente
- app/bin/, app/obj/ e tests/*/bin|obj: saída/cache de compilação; obj contém assets necessários para builds --no-restore.
- _publish_staging/: referenciado por scripts/build-all.ps1.
- dist/: pacote de distribuição atual, mantido até comparar artefatos e verificar o processo de publicação.
- installer/, native/, native-core/, scripts/, tests/, docs/, skills/, agent/, data/: componentes potencialmente ativos.
- Pastas de ferramentas de IA (.agents, .claude, .windsurf etc.): preservadas porque podem conter configurações de trabalho e instruções locais.

## Próximas verificações antes de excluir qualquer arquivo
1. Confirmar referências de todos os arquivos candidatos no .csproj, .sln, scripts, XAML, CMake e instaladores.
2. Identificar arquivos C# duplicados ou sem referências; conferir também reflexão, XAML e registro de serviços.
3. Comparar dist/ com o output Release atual e validar dependências nativas antes de substituir ou remover qualquer pacote.
4. Recompilar e executar testes após cada remoção real.

## Limitação
Esta etapa organizou arquivos históricos evidentes. Não declara o restante do projeto livre de arquivos não utilizados; isso requer análise de dependências e testes por etapa.

## Segunda etapa — auditoria de dependências

- A implementação C++ antiga da raiz (native/) foi movida para archives/legacy-and-obsolete/native-legacy-20261022/. A documentação já declarava native-core/ como o único core canônico, e scripts/build-all.ps1 compila native-core/.
- O diretório gerado native-core/build/ foi removido para que possa ser recriado pelo CMake; não contém código-fonte.
- A saída antiga do instalador 1.5.2 e quatro backups antigos de definições do instalador foram movidos para archives/legacy-and-obsolete/.
- Logs e captura de auditoria visual foram movidos da raiz para docs/audits/.
- Caches Debug de app/bin, app/obj e pastas de teste que existiam foram removidos. As saídas Release foram mantidas.
- A versão Release do WPF foi recompilada após a limpeza: 0 erros, 0 avisos.
- Testes TransactionIntegration após a limpeza: 28 aprovados, 0 falhas.
- O pipeline híbrido completo foi iniciado com scripts/build-all.ps1 -SkipPublish, mas não produziu saída verificável durante a janela de observação. Portanto, a reconstrução C++ limpa ainda não está confirmada nesta etapa.

## Itens deliberadamente mantidos

- app/native/dlrow-core.dll: DLL nativa colocada ao lado do app para execução local; o pipeline recria esse arquivo a partir de native-core.
- dist/ e installer/out-inno-1.5.3/: artefatos de distribuição mais recentes; não foram apagados sem comparar e validar um novo pacote.
- app/bin/Release, app/obj/Release, tests/*/bin/Release e tests/*/obj/Release: outputs de Release úteis para verificação e builds sem restore.
- Pastas ocultas de ferramentas/assistentes de desenvolvimento: preservadas por enquanto, pois podem conter instruções e configuração local. Nenhuma foi excluída em massa.
- skills/, agent/, data/, obfuscation/, installer/, scripts/ e testes: mantidos por poderem fazer parte dos fluxos ativos.

## Próxima ação de verificação

Verificar por que a execução de scripts/build-all.ps1 -SkipPublish não emitiu saída verificável; depois executar o pipeline de ponta a ponta, conferir se o C++ recompila a partir de native-core/ limpo e comparar o pacote dist/ antes de qualquer substituição.

## Terceira etapa - auditoria de duplicidade e verificacao

- Varredura de hashes identificou copias identicas de skills de agentes em varias pastas ocultas. Elas foram mantidas para nao quebrar a configuracao das ferramentas; a pasta raiz skills/ continua sendo a referencia canonica do projeto.
- app/Presentation/MainWindow/MainWindow.Updates.cs estava vazio (0 bytes); foi movido para archives/legacy-and-obsolete/empty-source-files/ em vez de excluido definitivamente.
- .gitignore agora cobre saidas bin/obj dos projetos de teste, diretorios locais .vscode/.idea e dumps de diagnostico.
- Build WPF Release apos as mudancas: 0 erros, 0 avisos.
- TransactionIntegration: 28 aprovados, 0 falhas.
- Log da verificacao: archives/cleanup-final-verification.log.

