# Estrutura do projeto Aetheris

- `app/`: aplicação desktop WPF em C# e XAML; projeto principal `Aetheris.csproj`.
- `native-core/`: núcleo nativo C++20 e integração Win32. A pasta `build/` é gerada automaticamente e não deve ser versionada.
- `tests/`: smoke tests nativos, testes transacionais isolados e automação de interface.
- `scripts/`: compilação, publicação e validações. O fluxo oficial é `scripts/build-all.ps1`.
- `installer/`: arquivos do instalador e configurações de empacotamento.
- `data/`: dados estáticos utilizados pela aplicação; revisar antes de remover qualquer conteúdo.
- `docs/audits/`: relatórios e evidências de auditorias, organizados por data.
- `dist/`: pacote publicado atual (`Aetheris.exe` e `dlrow-core.dll`).
- `dist-backup-*`: últimas três cópias do pacote anterior para recuperação rápida.
- `archives/LegacyRelease-1.5.2/`: pacote legado arquivado; não é usado pelo build atual.

## Compilar e validar

Execute no PowerShell:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\scripts\build-all.ps1 -Configuration Release -Runtime win-x64 -CleanNativeBuild
```

O script compila o núcleo C++20 e a aplicação WPF, executa testes de leitura e reversão em sandbox, valida a interface e só então publica o pacote. Os testes de smoke de leitura não aplicam otimizações reais no Windows.

## Convenções de limpeza

- Não remover `app/Assets`, `native-core/src`, `native-core/include`, `tests` ou `scripts` como se fossem arquivos temporários.
- `bin/`, `obj/`, `native-core/build/`, `_publish_staging/` e `staging-*` são saídas geradas e podem ser recriadas.
- Manter apenas as três cópias mais recentes em `dist-backup-*`; não apagar backups nomeados sem verificar seu conteúdo.
- O nome da DLL nativa continua `dlrow-core.dll` porque esse nome está ligado ao P/Invoke e ao empacotamento; uma renomeação exige refatoração coordenada.
