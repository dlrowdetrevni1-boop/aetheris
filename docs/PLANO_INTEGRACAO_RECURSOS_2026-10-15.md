# Dlrow Optimizer — plano de integração de recursos

Data: 15/10/2026  
Base: código-fonte híbrido C++20 + C# WPF existente.  
Regra visual: manter paleta preto/branco/cinza/prata, sidebar, tipografia e componentes existentes. Não introduzir tema colorido ou redesenhar a navegação atual.

## Alterações desta rodada

- Criada a página **Perfil e ajustes** na navegação existente.
- Preferências locais em `%LOCALAPPDATA%\DlrowOptimizer\settings.json`; não exige conta, login ou keys.
- Opção para ativar/desativar inicialização do Dlrow no perfil do usuário atual, com escrita restrita à chave Run do HKCU.
- Preferência de notificações conectada ao ToastManager.
- Painel de licença do Windows: consulta de edição, estado de licenciamento, descrição/canal e somente os últimos cinco caracteres da chave parcial quando disponível.
- Atalho para `ms-settings:activation`; nenhuma ativação automática ou script de terceiros é executado.
- Painel de integridade mostra versão, runtime, arquitetura, nível de privilégio e caminhos locais de preferências/logs.
- Pasta de logs pode ser aberta pela própria interface.
- Backup pré-alterações criado fora do projeto em `dlrow-optimizer-pre-features-20261015-202330`.

## Recursos que já existiam e precisam de auditoria funcional

- Diagnóstico básico, baseline e exportação de relatório.
- Leituras de CPU/RAM/GPU/disco e telemetria já existente.
- Gerenciador de inicialização, lista de programas e desinstalação.
- Limpeza, reparo, rede, armazenamento, energia, privacidade/personalização e controles de jogos.
- Salvaguardas dos serviços PcaSvc, DPS, DiagTrack, SysMain e Sysmon.

A existência de um arquivo ou controle não é prova de que a ação funciona. Cada operação deve ser validada individualmente, incluindo estado anterior, resultado posterior, falhas e reversão.

## Próximas etapas

1. Auditar ações de inicialização, desinstalação e limpeza para verificar critérios de propriedade dos arquivos, confirmação e rollback.
2. Melhorar diagnóstico com testes objetivos, exportação e registro local sem dados sensíveis.
3. Integrar preferências de perfil aos fluxos relevantes; não adicionar controles sem efeito.
4. Auditar controles de privacidade e manter reversão individual.
5. Adicionar comparação de desempenho somente com medições reais e fonte identificada; não inventar FPS, frametime ou ping.
6. Validar detecção de drivers e atualizações usando fontes oficiais.
7. Validar a experiência de licença do Windows sem contornar ativação.
8. Executar build híbrido, testes de navegação, teste de instalação/atualização/desinstalação e testes controlados de rollback.
9. Só então preparar nova versão e pacote de distribuição.

## Validação desta rodada

- XML de `app/MainWindow.xaml`: válido.
- Build híbrido Release x64: concluído com código 0.
- Build WPF: 0 avisos e 0 erros.
- Smoke tests existentes do core C++ e ponte C#↔C++: aprovados.
- Testes existentes de leituras de estado, módulos e salvaguardas: aprovados; não alteraram configurações do Windows.
- Ainda não foi concluído teste interativo de cada botão/página, nem teste funcional de ativação de inicialização, consulta WMI de licença em interface ou de todas as ações do sistema.

**Estado geral: primeira etapa integrada e compilada; o projeto completo ainda não está aprovado para publicação.**
