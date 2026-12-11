# AcessoTI v2 — desktop (C# / .NET Framework 4.8)

Substitui o `python/login_screen.py` (AcessoTI.exe em Python, ~17 MB, não roda no Windows 7).
Os arquivos Python ficaram intactos na pasta `python/` e continuam funcionando enquanto o **modo legado** estiver ligado.

## Executáveis (pasta `bin/`)
| Arquivo | O que é | Tamanho aprox. |
|---|---|---|
| `AcessoTI.exe` | Quiosque (tela de liberação do PC), roda na sessão do usuário | ~100 KB |
| `AgenteTI.exe` | Serviço do Windows: telemetria, fila offline, trava do RustDesk em diagnóstico, atualizações assinadas | ~100 KB |
| `AssinarAtualizacao.exe` | Ferramenta da TI para gerar chaves e assinar atualizações | ~30 KB |
| `Testes.exe` | Testes automatizados (não instalar nos PCs) | — |

Requisito nos PCs: .NET Framework 4.8 (já vem no Windows 10/11; no Windows 7 SP1 instalar o pacote offline).

## Compilar
- No Windows (sem instalar nada): `build.bat` — usa o `csc.exe` que vem com o .NET Framework.
- Aqui/Linux: `bash build.sh` (mono) e `mono bin/Testes.exe` (388 verificações).

## Válvulas de escape (mantidas)
- **Sem internet:** o PC é liberado normalmente; tudo vai para a fila offline (`C:\ProgramData\AcessoTI\fila\`) e sobe sozinho quando a rede volta.
- **App travado / bypass:** 10 cliques no título "ACESSO TI" (com até 2 s entre cliques) encerram o quiosque. Gera a movimentação `bypass` (fila + tentativa de envio de até 4 s), que aparece no painel com selo vermelho.
- Se o servidor não responder em 12 s ao clicar em LIBERAR, a tela libera mesmo assim.

## Aprovação de PCs
1. Na primeira execução o agente cria a identidade da máquina e registra o PC como **pendente**.
2. O quiosque mostra **"Código do dispositivo: XXXXXX"**.
3. No painel → Dispositivos → Aprovar: digite o código que aparece **na tela do PC** e vincule ao equipamento.
Isso impede que alguém se passe por um PC só copiando hostname/MAC.

## Atualizações assinadas
1. Uma única vez, num PC da TI: `AssinarAtualizacao gerar-chaves C:\chaves`.
   - `chave_publica.xml` vai junto do AcessoTI.exe/AgenteTI.exe em cada PC (pasta do programa).
   - `chave_privada.xml` **nunca** vai para os PCs nem para a rede: guarde em pen drive/cofre. Quem tiver essa chave consegue atualizar todos os PCs.
2. Para cada versão nova: `AssinarAtualizacao assinar AcessoTI.exe C:\chaves\chave_privada.xml` → imprime `sha256`, `assinatura` e o JSON.
3. Suba o .exe para uma URL **https direta** (sem redirecionamento) e preencha no Firestore (console) `configuracoes/versao_quiosque` ou `configuracoes/versao_agente`: `versao`, `url_download`, `sha256`, `assinatura`.
4. O agente confere a cada 6 h: versão maior + https + cabeçalho MZ + SHA-256 + assinatura RSA. Faltou qualquer item → não atualiza (fica no log).
Atenção: a versão é lida do `AssemblyVersion` em `Quiosque/Program.cs` e `Agente/Program.cs` — aumente antes de compilar.

## Configuração no Firestore (`configuracoes/agente`, editável pelo admin)
- `processos_diagnostico`: nomes de processo do software de diagnóstico, sem `.exe`, minúsculo (ex.: abra o Gerenciador de Tarefas com o software aberto e copie o nome).
- `bloquear_remoto_em_diagnostico` (padrão `true`): com diagnóstico aberto o agente para o serviço `RustDesk` e religa ao fechar (só religa se foi ele que parou). Painel mostra "REMOTO BLOQUEADO".
- `intervalo_heartbeat_min` (padrão 10, mínimo 5).

## RustDesk
Use servidor próprio (hbbs/hbbr numa máquina da empresa; gratuito). O agente só lê o ID do RustDesk para mostrar no painel (link `rustdesk://`) e aplica a trava acima. **Não testado em Windows real**: confirme no piloto que o serviço se chama `RustDesk` e que ele não se religa sozinho.

## Localização
Só nos notebooks que já têm GPS embutido ou serviço de localização do Windows ativo (Configurações → Privacidade → Localização, com acesso para apps da área de trabalho). Sem isso o campo fica "indisponível". Histórico visível só para admin/canEditAssets. Informe os funcionários (LGPD).

## Pastas e logs
- `C:\ProgramData\AcessoTI\identidade.dat` — identidade da máquina (cifrada com DPAPI da máquina; copiar para outro PC não funciona).
- `...\fila\` e `...\fila\rejeitados\` — pendências e itens recusados pelo servidor.
- `...\logs\quiosque.log`, `...\agente\agente.log` — tokens nunca são gravados.
- Depurar o agente: `AgenteTI.exe --console` (loop) ou `--uma-vez` (um ciclo).
- O agente recusa trabalhar se a pasta da fila for um link/junction (proteção: ele roda como SYSTEM).

## Instalação nos PCs
O script de instalação não foi gerado nesta entrega. A instalação precisa: copiar os executáveis e a `chave_publica.xml` para a pasta do programa, registrar o `AgenteTI.exe` como serviço automático com reinício em caso de falha, ajustar as permissões de `C:\ProgramData\AcessoTI` (usuários só gravam em `fila` e `logs`) e colocar o quiosque para iniciar no logon. Teste primeiro em **um** PC piloto.

## Ordem de migração
Siga `MIGRACAO_CHECKLIST.md` na raiz do projeto (inclui modo legado, Anonymous Auth, revisão dos usuários e publicação das regras + painel juntos).

## Não validado (só em Windows real)
DPAPI/ACL entre SYSTEM e usuário, troca do .exe em uso (.old), reinício do serviço pelo Windows, `GeoCoordinateWatcher`, parada/religada do RustDesk, compilação pelo `csc.exe` (compila em C# 4 no mono, então deve passar).
