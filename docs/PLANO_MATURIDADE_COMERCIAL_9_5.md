# Plano de maturidade comercial Aetheris — alvo 9,5/10

Data da auditoria: 2026-10-18
Escopo: release desktop Windows x64, WPF/.NET 8 + core C++20.
Restricao de design: preservar o visual e a sidebar atuais; esta fase prioriza confiabilidade, distribuicao, seguranca e evidencia funcional.

## Estado confirmado nesta rodada

- [x] Pipeline hibrido Release executado anteriormente com sucesso: build C++/WPF, smoke tests de leitura, transacoes/rollback isoladas e UI automation.
- [x] Ultimo log de build registrado: 28 testes de transacao/integracao aprovados; 40 testes UI aprovados; build WPF com 0 avisos e 0 erros.
- [x] Pacote atual tem Aetheris.exe e dlrow-core.dll, ambos com hashes SHA-256 verificaveis.
- [x] Versao do app e do instalador alinhadas em 1.5.3.
- [x] Protocolo de benchmark criado; ele descreve metodo, nao resultados medidos.
- [x] Script de assinatura atualizado para os binarios atuais, com certificado obrigatorio, timestamp HTTPS e verificacao Authenticode; sintaxe e falha segura sem credencial testadas.
- [ ] Assinatura real ainda nao validada: os binarios atuais estao NotSigned e nao foi encontrado certificado/configuracao de assinatura nesta rodada. A assinatura nao pode ser simulada.

## Bloqueadores P0 — antes de distribuir a clientes

1. **Assinatura e integridade**
   - Obter certificado de code signing emitido por uma autoridade confiavel.
   - Assinar Aetheris.exe, dlrow-core.dll e o instalador final.
   - Verificar cadeia, timestamp, SHA-256 e status Authenticode em outra maquina.
   - Nao afirmar que SmartScreen sera removido automaticamente: reputacao e politicas da Microsoft tambem influenciam avisos.

2. **Instalacao limpa e ciclo de vida**
   - Repetir instalacao, atualizacao, desinstalacao e reinstalacao numa VM limpa Windows 10 e Windows 11.
   - Cobrir usuario padrao, UAC, cancelamento, caminho com espacos, runtime .NET ausente e falha de permissao.
   - Decidir explicitamente se a distribuicao sera framework-dependent (exige .NET 8 Desktop Runtime) ou self-contained. O pacote atual e framework-dependent.

3. **Atualizador**
   - Validar repositorio/release publica, nomes dos assets, versao semantica e manifesto SHA256SUMS.txt.
   - O atualizador bloqueia pacotes sem checksum, o que e seguro; falta demonstrar um ciclo real de atualizacao de ponta a ponta.
   - Confirmar que o manifesto publicado identifica o instalador correto e que a atualizacao falha de forma segura quando asset/checksum nao existe.

4. **Operacoes do Windows**
   - Criar matriz por recurso: estado inicial, pre-condicoes, privilegio necessario, mutacao, verificacao posterior, erro e rollback.
   - Testar cada acao que altera o sistema em VM/ponto de restauracao; nao usar apenas testes de leitura como evidencia de aplicacao.
   - Testar interrupcao durante aplicacao/rollback e repetir verificacao apos reinicio.
   - Recursos sem suporte real de hardware/driver devem ficar indisponiveis, nao parecer aplicados.

### Validacao de empacotamento concluida nesta rodada

- [x] Instalador Aetheris-Setup.exe 1.5.3 compilado com Inno Setup 6.7.3: 3.041.414 bytes.
- [x] Instalacao silenciosa em diretorio temporario como usuario atual: EXE e DLL presentes e hashes iguais aos arquivos de dist.
- [x] Desinstalacao silenciosa: codigo de saida 0 e diretorio de teste removido. Logs preservados em archives/maintenance-20261018/.
- [x] Criado scripts/New-ReleaseChecksum.ps1 e gerado installer/out-inno-1.5.3/SHA256SUMS.txt para o instalador de teste. O manifesto precisa ser publicado como asset separado na mesma GitHub Release do instalador.
- [ ] O teste ocorreu no PC de desenvolvimento com runtime instalado; Windows limpo e ausencia do .NET 8 Desktop Runtime continuam sem validacao. Instalador e binarios seguem sem assinatura.

## P1 — confiabilidade e suporte

5. **Compatibilidade e recuperacao**
   - Matriz Windows 10/11, builds suportados, x64, drivers AMD/NVIDIA/Intel e hardware sem GPU dedicada.
   - Testar falha/ausencia da DLL, ausencia de runtime, falta de permissao, disco cheio, rede indisponivel e encerramento inesperado.
   - Verificar que toda operacao privilegiada pede elevacao apenas quando necessaria e informa o que vai mudar.

6. **Logs e privacidade**
   - Confirmar rotacao real de logs e limite total em varios dias; o logger atual rotaciona arquivo diario quando passa de 5 MiB, mas a retencao historica precisa de teste.
   - Nao registrar tokens, caminhos privados desnecessarios, dados de conta ou conteudo pessoal.
   - Documentar local dos logs, como exporta-los e como remove-los.

7. **Empacotamento reproduzivel**
   - Uma unica entrada oficial de build; build limpo em checkout novo; validar que dist so recebe artefatos aprovados.
   - Gerar manifesto SHA-256 para o pacote final e guardar hashes/versoes no relatorio de release.
   - Compilar o instalador da versao 1.5.3 e verificar que contem apenas os arquivos esperados.

## P2 — prova de valor e experiencia comercial

8. **Benchmarks**
   - Repetir A/B pelo menos cinco vezes no mesmo hardware, cena, driver e configuracao.
   - Guardar dados brutos de FPS, frametime, 1%/0,1% lows e anomalias; publicar apenas resultados reproduziveis por configuracao.
   - Nunca prometer ganho universal, "zero ping" ou latencia garantida.

9. **QA de produto**
   - Fazer passagem manual final de cada pagina e fluxo de retorno; a automacao de UI e uma boa base, mas nao cobre todos os estados reais.
   - Testar acessibilidade de teclado, escala/DPI, resolucoes menores, erros de rede e textos longos.
   - Preservar o design atual; alteracoes visuais ficam fora deste plano salvo bug funcional.

10. **Distribuicao e confianca**
   - Licencas de terceiros, aviso de privacidade, termos, changelog, canal de suporte e politica de atualizacao.
   - Publicar hash do instalador e instrucoes para validar assinatura.
   - Ter procedimento de rollback de release e canal para reportar vulnerabilidades/bugs.

## Portao de release 9,5/10

A nota-alvo nao e atribuida por compilar ou passar smoke tests. Marcar release comercial como aprovada somente quando:
- [ ] P0 completo e evidenciado por logs/artefatos.
- [ ] Testes funcionais e rollback por recurso concluidos em ambiente isolado.
- [ ] Instalacao/atualizacao/desinstalacao validadas em Windows limpo.
- [ ] Binarios e instalador assinados e assinatura verificada.
- [ ] Atualizador testado com release real e checksum correto.
- [ ] Benchmark com dados brutos, sem alegacoes nao comprovadas.
- [ ] Documentacao de suporte, privacidade, licencas e rollback publicada.

## Proximo passo executavel

Fechar a cadeia de distribuicao: compilar o instalador 1.5.3, validar seu conteudo e ciclo de instalacao/desinstalacao; depois preparar o fluxo de checksum/atualizador. A assinatura comercial real depende de um certificado valido e nao pode ser simulada pelo codigo.
