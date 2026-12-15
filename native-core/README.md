# dlrow Optimizer Native Core

Core C++20/x64 para operações de sistema que precisam de Win32/NTAPI direto.

## ABI

A interface pública fica em `include/DlrowCore.h` e usa somente tipos C estáveis.
O WPF acessa a DLL por P/Invoke; nenhuma classe C++ ou STL atravessa a fronteira.

## Módulos

- SCM: configuração e parada de serviços com RAII para handles.
- NTDLL: consulta/aplicação de resolução de timer.
- PowrProf: leitura e alteração do plano de energia.
- ETW: controle explícito de uma sessão do NT Kernel Logger com eventos DPC/ISR.

## Telemetria ETW

A sessão ETW é separada do cálculo de latência. Iniciar a sessão não é tratado como
"latência em microssegundos". Um consumidor ETW futuro deve processar os eventos DPC/ISR
e calcular duração/percentis a partir dos timestamps dos eventos.

Enquanto esse consumidor não existir, o aplicativo deve mostrar N/D para latência DPC/ISR.
Não há valores sintéticos.

## Build

Requer Visual Studio 2022 Build Tools com workload Desktop development with C++,
Windows SDK e CMake 3.25+.

CMake:

```
cmake -S . -B build -A x64
cmake --build build --config Release
```

O resultado esperado é `build/bin/dlrow-core.dll`.

Copie a DLL para `app/native/dlrow-core.dll` antes do publish do WPF.
O projeto .NET a inclui automaticamente somente quando o arquivo existir.

## Segurança

O Core não usa `system()`, PowerShell ou `cmd.exe` para as operações implementadas.
Falhas retornam Win32/NTSTATUS ao chamador. Alterações de estado continuam sob as
salvaguardas e confirmações do WPF.
