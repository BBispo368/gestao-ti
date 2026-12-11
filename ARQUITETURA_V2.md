# Arquitetura v2 — Inventário TI (Bombas Diesel Bom Despacho)

> **Atualizado em 16/11/2026: em caso de divergência, valem `firestore.rules` e o código; mudanças pós-auditoria:**
> - **Perfil do painel:** ativo só com `isActive == true` **e** `liberado_v2 == true` **e** `emailLower` == e-mail
>   do token (minúsculo) — função `liberado()`; `isAdmin()` por role e `ativo()` usam `liberado()`. Admin
>   principal por e-mail verificado continua admin. `liberado_v2` só o admin grava (cadastro/toggle em
>   usuarios.js; conferência manual na MIGRACAO_CHECKLIST.md). Perfis sem `isActive` = inativos.
> - **Sem auto-cadastro:** o perfil é sempre `usuarios/{uid}`, criado só pelo admin (ou pelo admin principal no
>   1º login). Não existe mais a busca de perfil por e-mail. (Substitui o §5 sobre auto-cadastro com `isActive:false`.)
> - **Código do dispositivo:** o registro grava `codigo` (6 primeiros caracteres do uid em maiúsculas, conferido
>   pela regra; obrigatório; imutável). O painel não mostra o código esperado; aprova comparando o digitado e
>   busca pendente por `status_aprovacao == 'pendente' && codigo == X`. Aprovado exige
>   `equipamentos/{equipamento_id}.device_uid == uid` (getAfter) e não volta para `pendente`.
> - **Heartbeat:** escrita do dispositivo no próprio doc no máximo a cada **60 s se aprovado**, **6 h se pendente**,
>   **nunca se revogado** (403 tolerado pelo cliente).
> - **Origens:** o cliente legado (sem login) não pode usar `origem` `quiosque_v2`/`agente_v2`/`painel_web` nem
>   `acao` `dispositivo_aprovado`/`dispositivo_revogado` (`auto_logoff_on_login` continua aceita: o Python usa).
> - **Leituras:** `dispositivos/*` só para `canMove`/`canEditAssets`/admin (e o próprio dispositivo);
>   `configuracoes/seguranca` só admin (não é mais pública; `legado()` nas regras continua lendo o doc).

Contrato único para todas as partes (regras, desktop, agente, painel). Qualquer divergência entre partes = bug.
Idioma do código/UI: português (nomes de campos já existentes mantidos).

## 0. Restrições fixas
- Firebase plano **Spark (gratuito)**. Proibido: Cloud Functions, qualquer recurso pago. Cotas/dia: 50.000 leituras,
  20.000 gravações. Cada `get()`/`exists()` dentro de regra conta como leitura.
- Notebooks/desktops: Windows 7 SP1, 10 e 11. Desktop em **C# 5 + .NET Framework 4.8** (vem no Win10/11; Win7 SP1
  instala o 4.8 offline). Código precisa compilar com o `csc.exe` que já vem no Windows
  (`C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe`, C# 5) **e** com `mcs -langversion:5` aqui.
  Logo: sem `$"..."`, sem `?.`, sem `nameof`, sem membros com `=>`, sem inicializador de auto-propriedade,
  sem `async/await` com tipos que o 4.0 csc não tenha (async é C# 5 — permitido, mas preferir threads simples).
  Sem NuGet. JSON via `System.Web.Script.Serialization.JavaScriptSerializer` (System.Web.Extensions.dll).
- TLS: `ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072;` (TLS 1.2) no início de todo processo.
- Válvulas de escape do quiosque são requisito: (a) sem internet o PC é liberado e tudo vai para a fila offline;
  (b) 10 cliques no título em até 2 s cada (contador zera após 2 s sem clique) encerram o quiosque, e isso gera
  movimentação `bypass` (fila offline + tentativa de envio de até 4 s). Sem PIN.
- Nada é publicado em produção por nós: regras não são deployadas, Firebase não é tocado. Só arquivos.

## 1. Identidade de dispositivo (substitui o acesso sem login)
- Cada máquina tem uma conta **anônima** do Firebase Auth (REST, grátis no Spark):
  - criar: `POST https://identitytoolkit.googleapis.com/v1/accounts:signUp?key=API_KEY` body `{"returnSecureToken":true}`
    → `idToken`, `refreshToken`, `localId` (= uid).
  - renovar: `POST https://securetoken.googleapis.com/v1/token?key=API_KEY` form `grant_type=refresh_token&refresh_token=...`
    → `id_token`, `refresh_token`, `user_id`, `expires_in`. Renovar quando faltar < 5 min.
  - toda chamada Firestore: header `Authorization: Bearer <idToken>`.
- Arquivo `C:\ProgramData\AcessoTI\identidade.dat` = JSON {uid, refreshToken} cifrado com DPAPI
  `ProtectedData.Protect(..., entropia fixa "AcessoTI.v2", DataProtectionScope.LocalMachine)`.
  Criação protegida por Mutex nomeado `Global\AcessoTI_Identidade` (quiosque e agente compartilham a mesma identidade).
  Se o arquivo não decifra (copiado de outra máquina) → criar identidade nova.
- Registro: com identidade nova, cliente cria `dispositivos/{uid}` (ver §2) com `status_aprovacao:"pendente"`.
  A TI aprova no painel e vincula a um equipamento. Até aprovar, o quiosque funciona como offline (libera e enfileira).
- API key e projectId: `gestao-ti-bd`, chave pública já usada no projeto (é identificador público, não segredo).
  Ficam em `Config.cs`, nunca em log.

## 2. Modelo Firestore
### `dispositivos/{uid}` (uid = conta anônima)
Campos que o **próprio dispositivo** cria/atualiza:
`tipo` ("notebook"|"desktop"), `hostname` (≤80), `mac_address` (≤64), `sistema` (≤120), `versao_quiosque` (≤20),
`versao_agente` (≤20), `ultimo_contato` (timestamp), `criado_em` (timestamp, só no create), `ip_local` (≤64),
`usuario_windows` (≤100), `disco_livre_gb` (number), `disco_total_gb` (number), `ram_livre_mb` (number),
`ram_total_mb` (number), `uptime_horas` (number), `bateria_pct` (number, -1 = sem bateria),
`diagnostico_ativo` (bool), `diagnostico_processos` (lista ≤10 strings ≤60), `rustdesk_id` (≤32),
`remoto_bloqueado` (bool), `localizacao_disponivel` (bool).
Campos **só da TI** (admin/canEditAssets): `status_aprovacao` ("pendente"|"aprovado"|"revogado"),
`equipamento_id` (≤64), `aprovado_por` (≤120), `aprovado_em` (timestamp), `observacoes` (≤500).
- create pelo dispositivo: id == uid, `status_aprovacao=="pendente"`, sem campos da TI, só campos da lista.
- update pelo dispositivo: só campos do dispositivo (nunca `status_aprovacao`, `equipamento_id`, `aprovado_*`, `observacoes`, `criado_em`).
- leitura: o próprio dispositivo; painel `ativo()`.
- delete: admin.

### `dispositivos/{uid}/localizacoes/{id}` — dado sensível (LGPD)
Campos: `lat` (-90..90), `lon` (-180..180), `precisao_m` (number ≥0), `fonte` ("gps"|"windows"), `quando` (timestamp).
- id `atual` = última posição (sobrescrita); demais ids = histórico (id gerado pelo cliente, `^[A-Za-z0-9_-]{1,64}$`).
- escrita: só o próprio dispositivo **aprovado** (1 `get()` em `dispositivos/{uid}`), só esses 5 campos.
- leitura: **somente** `isAdmin()` ou `pode('canEditAssets')`. Nunca usuários só `ativo()`.
- histórico não pode ser alterado/apagado pelo dispositivo (create apenas; `atual` aceita create+update).
- Cliente grava ponto quando: moveu > 200 m desde o último, ou passou 60 min. Offline → fila.

### `equipamentos/{id}` (existente) — novo campo `device_uid` (só a TI grava, no aprovar/revogar)
- Dispositivo (`device_uid == request.auth.uid`): lê o doc por id; update só nos campos de uso:
  `status` ("Em Uso"|"Em Estoque"), `usuario_atual`, `setor_atual`, `data_ultima_ativacao`, `mac_address`, `data_atualizacao`.
  **Nunca `nome`** (o Python antigo sobrescrevia `nome` com "NOVO: host" a cada login — bug, não repetir).
- Dispositivo não cria equipamento (no modo novo). A TI cria/vincula no painel.

### `movimentacoes/{id}` (existente)
- Criação pelo dispositivo: aprovado (`get(dispositivos/uid).status_aprovacao=="aprovado"`), `equipamento_id` igual ao do
  dispositivo, `dispositivo_uid == request.auth.uid`, `acao` ∈ {login, logoff, login_offline, bypass, auto_logoff},
  `timestamp` não mais que 5 min no futuro, `registrado_em == request.time` (transform REQUEST_TIME), campos e tamanhos
  como as regras atuais (+ `dispositivo_uid` ≤128, `registrado_em`). ≤16 campos. id `^[A-Za-z0-9_-]{1,64}$`.
- Cliente usa id próprio (GUID sem hífens) ⇒ reenvio da fila é idempotente (409/ALREADY_EXISTS = sucesso).
- Painel continua criando como hoje (`pode('canMove')||pode('canEditAssets')`).

### `configuracoes/*`
- `versao_quiosque`, `versao_agente`: {versao, url_download (https obrigatório), sha256 (hex), assinatura (base64
  RSA-PKCS#1 v1.5 SHA-256 sobre os bytes do arquivo)}. Leitura pública, escrita só pelo console (como hoje).
- `seguranca`: {modo_legado: bool}. Leitura pública; escrita `isAdmin()`.
- `agente`: {processos_diagnostico: [nomes de processo sem .exe, minúsculo], bloquear_remoto_em_diagnostico: bool,
  intervalo_heartbeat_min: number (mín 5)}. Leitura: qualquer autenticado; escrita `isAdmin()`.
- `versao_desktop` (antigo, Python) continua existindo para os clientes legados.

### Modo legado (transição)
`legado()` = `exists(/configuracoes/seguranca) && get(/configuracoes/seguranca).data.get('modo_legado', false) == true`.
Enquanto true, as permissões **sem login** das regras atuais (AcessoTI Python + app Kivy do tablet) continuam valendo.
Ordem de avaliação: testar caminhos autenticados antes de `legado()` (economiza leitura). Ao terminar a migração,
a TI desliga no painel → acesso sem login fecha.

### Contas do painel
- `contaPainel()` = logado e `request.auth.token.firebase.sign_in_provider == 'password'`. Contas anônimas
  **nunca** são painel: não leem `usuarios`, não criam perfil, não são `ativo()`.
- Perfil criado por auto-cadastro nasce `isActive:false` (a regra obriga). Perfis antigos sem `isActive` seguem ativos.
  (Hoje qualquer pessoa que se cadastra vira `ativo()` e lê movimentações/manutenções — corrigir.)

## 3. Desktop — estrutura em `desktop/`
```
desktop/
  Comum/        Config.cs Log.cs Json.cs Http.cs (interface IHttp + implementação WebRequest) Identidade.cs
                Firestore.cs (encode/decode de valores, get/patch(updateMask)/commit/createDocument)
                FilaOffline.cs Mac.cs SistemaInfo.cs Assinatura.cs Versao.cs Localizacao.cs
  Quiosque/     Program.cs TelaQuiosque.cs (WinForms) LogicaQuiosque.cs (sem UI, testável)
  Agente/       Program.cs ServicoAgente.cs (ServiceBase) Telemetria.cs Diagnostico.cs RustDesk.cs Atualizador.cs
  Ferramentas/  AssinarAtualizacao.cs (gerar-chaves | assinar <arquivo>) 
  Testes/       Testes.cs (runner próprio, sem framework; IHttp falso)
  build.bat     (csc do Windows)   build.sh (mcs, aqui)   instalar.bat   desinstalar.bat   LEIAME.md
```
Saídas: `AcessoTI.exe` (WinExe), `AgenteTI.exe` (serviço), `AssinarAtualizacao.exe`, `Testes.exe`.

### Fila offline (compartilhada)
- Pasta `C:\ProgramData\AcessoTI\fila\`, um arquivo JSON por item (`<id>.json`), escrita atômica (tmp + File.Replace/Move).
  Um arquivo por item elimina corrupção da fila inteira. Limite 1000 itens (descarta os mais antigos de localização primeiro).
- Item: {id, tipo ("commit"|"localizacao"), criado_em, tentativas, writes (payload Firestore commit já montado,
  sem o nome do projeto resolvido? — montar no envio), dados}. Ver Firestore.cs.
- Drenagem: quiosque (ao abrir e a cada 5 min enquanto roda) e agente (a cada 5 min). Mutex `Global\AcessoTI_Fila`.
- Erros: rede/5xx/401 → mantém; 409 ALREADY_EXISTS → sucesso; 403 PERMISSION_DENIED → mantém se dispositivo ainda
  não aprovado, senão move para `fila\rejeitados\` (não reenvia para sempre); 400 → `rejeitados\`.

### Quiosque (paridade com `python/login_screen.py` + melhorias)
- Tela cheia, sempre no topo, não fecha (cancela FormClosing exceto liberação/bypass), prioridade BELOW_NORMAL.
- Splash "Verificando conexão..." até 5 s (TCP 8.8.8.8:53, 1.1.1.1:53) → online/offline.
- Campos Nome Completo / Setor, botão LIBERAR COMPUTADOR; offline: laranja "LIBERAR (OFFLINE)" + aviso.
- Pendente de aprovação: aviso discreto "Dispositivo aguardando aprovação da TI" e comportamento offline.
- Login online: se equipamento estava "Em Uso" por outra pessoa → movimentação `logoff` dela (origem `auto_logoff_on_login`);
  depois **um commit atômico** = update do equipamento (campos de uso) + create da movimentação `login`.
  Falhou → fila. Depois esconde a tela e continua rodando.
- Login offline: enfileira e esconde (não fecha — continua para drenar e monitorar quando a rede voltar).
- Monitor: enquanto logado e online, lê o equipamento a cada **120 s** (antes 30 s ⇒ 4x menos leituras);
  status ≠ "Em Uso" → volta a tela (bloqueia).
- Bypass: ver §0; após registrar, encerra o processo.
- Localização: `System.Device.Location.GeoCoordinateWatcher` (Win7+) **carregado por reflexão**
  (`Assembly.Load("System.Device, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089")`) porque o
  mono daqui não tem System.Device.dll; roda no quiosque (sessão do usuário),
  só se o Windows informar posição; grava `localizacao_disponivel`. Sem GPS/serviço → silencioso.
- Sem auto-update no quiosque (Program Files não é gravável pelo usuário) — quem atualiza é o agente.
- Logs em `C:\ProgramData\AcessoTI\logs\quiosque.log` (rotação 1 MB × 3), nunca token/refreshToken.

### Agente (serviço Windows `AgenteTI`, LocalSystem, início automático, recuperação: reiniciar)
- Heartbeat a cada `intervalo_heartbeat_min` (padrão 10): update de `dispositivos/{uid}` (campos do dispositivo).
- Diagnóstico: processos de `configuracoes/agente.processos_diagnostico`; `diagnostico_ativo`.
  Se `bloquear_remoto_em_diagnostico` e diagnóstico ativo → para o serviço `RustDesk` (se existir) e marca
  `remoto_bloqueado:true`; quando acabar o diagnóstico, religa (só se foi o agente que parou).
- RustDesk: lê o ID (best-effort) dos `RustDesk.toml`/`RustDesk2.toml` conhecidos; campo `rustdesk_id`.
- Drena a fila a cada 5 min. Cria a identidade se não existir (instalação).
- Atualizador (a cada 6 h): lê `configuracoes/versao_quiosque` e `versao_agente`; se versão maior: baixa (https,
  ≤ 50 MB), confere `MZ`, SHA-256 **e assinatura RSA** com `C:\Program Files\AcessoTI\chave_publica.xml`
  (sem chave → não atualiza). Troca: renomeia o .exe em uso para `.old`, grava o novo; quiosque vale no próximo logon;
  agente sai com código 1 e o SCM reinicia (recovery configurado no instalar.bat).
- Logs `C:\ProgramData\AcessoTI\logs\agente.log`.

### instalar.bat (como administrador)
Copia exes + `chave_publica.xml` para `C:\Program Files\AcessoTI\`; cria `C:\ProgramData\AcessoTI\` (+`fila`, `logs`)
com ACL: SYSTEM/Administradores total, Usuários modificar em `fila` e `logs`, Usuários leitura em `identidade.dat`;
`sc create AgenteTI start= auto`, `sc failure AgenteTI reset= 86400 actions= restart/60000/restart/60000/restart/60000`;
atalho do quiosque na pasta Inicializar comum (todos os usuários). Detecta e avisa se .NET 4.8 ausente.

## 4. Painel web
- `dispositivos.html` + `js/dispositivos.js`: lista (pendente/aprovado/revogado), online se `ultimo_contato` < 25 min,
  hostname, MAC, sistema, versões, usuário Windows, disco, RAM, bateria, selo "DIAGNÓSTICO" e "REMOTO BLOQUEADO",
  RustDesk ID com link `rustdesk://<id>`; aprovar (vincular a equipamento existente ou criar novo a partir de
  hostname/MAC) em **batch**: dispositivo (status aprovado, equipamento_id, aprovado_por, aprovado_em) +
  equipamento (`device_uid`, `mac_address`, `nome_pc`); revogar em batch (status revogado + `deleteField()` em
  `device_uid`); localização atual + histórico (últimos 50) só para admin/canEditAssets, com link OpenStreetMap;
  interruptor "Modo legado" (admin).
- Todo texto vindo do dispositivo é **não confiável** → sempre `esc()`/`jsArg()` de `js/utils.js`.
- Link "Dispositivos" no menu de todas as páginas. `movimentacoes.js`: selo para `bypass` (vermelho) e
  `auto_logoff_on_login`. `auth.js`: auto-cadastro não-admin com `isActive:false` + mensagem "aguardando liberação".
- `firebase.json` hosting.ignore: acrescentar `desktop/**`, `tests/**`, `scratch/**`, `*.md`.

## 5. Cota estimada (40 dispositivos)
Monitor 120 s × 10 h logado = 300 leituras/dia/disp → 12.000. Heartbeat 10 min × 24 h = 144 gravações/disp → 5.760.
Movimentações ~6/dia/disp (1 leitura de regra + 1 gravação cada). Localização ≤ 24 pontos/dia/disp com GPS.
Total ≈ 15–20 mil leituras e ≈ 8 mil gravações/dia: dentro do Spark com folga.
