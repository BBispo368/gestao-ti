# Testes das regras do Firestore (arquitetura v2)

Testam o `../../firestore.rules` no **emulador local**. Nada vai para o Firebase de produção:
o projeto usado é o `demo-inventario`, e projetos `demo-*` nunca acessam a nuvem.

## Requisitos
- **Node.js 18 ou mais novo** (as versões foram fixadas para funcionar no 18: `firebase` 11, que é a mesma
  versão do painel, `@firebase/rules-unit-testing` 4, `mocha` 10 e `firebase-tools` 13).
- **Java 11 ou mais novo** (o emulador do Firestore é um `.jar`). Confira com `java -version`.
- Internet na primeira execução: o `firebase-tools` baixa o jar do emulador (~60 MB) de `storage.googleapis.com`.

## Como rodar
```bash
cd tests/rules
npm install
npx firebase emulators:exec --only firestore "npx mocha regras.test.js"
```
(ou só `npm test`, que roda o mesmo comando.)

Arquivos de apoio desta pasta:
- `firebase.json`: configuração mínima do emulador (Firestore em `127.0.0.1:8080`, sem a interface web).
  O `firebase-tools` não aceita um arquivo de regras fora da pasta do projeto, então quem carrega
  `../../firestore.rules` é o próprio `regras.test.js` (`initializeTestEnvironment`), antes de cada execução.
- `.firebaserc`: projeto padrão `demo-inventario`, para o comando acima não pedir `--project`.
- `.mocharc.json`: tempo limite de 20 s por teste (o emulador demora na primeira chamada).

Se a porta 8080 estiver ocupada, troque em `firebase.json`. O teste lê a variável `FIRESTORE_EMULATOR_HOST`
que o `emulators:exec` define, então não precisa mudar mais nada.

## O que é testado
234 casos, positivos e negativos, organizados em 10 blocos + o bloco 11 da auditoria 2: conta anônima tentando
virar painel, ausência de auto-cadastro (perfis só pelo admin), escalada de privilégio em `usuarios`, dispositivos (pendente, aprovado e revogado),
localização (LGPD), equipamentos, movimentações, configurações, modo legado (ligado e desligado) e as
outras coleções do painel. Os payloads são cópias dos que `js/*.js` e `python/*.py` gravam hoje.

Inclui os casos da auditoria 1 (marcados `[A2]`, `[A3]`, `[A4]`, `[A5]`, `[A9]`, `[A10]`, `[I2]`, `[I3]`,
`[60 s]` no nome do teste) e os da auditoria 2 (blocos `A2-xx` no fim do arquivo: o rascunho
`novos-testes.test.js` da auditoria, já com as correções aplicadas, mais complementos).

Atenção (A2-05): os testes de **registro** de dispositivo usam uids alfanuméricos (`dNovo1xx`, `dProcA1`...),
porque o `codigo` obrigatório (6 primeiros caracteres do uid em maiúsculas) precisa ser `[A-Z0-9]{6}`.
`registroDispositivo(extra, uid)` calcula o código a partir do uid (padrão: `dNovo1xx` → `DNOVO1`).

Quem chama:
- painel: token `sign_in_provider: 'password'` com `email_verified: true` (`painelNaoVerificado()` = `false`);
- dispositivo: `'anonymous'`;
- legado: sem login;
- `custom`: provedor padrão do emulador, que não é nem painel nem dispositivo.

Massa de dados (`semear()`):
- usuários (todos com `emailLower = <id>@empresa.com.br` e, salvo indicação, `isActive:true` e
  `liberado_v2:true`, que agora são exigidos por `liberado()`):
  - `u-admin`: role admin;
  - `u-admin-inativo`: role admin com `isActive:false`;
  - `u-ativo`: sem permissões;
  - `u-mover`: `canMove`;
  - `u-editor`: `canEditAssets`;
  - `u-inativo`: `isActive:false`, mas com as duas permissões;
  - `u-antigo`: sem `isActive` e sem `liberado_v2`, com `canMove` (**inativo**);
  - `u-admin-sem-isactive`: role admin sem `isActive`, `liberado_v2` e `emailLower` (não é admin);
  - `pre-cadastro`: id diferente do uid real, e-mail `novo@` (o caminho "por e-mail" não existe mais).
- dispositivos:
  - `d-pendente`;
  - `d-aprovado`: vinculado a `eq-1`, `ultimo_contato` de 10 min atrás;
  - `d-recente`: pendente com `ultimo_contato` = agora (testa o intervalo mínimo; pendente agora é 6 h);
  - `d-aprovado2`: vinculado a `eq-2`;
  - `d-revogado`: `eq-3` ainda tem `device_uid` apontando para ele.
- equipamentos: `eq-livre` e `eq-dup` não têm dispositivo vinculado.
- `configuracoes/seguranca`: `modo_legado:false` (desligado é o padrão).

## Limitação deste pacote
Os testes **não foram executados** no ambiente onde foram escritos, porque o download do jar do emulador estava
bloqueado. Foram validados assim:
- `npm install` sem erros;
- `node --check regras.test.js`;
- `mocha --dry-run`, que lista os 234 casos;
- `firebase emulators:exec` lendo o `firebase.json` até o passo do download;
- revisão linha a linha das regras contra cada caso, na tabela abaixo.

**Rode no seu computador antes de publicar as regras.**

---

## Matriz: caso → resultado esperado → regra responsável

Legenda:
- ✅ = permitido; ❌ = negado.
- Funções citadas estão em `firestore.rules`.
- "Caminho X falha" significa que todos os `||` da regra deram falso.

### 1. Conta anônima / outros provedores nunca viram painel
| # | Caso | Esperado | Regra responsável |
|---|------|----------|-------------------|
| 1.1 | anônimo lê `usuarios/{próprio uid}` | ❌ | `usuarios` `allow get`: exige `contaPainel()` (provedor `password`) |
| 1.2 | anônimo cria perfil com `isActive:false` | ❌ | `usuarios` create: `contaPainel()` falha; `isAdmin()` → `emailAdmin()`/`temPerfil()` exigem `contaPainel()` |
| 1.3 | anônimo com uid `u-admin` lê movimentações | ❌ | `movimentacoes` read `ativo()`: `temPerfil()` só para `contaPainel()`, então o perfil admin com o mesmo uid nem é lido |
| 1.4 | anônimo com claim `email` do admin lista usuários | ❌ | `usuarios` list: `contaPainel()` |
| 1.5 | token `custom` com e-mail do admin lista usuários | ❌ | idem: provedor ≠ `password` |
| 1.6 | anônimo lê manutenção e periférico | ❌ | `manutencoes`/`perifericos` read `ativo()` |
| 1.7 | anônimo lista equipamentos | ❌ | `equipamentos` read: `equipamentoDoDispositivo()` não se prova numa consulta sem `device_uid`; `ativo()` falso; `legado()` desligado |

### 2. Sem auto-cadastro; perfis só pelo admin
| # | Caso | Esperado | Regra responsável |
|---|------|----------|-------------------|
| 2.1 | auto-cadastro inativo (o que o auth.js antigo fazia) | ❌ | `usuarios` create: só `isAdmin()` |
| 2.2 | auto-cadastro ativo / admin / com permissões | ❌ | idem |
| 2.3 | [A4] auto-cadastro com e-mail não verificado | ❌ | idem |
| 2.4 | [A10] auto-cadastro com `createdAt` texto de 500 KB | ❌ | idem (e `tiposPerfilAdminOk()` no caminho do admin) |
| 2.5 | perfil com id de outra pessoa | ❌ | idem |
| 2.6 | conta de painel sem perfil lê equipamentos | ❌ | `ativo()`: `temPerfil()` falso; `legado()` desligado |
| 2.7 | conta sem perfil lê o próprio `usuarios/{uid}` (inexistente) | ✅ | get `docId == request.auth.uid` (auth.js mostra "aguarda liberação" + UID) |
| 2.8 | desativado com `canEditAssets` cria equipamento | ❌ | `pode()` exige `ativo()` |
| 2.9 | [A2] perfil sem `isActive` (intruso antigo ou `u-antigo`) lê movimentações | ❌ | `ativo()` → `liberado()`: `get('isActive', false) == true` |
| 2.10 | [A2] role admin sem `isActive` age como admin | ❌ | `isAdmin()` → `liberado()` |
| 2.11 | admin pelo e-mail (verificado) cria o próprio perfil admin (com `liberado_v2:true`, como o auth.js) | ✅ | `isAdmin()` → `emailAdmin()` + `tiposPerfilAdminOk()` |
| 2.12 | [A3] e-mail do admin **não verificado**: lista usuários, grava `seguranca`, cria perfil admin | ❌ | `emailAdmin()` exige `email_verified == true` |
| 2.13 | admin cadastra usuário (usuarios.js: `isActive:true`, `liberado_v2:true`, `emailLower`, `lastSignIn:null`) | ✅ | create `isAdmin()` + `tiposPerfilAdminOk()` (`tsOuNulo`, `boolOk(liberado_v2)`) |
| 2.14 | [A10] admin grava `createdAt` texto, `role:'root'` ou `isActive:'true'` | ❌ | `tiposPerfilAdminOk()` |

### 3. Escalada de privilégio em usuarios
| # | Caso | Esperado | Regra responsável |
|---|------|----------|-------------------|
| 3.1 | desativado se reativa | ❌ | `updatePerfilProprioValido()`: `isActive` fora de `camposPerfilProprio()` |
| 3.2 | usuário se dá role admin | ❌ | idem (`role`) |
| 3.3 | usuário liga o próprio `canMove` | ❌ | idem |
| 3.4 | usuário liga `canEditAssets` via merge | ❌ | idem |
| 3.5 | merge de login do auth.js (`uid`, `displayName`, `lastSignIn`, `updatedAt`) | ✅ | `updatePerfilProprioValido()` |
| 3.6 | troca o próprio e-mail para o do admin | ❌ | `email`/`emailLower` fora de `camposPerfilProprio()` |
| 3.7 | altera `email`/`emailLower` do próprio perfil (mesmo para o e-mail do token) | ❌ | idem (e-mail do perfil só o admin grava) |
| 3.8 | troca o campo `uid` para outro valor | ❌ | `d.uid == request.auth.uid` |
| 3.9 | [A10] `lastSignIn` texto / `updatedAt` número ❌; `lastSignIn: null` ✅ | ❌/✅ | `lastSignIn`/`updatedAt` = timestamp ou null |
| 3.10 | altera perfil de outra pessoa | ❌ | update só `docId == uid` ou `isAdmin()` |
| 3.11 | lê o próprio perfil | ✅ | get `docId == request.auth.uid` |
| 3.12 | inativo lê o próprio perfil (auth.js precisa ler para deslogar) | ✅ | idem (não depende de `ativo()`) |
| 3.13 | usuário comum lê o perfil do admin | ❌ | get: id não bate; não é admin |
| 3.14 | usuário comum lista todos | ❌ | list só `isAdmin()` |
| 3.15 | consulta `where emailLower == próprio e-mail` (auth.js antigo) | ❌ | list só `isAdmin()` (caminho por e-mail removido) |
| 3.16 | consulta pelo e-mail de outra pessoa | ❌ | idem |
| 3.17 | dono do e-mail lê/reescreve/liga permissão no doc `pre-cadastro` | ❌ | get/update só `docId == uid` |
| 3.18 | [A4] e-mail não verificado lê/reescreve o `pre-cadastro` | ❌ | idem |
| 3.19 | admin lista (sem orderBy, como usuarios.js; e com orderBy) | ✅ | list `isAdmin()` |
| 3.20 | admin altera `role` válido ✅ / `role:'root'` ❌ | ✅/❌ | `tiposPerfilAdminMudadosOk()` |
| 3.21 | admin altera `isActive` de outro | ✅ | update `isAdmin()` |
| 3.22 | admin pelo e-mail (verificado), sem perfil, altera permissões | ✅ | `emailAdmin()` |
| 3.23 | perfil admin com `isActive:false` altera outro | ❌ | `isAdmin()` → `liberado()` exige `isActive == true` |
| 3.24 | editor apaga usuário ❌ / admin apaga ✅ | ❌/✅ | delete `isAdmin()` |

### 4. dispositivos/{uid}
| # | Caso | Esperado | Regra responsável |
|---|------|----------|-------------------|
| 4.1 | registro pendente completo (com `codigo`) | ✅ | create: `contaDispositivo()`, `uid == auth.uid`, `hasOnly(camposDispositivoCreate())`, pendente, `codigoDispositivoOk()`, `dadosDispositivoValidos()` |
| 4.2 | registro já aprovado | ❌ | `status_aprovacao == 'pendente'` |
| 4.3 | registro sem `status_aprovacao` | ❌ | idem (`get(..., '')`) |
| 4.4 | registro com `equipamento_id` | ❌ | `hasOnly(camposDispositivoCreate())` |
| 4.5 | registro com `aprovado_por`/`observacoes` | ❌ | idem |
| 4.6 | id ≠ uid | ❌ | `uid == request.auth.uid` |
| 4.7 | campo desconhecido | ❌ | `hasOnly` |
| 4.8 | hostname com 81 caracteres | ❌ | `textoOk(d,'hostname',80)` |
| 4.9 | tipo "servidor" | ❌ | `d.tipo in ['notebook','desktop']` |
| 4.10 | `disco_livre_gb: "100"` (texto) | ❌ | `numeroOk()` |
| 4.11 | bateria 150 ❌ / -1 ✅ | ❌/✅ | `bateria_pct >= -1 && <= 100` |
| 4.12 | processos: 10 ✅; 11 ❌; item > 60 ❌; item número ❌ | ✅/❌ | `processosOk()` / `processoOk(l,i)` para i = 0..9 |
| 4.13 | conta de painel registra dispositivo | ❌ | `contaDispositivo()` |
| 4.13a | registro com `criado_em`/`ultimo_contato` do relógio do cliente, ou sem `criado_em` | ❌ | create: `ultimo_contato == request.time` e `criado_em == request.time` |
| 4.14 | heartbeat do próprio dispositivo pendente (sem `ultimo_contato` anterior) | ✅ | update: `alterados().hasOnly(camposDispositivoUpdate())` + `heartbeatNoRitmo()` + validação (sem leitura) |
| 4.14a | heartbeat de **aprovado** com o anterior há 10 min | ✅ | `heartbeatNoRitmo()`: aprovado → `request.time > anterior + 60 s` |
| 4.14b | [60 s] segundo heartbeat logo em seguida / anterior < 60 s atrás (pendente) | ❌ | idem (pendente → 6 h) |
| 4.14c | [60 s] update sem `ultimo_contato`, com horário do cliente ou no futuro | ❌ | `ultimo_contato == request.time` |
| 4.15 | dispositivo se auto-aprova | ❌ | `status_aprovacao` fora de `camposDispositivoUpdate()`; caminho da TI exige `pode('canEditAssets')` |
| 4.16 | dispositivo grava `equipamento_id` | ❌ | idem |
| 4.17 | dispositivo grava `aprovado_por` / `aprovado_em` / `observacoes` | ❌ | idem |
| 4.18 | dispositivo altera `criado_em` | ❌ | `criado_em` só em `camposDispositivoCreate()` |
| 4.19 | revogado volta para pendente | ❌ | idem 4.15 |
| 4.20 | dispositivo altera o doc de outro | ❌ | `uid == request.auth.uid`; não é TI |
| 4.21 | lê o próprio doc ✅ / o de outro ❌ | ✅/❌ | get: `request.auth.uid == uid` ou `ativo()` |
| 4.22 | dispositivo lista dispositivos | ❌ | list `pode('canMove') \|\| pode('canEditAssets')` |
| 4.23 | [I2] `canMove`, `canEditAssets` e admin listam/leem ✅; só ativo, inativo e perfil antigo ❌ | ✅/❌ | get/list `pode('canMove') \|\| pode('canEditAssets')` |
| 4.23a | consultas do dispositivos.js: pendentes `limit(50)`, `in [aprovado, revogado]`, limpeza `criado_em < 7 dias` | ✅ | idem (índices simples) |
| 4.24 | editor aprova em batch (dispositivo + `equipamento.device_uid`) | ✅ | caminho da TI: `hasOnly(camposTI())` + `dadosTIValidos()` + `pode('canEditAssets')`; equipamentos update `pode('canEditAssets')` + `device_uid` ≤128 |
| 4.24a | (A2-13) o batch acima passa porque o `getAfter(equipamentos/eq-livre).device_uid` = `d-pendente` | ✅ | `dadosTIValidos(d, uid)` |
| 4.25 | aprovar sem `equipamento_id` | ❌ | `dadosTIValidos()`: aprovado exige `equipamento_id` com `idSeguro()` |
| 4.26 | `status_aprovacao: 'super'` | ❌ | `in ['pendente','aprovado','revogado']` |
| 4.27 | só `canMove` aprova | ❌ | `pode('canEditAssets')` |
| 4.28 | TI forja `hostname` | ❌ | caminho da TI só aceita `camposTI()` |
| 4.29 | revogar em batch (status + `deleteField(device_uid)`) | ✅ | `dadosTIValidos()` (revogado não usa `getAfter`); o campo removido passa em `textoOk` |
| 4.30 | apagar: editor ❌, o próprio dispositivo ❌, admin ✅ | ❌/✅ | delete `isAdmin()` |

### 5. Localizações (LGPD)
| # | Caso | Esperado | Regra responsável |
|---|------|----------|-------------------|
| 5.1 | aprovado cria ponto de histórico | ✅ | create: `contaDispositivo()`, `auth.uid == uid`, `idSeguro`, `localizacaoValida()`, `dispositivoAprovado()` |
| 5.2 | aprovado sobrescreve `atual` | ✅ | update: `locId == 'atual'` + as mesmas condições |
| 5.3 | pendente grava | ❌ | `dispositivoAprovado()` |
| 5.4 | revogado grava | ❌ | idem |
| 5.5 | altera ponto do histórico | ❌ | update só para `locId == 'atual'` |
| 5.6 | apaga histórico ou `atual` | ❌ | delete só `isAdmin()` |
| 5.7 | campo extra, campo faltando, lat 91, lon -181, precisão -1, fonte "ip" ou `quando` +60 min | ❌ | `localizacaoValida()` |
| 5.8 | id com espaço | ❌ | `idSeguro(locId)` |
| 5.9 | grava a localização de outro dispositivo | ❌ | `request.auth.uid == uid` |
| 5.10 | dispositivo lê a própria localização | ❌ | read `pode('canEditAssets')` |
| 5.11 | usuário ativo lê ou lista | ❌ | idem |
| 5.12 | `canMove` lê | ❌ | idem |
| 5.13 | inativo com `canEditAssets` lê | ❌ | `pode()` exige `ativo()` |
| 5.14 | editor lê `atual` e os últimos 50 do histórico | ✅ | `pode('canEditAssets')` |
| 5.15 | admin lê e apaga | ✅ | read `pode()` (inclui admin); delete `isAdmin()` |
| 5.16 | sem login, com legado ligado, lê | ❌ | não há caminho `legado()` em localizações |

### 6. Equipamentos
| # | Caso | Esperado | Regra responsável |
|---|------|----------|-------------------|
| 6.1 | dispositivo lê o equipamento vinculado | ✅ | read `equipamentoDoDispositivo()` (sem leitura extra) |
| 6.2 | lê o equipamento de outro | ❌ | `device_uid` ≠ uid; `ativo()` falso; legado desligado |
| 6.3 | pendente lê qualquer equipamento | ❌ | idem |
| 6.4 | dispositivo consulta por MAC | ❌ | consulta não restrita a `device_uid`; legado desligado |
| 6.5 | atualiza campos de uso do próprio equipamento | ✅ | `equipamentoDoDispositivo() && updateUsoValido() && dispositivoAprovado()` |
| 6.6 | altera `nome` | ❌ | `camposUso()` não tem `nome`; o caminho legado exige `legado()` |
| 6.7 | grava `device_uid` | ❌ | fora de `camposUso()` e de `camposDoClienteLegado()` |
| 6.8 | grava `observacoes` / `marca` | ❌ | idem |
| 6.9 | status "Em Manutenção" | ❌ | `valoresUsoOk()`: só Em Uso/Em Estoque |
| 6.10 | altera o equipamento de outro | ❌ | `equipamentoDoDispositivo()` falso |
| 6.10a | [A5] aprovado altera equipamento antigo (`device_uid` esquecido, `equipamento_id` atual é outro) ❌; o atual ✅ | ❌/✅ | `meuDispositivo().get('equipamento_id','') == equipId` (mesmo `get()`, sem custo extra) |
| 6.11 | revogado com `device_uid` esquecido altera | ❌ | `dispositivoAprovado()` no update |
| 6.12 | dispositivo cria equipamento | ❌ | `pode()` falso; `createLegadoValido() && legado()`: legado desligado |
| 6.13 | dispositivo apaga | ❌ | delete `pode('canEditAssets')` |
| 6.14 | commit atômico (update do equipamento + `set` da movimentação) | ✅ | 6.5 + `movDispositivoValida()` |
| 6.15 | painel ativo lista ✅; perfil antigo sem `isActive` ❌ | ✅/❌ | read `ativo()` (`get('isActive', false)`) |
| 6.16 | editor cria, edita e exclui (equipamentos.js) | ✅ | `pode('canEditAssets')` |
| 6.17 | editor: status "Em Manutenção" + campo aninhado (manutencoes.js) | ✅ | `pode('canEditAssets')` (qualquer campo) |
| 6.18 | `canMove`: finalizar uso / login manual | ✅ | `updateUsoValido() && pode('canMove')` |
| 6.19 | `canMove` altera `nome` ou `device_uid` | ❌ | `camposUso()` |
| 6.20 | ativo sem permissão altera status | ❌ | `pode()` falso; legado desligado |
| 6.21 | `canMove` exclui | ❌ | delete `pode('canEditAssets')` |
| 6.22 | editor mescla em batch (movimentações, manutenções, periféricos, equipamento, delete) | ✅ | update de `movimentacoes` (só `equipamento_id`/`observacoes`) + `pode('canEditAssets')` em todas as coleções |

### 7. Movimentações
| # | Caso | Esperado | Regra responsável |
|---|------|----------|-------------------|
| 7.1 | aprovado registra login | ✅ | `movDispositivoValida()` |
| 7.2 | as 5 ações da lista | ✅ | `d.acao in [...]` |
| 7.3 | item da fila com 2 dias de atraso | ✅ | só o futuro é limitado (`timestamp <= request.time + 5 min`) |
| 7.4 | logoff automático (origem `auto_logoff_on_login`) | ✅ | `acao 'logoff'`; `origem in origensDispositivo()` |
| 7.4a | [I3] origem `agente_v2` | ✅ | `origensDispositivo()` = `quiosque_v2`, `auto_logoff_on_login`, `agente_v2` |
| 7.4b | [I3] origem `painel_web`, `script_desktop`, vazia ou ausente | ❌ | idem |
| 7.5 | `equipamento_id` de outro equipamento | ❌ | `meuDispositivo().equipamento_id == d.equipamento_id` |
| 7.6 | `equipamento_id` vazio | ❌ | `d.equipamento_id.size() > 0` |
| 7.7 | `dispositivo_uid` falso | ❌ | `d.dispositivo_uid == request.auth.uid` |
| 7.8 | ação "ativacao" | ❌ | lista de ações |
| 7.9 | timestamp +10 min | ❌ | `timestamp <= request.time + duration.value(5,'m')` |
| 7.10 | timestamp +3 min | ✅ | idem |
| 7.11 | `registrado_em` com o horário do cliente | ❌ | `d.registrado_em == request.time` (só com serverTimestamp/REQUEST_TIME) |
| 7.12 | sem `registrado_em` | ❌ | `hasAll(['dispositivo_uid','registrado_em'])` |
| 7.13 | campo desconhecido | ❌ | `hasOnly(camposMovDispositivo())` |
| 7.14 | `usuario_nome` com 101 caracteres | ❌ | `movBaseValida()`: `textoOk(...,100)` |
| 7.15 | timestamp como texto | ❌ | `d.timestamp is timestamp` |
| 7.16 | pendente registra | ❌ | `dispositivoAprovado()`; caminho legado: `dispositivo_uid` presente e legado desligado |
| 7.17 | revogado registra | ❌ | idem |
| 7.18 | id `id.com.ponto` | ❌ | `idSeguro(movId)` |
| 7.19 | reenvio do mesmo id com dados diferentes | ❌ | o documento já existe, então vira update, que só aceita `equipamento_id`/`observacoes` com `canEditAssets` |
| 7.20 | dispositivo lê, altera ou apaga | ❌ | read `ativo()`; update `pode('canEditAssets')`; delete `false` |
| 7.21 | `canMove`: logoff do equipamentos.js | ✅ | `movPainelValida()` (`hasOnly(camposMovBase())`, `timestamp == request.time`) + `pode('canMove')` |
| 7.22 | editor: `registrarMovimentacao('ativacao')` | ✅ | idem + `pode('canEditAssets')` |
| 7.23 | `canMove`: `inicio_uso` de periférico | ✅ | idem |
| 7.24 | ativo sem permissão cria | ❌ | `pode()` falso; legado desligado |
| 7.25 | painel com timestamp retroativo | ❌ | `movPainelValida()`: `timestamp == request.time` |
| 7.26 | painel com `dispositivo_uid` | ❌ | `hasOnly(camposMovBase())`; `contaDispositivo()` falso; `movLegadaValida()` barra `dispositivo_uid` |
| 7.27 | ativo lê (dashboard) | ✅ | read `ativo()` |
| 7.28 | editor altera `acao` ou `timestamp` | ❌ | update `alterados().hasOnly(['equipamento_id','observacoes'])` |
| 7.29 | `canMove` altera | ❌ | `pode('canEditAssets')` |
| 7.30 | admin apaga | ❌ | delete `false` |

### 8. Configurações
| # | Caso | Esperado | Regra responsável |
|---|------|----------|-------------------|
| 8.1 | sem login lê `versao_desktop` e `versao_quiosque` ✅; `seguranca` ❌ (A2-14) | ✅/❌ | get `matches('^versao_...')`; `seguranca` só `isAdmin()` |
| 8.2 | `agente`: dispositivo ✅, ativo ✅, sem login ❌, inativo ❌ | ✅/❌ | `configId == 'agente' && (contaDispositivo() \|\| ativo())` |
| 8.3 | documento `secreta` ou listar a coleção | ❌ | não há regra de list; o id não se encaixa |
| 8.4 | gravar `versao_*` (admin ou sem login) | ❌ | create/update só para `seguranca`/`agente` |
| 8.5 | admin grava `modo_legado` com auditoria ✅; valor texto ❌; campo extra ❌ | ✅/❌ | `segurancaValida()` + `isAdmin()` |
| 8.6 | editor, dispositivo ou sem login grava `seguranca` | ❌ | `isAdmin()` |
| 8.7 | admin apaga `seguranca` | ❌ | não há `allow delete` |
| 8.8 | `agente` válido ✅; heartbeat 2 ❌; dispositivo grava ❌ | ✅/❌ | `agenteValido()` (≥5) + `isAdmin()` |

### 9. Modo legado
| # | Caso | Esperado | Regra responsável |
|---|------|----------|-------------------|
| 9.1 | desligado: consulta por MAC | ❌ | read: `legado()` falso |
| 9.2 | desligado: GET por id | ❌ | idem |
| 9.3 | desligado: auto-cadastro do equipamento | ❌ | create `createLegadoValido() && legado()` |
| 9.4 | desligado: PATCH de uso com `nome` | ❌ | `updateLegadoValido() && legado()` |
| 9.5 | desligado: movimentação | ❌ | `movLegadaValida() && legado()` |
| 9.6 | sem o doc `seguranca`: leitura e movimentação | ❌ | `legado()` = `exists(...) && ...` (falha fechada) |
| 9.7 | `versao_desktop` legível (legado ligado ou não) | ✅ | get `versao_*` |
| 9.8 | ligado: consulta por MAC e por `nome_pc` | ✅ | read `\|\| legado()` |
| 9.9 | ligado: auto-cadastro (payload do login_screen.py) | ✅ | `createLegadoValido()` |
| 9.10 | ligado: PATCH de 6 campos com `nome` | ✅ | `updateLegadoValido()` (`camposDoClienteLegado()` inclui `nome`) |
| 9.11 | ligado: PATCH só de MAC + `data_atualizacao` | ✅ | idem |
| 9.12 | ligado: login, ativacao, login_offline, bypass e `equipamento_id` vazio | ✅ | `movLegadaValida()` (validação de antes da v2; origem/ação não reservadas) |
| 9.13 | ligado: main.py do tablet (consulta, registro, PATCH, `login_android`) | ✅ | idem |
| 9.14 | ligado: legado grava `device_uid` | ❌ | `hasOnly` do create / `camposDoClienteLegado()` |
| 9.15 | ligado: `observacoes` ou "Em Manutenção" | ❌ | `camposDoClienteLegado()` / `valoresUsoOk()` |
| 9.16 | ligado: movimentação com `dispositivo_uid` ou `registrado_em` | ❌ | `movLegadaValida()`: `hasOnly(camposMovBase())` |
| 9.16a | [A9] ligado: campo fora da lista (500 KB) | ❌ | idem |
| 9.16b | [A9] ligado: timestamp no ano 2999 ou +10 min ❌; +3 min ✅ | ❌/✅ | `timestamp <= request.time + 5 min` |
| 9.17 | ligado: lê movimentações, manutenções, usuários ou dispositivos | ❌ | nessas coleções não há caminho `legado()` |
| 9.18 | ligado: apaga equipamento | ❌ | delete `pode('canEditAssets')` |
| 9.19 | ligado: caminhos autenticados continuam funcionando | ✅ | os caminhos autenticados são avaliados antes de `legado()` |
| 9.20 | admin desliga no painel e o Python para de funcionar | ✅ depois ❌ | `segurancaValida()` + `isAdmin()`; depois `legado()` falso |

### 10. Manutenções, periféricos e coleções desconhecidas
| # | Caso | Esperado | Regra responsável |
|---|------|----------|-------------------|
| 10.1 | editor cria, edita e exclui manutenção | ✅ | `manutencoes` write `pode('canEditAssets')` |
| 10.2 | ativo lê ✅ / cria ❌ | ✅/❌ | read `ativo()`; write `pode('canEditAssets')` |
| 10.3 | `canMove` inicia/finaliza uso de periférico ✅; altera `nome` ❌; exclui ❌ | ✅/❌ | `perifericos` update (lista de campos + `usoPerifericoOk()` + `pode('canMove')`); delete `pode('canEditAssets')` |
| 10.3a | [A10] `canMove`: status fora da lista, texto > 100, texto com número, data como texto, flag não-bool | ❌ | `usoPerifericoOk()` (status ∈ Em Uso/Em Estoque/Em Manutenção) |
| 10.4 | editor cadastra periférico | ✅ | create `pode('canEditAssets')` |
| 10.5 | coleção desconhecida (admin ou dispositivo) | ❌ | catch-all `match /{path=**}` com `false` e nenhuma outra regra |

### 11. Auditoria 2 (16/11/2026)
| # | Caso | Esperado | Regra responsável |
|---|------|----------|-------------------|
| 11.1 | (A2-01) perfil de auto-cadastro antigo `isActive:true` **sem** `liberado_v2` lê movimentações | ❌ | `liberado()`: `liberado_v2 == true` |
| 11.2 | (A2-06) perfil liberado, mas e-mail do token ≠ `emailLower` ❌; e-mail certo ✅ | ❌/✅ | `liberado()`: `emailLower == emailToken()` |
| 11.3 | usuário grava `liberado_v2` no próprio perfil (ativo, inativo ou antigo) | ❌ | `camposPerfilProprio()` não tem `liberado_v2`/`isActive` |
| 11.4 | role admin `isActive:true` sem `liberado_v2` lista usuários / lê equipamentos | ❌ | `isAdmin()` → `liberado()` |
| 11.5 | `liberado_v2:true` com `isActive:false` (`u-inativo`) | ❌ | `liberado()` |
| 11.6 | perfil sem `emailLower` (mesmo `isActive` + `liberado_v2`) | ❌ | `liberado()`: `get('emailLower','') == emailToken()` |
| 11.7 | e-mail do token com maiúsculas confere com `emailLower` | ✅ | `emailToken()` usa `.lower()` |
| 11.8 | admin liga o toggle (usuarios.js: `isActive` + `liberado_v2`) num perfil antigo → passa a ser ativo | ✅ | `tiposPerfilAdminMudadosOk()` |
| 11.9 | admin grava `liberado_v2` não-booleano (create/update) | ❌ | `boolOk(d,'liberado_v2')` |
| 11.10 | admin principal sem perfil lista usuários; grava `liberado_v2`/`emailLower` no próprio perfil antigo | ✅ | `emailAdmin()` |
| 11.11 | (A2-03) pendente com anterior há 10 min ❌; há > 6 h ✅ | ❌/✅ | `heartbeatNoRitmo()`: pendente → 6 h |
| 11.12 | (A2-03) revogado escreve no próprio doc (sem ou com `ultimo_contato` antigo) | ❌ | `heartbeatNoRitmo()`: `st in ['aprovado','pendente']` |
| 11.13 | (A2-03) aprovado: 60 s ✅; segundo em < 60 s ❌ | ✅/❌ | `heartbeatNoRitmo()`: aprovado → 60 s |
| 11.14 | (A2-05) registro com `codigo` = 6 primeiros do uid ✅; código de outro uid ❌; `'.*'` ❌ | ✅/❌ | `codigoDispositivoOk()` (formato antes do regex) |
| 11.15 | (A2-05) sem `codigo`, minúsculo, 5 ou 7 caracteres, número | ❌ | idem |
| 11.16 | (A2-05) dispositivo ou TI alteram `codigo` depois | ❌ | `codigo` só em `camposDispositivoCreate()` |
| 11.17 | (A2-05) busca `status == pendente && codigo == X` (`limit 10`, sem orderBy): editor ✅ (acha o doc); só ativo ❌ | ✅/❌ | list `pode('canMove') \|\| pode('canEditAssets')` (índices simples) |
| 11.18 | (A2-08) legado com origem `quiosque_v2`/`agente_v2`/`painel_web` ou ação `dispositivo_aprovado`/`dispositivo_revogado` | ❌ | `movLegadaValida()`: `origensReservadas()` / `acoesReservadas()` |
| 11.19 | (A2-08) payloads reais do Python (`script_desktop`, `script_lite_win7`, `auto_logoff_on_login`) | ✅ | idem (essas origens não são reservadas) |
| 11.20 | (A2-13) aprovar apontando para equipamento livre (sem `device_uid`) ou de outro dispositivo | ❌ | `dadosTIValidos()`: `getAfter(...).device_uid == uid` |
| 11.21 | (A2-13) aprovar no mesmo batch que grava `device_uid` (existente ou criado no batch) | ✅ | idem (`getAfter` vê o batch) |
| 11.22 | (A2-13) aprovar com equipamento inexistente ou id com `/` | ❌ | `idSeguro()` + `getAfter` de doc inexistente |
| 11.23 | (A2-13) reaprovar revogado (equipamento aponta para ele) | ✅ | idem |
| 11.24 | (A2-13) TI volta aprovado/revogado para pendente | ❌ | `dadosTIValidos()`: proibido sair de aprovado/revogado para pendente |
| 11.25 | (A2-13) TI grava `observacoes` num aprovado consistente | ✅ | idem |
| 11.26 | (A2-14) sem login, anônimo, editor e ativo leem `seguranca` ❌; admin (perfil e principal) ✅; `legado()` continua funcionando | ❌/✅ | get `configId == 'seguranca' && isAdmin()`; `legado()` lê o doc nas regras sem depender da permissão |
| 11.27 | regressão: GET de movimentação inexistente pelo dispositivo | ❌ | `resource.data` nulo (o cliente trata 403 como "não gravado") |
| 11.28 | regressão: mescla reaponta movimentação de dispositivo | ✅ | update de `movimentacoes` (`observacoes` ≤ 2000) |
| 11.29 | (A2-12) login manual em batch (uso + movimentação) ✅; batch com movimentação inválida falha inteiro e o equipamento não muda | ✅/❌ | `updateUsoValido()` + `movPainelValida()`; batch é atômico |
| 11.30 | (A2-12) cadastro de equipamento + `ativacao` no mesmo batch | ✅ | create `pode('canEditAssets')` + `movPainelValida()` |

## Custo em leituras (plano Spark)
| Operação | Leituras extras nas regras |
|----------|----------------------------|
| Dispositivo lê o próprio equipamento (monitor, a cada 120 s) | 0 |
| Heartbeat do dispositivo (aprovado: no máximo 1 a cada 60 s; pendente: 1 a cada 6 h; revogado: nenhum) | 0 |
| TI aprova dispositivo (A2-13) | 1 a mais (`getAfter(equipamentos/{equipamento_id})`); revogar não lê |
| Busca de pendente pelo código (painel) | leitura normal dos docs retornados (≤ 10) |
| Movimentação do dispositivo | 1 (`dispositivos/{uid}`) |
| Update do equipamento pelo dispositivo (status aprovado + `equipamento_id` = o mesmo doc) | 1 (o mesmo doc; num commit junto com a movimentação deve ser cobrado uma vez — confirmar no emulador/console) |
| Localização | 1 |
| Qualquer operação do painel | 1 (perfil; `exists`+`get` do mesmo doc = 1) |
| Cliente legado | 1 (`configuracoes/seguranca`) |
