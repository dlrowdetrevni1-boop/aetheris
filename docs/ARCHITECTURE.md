# Aetheris — Arquitetura

## Camadas

### Presentation
app/Presentation contém a janela, partials, controles visuais, efeitos e view-models leves.

### Application / Services
app/Services contém operações do Windows, diagnóstico, rede, armazenamento, energia, jogos e infraestrutura compartilhada.

### Domain / Controllers
Controladores como OptimizationController e CustomizationController traduzem intenção da UI em operações verificáveis.

### Native
native-core é o núcleo C++ para APIs Win32/NT/PowerCfg que exigem acesso nativo. A ponte C# fica em Infrastructure/NativeCoreBridge.cs.

### Licensing
app/Licensing permanece isolado do restante da UI.

## Regras de dependência
- UI não deve executar diretamente Registro/SCM/NT APIs.
- Serviços não devem conhecer controles WPF.
- O resultado de uma alteração deve ser confirmado lendo o estado real quando a operação for verificável.
- Recursos não suportados devem retornar indisponibilidade explícita.
- Fallbacks devem ser identificáveis e nunca mascarar ausência do backend nativo.

## Estado de operação
1. UI solicita ação.
2. Controlador valida disponibilidade e salvaguardas.
3. Serviço aplica a mudança.
4. Estado real é relido.
5. UI exibe sucesso somente após confirmação.

## Próxima evolução
Migrar gradualmente estados de página e comandos para ViewModels, começando por telas com maior volume de handlers. Não fazer migração total em uma única alteração.