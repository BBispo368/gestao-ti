# Checklist de migração — regras v2 + painel (auditorias 1 e 2)

Ordem segura. Não pule etapas: as regras novas **negam** o que antes era permitido
(perfil sem `isActive`/`liberado_v2`/`emailLower` certo, auto-cadastro, admin com e-mail não verificado,
dispositivo sem REQUEST_TIME ou sem `codigo`).

Princípio (auditoria 2): **a janela do modo legado deve ser a mais curta possível**. Enquanto `modo_legado`
estiver `true`, qualquer pessoa na internet consegue ler equipamentos e gravar movimentações/uso como o
cliente Python antigo. Planeje a migração dos PCs/tablets para desligar o legado em dias, não meses.

## A. Antes do deploy (console do Firebase / Google Cloud)

1. **Conta do admin (Authentication → Users)**
   - Confirme que `t.i@bombasdieselbomdespacho.com.br` existe e pertence à TI (se houver outra conta com esse
     e-mail criada por terceiro, apague-a).
   - Verifique o e-mail dessa conta (envie o link de verificação e clique). Sem `email_verified`, o e-mail
     **deixa de ser admin** nas regras novas.
   - Anote o UID dela.

2. **Firestore → `usuarios`** (revisar documento por documento — A2-01/A2-07)
   As regras novas só consideram ativo o perfil com **`isActive: true` E `liberado_v2: true` E
   `emailLower` = e-mail da conta** (minúsculo). As regras antigas deixavam qualquer pessoa se
   auto-cadastrar com `isActive:true`; por isso `isActive:true` sozinho não vale mais nada.
   Para **cada** documento:
   1. No console **Authentication → Users**, procure a conta pelo e-mail que você conhece da pessoa
      (não pelo que está escrito no documento) e confira que ela é de quem deveria ser.
   2. Pegue o **UID dessa conta no Authentication**. **Nunca** use o campo `uid` de dentro do documento
      (A2-07): ele foi gravado pelo próprio cliente nas regras antigas e pode apontar para outra pessoa.
   3. O id do documento precisa ser esse UID. Se não for: crie `usuarios/<UID do console>` com os dados
      conferidos e apague o antigo (o caminho "achar perfil pelo e-mail" foi removido).
   4. Grave `emailLower` = e-mail da conta em minúsculas (e `email`), `isActive: true`, **`liberado_v2: true`**
      e confira `role` (`user`/`admin`), `canMove`, `canEditAssets` (booleanos).
   - `liberado_v2: true` **só** nos perfis conferidos um a um assim. Não faça isso em lote/script.
   - Perfil desconhecido, de e-mail de fora da empresa ou sem conta correspondente no Authentication:
     apague (ou `isActive:false`) e, se for o caso, apague também a conta no Authentication.
   - Alternativa pelo painel (depois do deploy): em **Usuários**, perfis antigos aparecem como inativos com o
     selo "conferir"; ligar o switch "Ativo" grava `isActive` + `liberado_v2`. Faça isso só depois de conferir
     a conta no Authentication como acima.

3. **Firestore → `configuracoes/seguranca`**: crie `{ modo_legado: true }` (booleano). Sem esse documento o
   legado fica desligado e os clientes Python/tablet param na hora.

4. **Authentication → Sign-in method → Anônimo: NÃO habilite ainda** (A2-02). Com as regras antigas no ar,
   uma conta anônima é tratada como usuário logado e poderia criar perfil/ler dados. O provedor Anônimo só
   é ligado no passo 10a, **depois** de publicar as regras novas.

5. **Google Cloud → APIs e serviços → Credenciais → API key do projeto**
   - Restrinja a chave às APIs: **Identity Toolkit API**, **Token Service API**, **Cloud Firestore API**.
   - (Opcional) restrição de referenciador HTTP só funciona para o painel; os quiosques usam a mesma chave
     via REST, então **não** restrinja por referenciador se for a mesma chave.

6. **Authentication → Settings → User actions**: ligue a **proteção contra enumeração de e-mail**.
   **NÃO desligue "Enable create (sign-up)"** (A2-11): essa opção provavelmente também bloqueia o
   `accounts:signUp` que os PCs usam para criar a conta **anônima** (quiosque/agente param de se registrar).
   Quem criar uma conta e-mail/senha por conta própria não ganha nada: sem perfil liberado pelo admin
   (`liberado_v2` + `emailLower`) as regras negam tudo. Se quiser testar essa opção, faça num **projeto
   Firebase separado**, nunca no de produção.

7. **Repositório**
   - `git remote -v` e `.git/config`: se a URL do remote tiver usuário/token embutido, remova
     (`git remote set-url origin https://github.com/...`).
   - Se um token já esteve no `.git/config` ou em algum commit, **revogue e gere outro** no provedor.
   - O `firebase.json` novo não publica mais `.git/`, `public/` nem pastas ocultas — confira antes do deploy:
     `firebase hosting:channel:deploy teste` ou a lista do `firebase-tools` (ver item C).

8. **Testes**: na máquina com Java, `cd tests/rules && npm install && npm test` (234 casos). Só siga com tudo verde.

8a. **Quiosque/agente v2 (desktop/)** — antes de instalar qualquer PC com as regras novas, confirme que o
   registro (`dispositivos/{uid}`) envia **`codigo`** = 6 primeiros caracteres do uid em maiúsculas (o mesmo
   texto "Código do dispositivo" da tela). Sem esse campo as regras novas recusam o registro (A2-05). E que
   o 403 do heartbeat é tolerado: pendente só grava a cada 6 h e revogado nunca (A2-03).

## B. Deploy (regras + hosting juntos)

9. Publique **regras e hosting no mesmo comando**: `firebase deploy --only firestore:rules,hosting`.
   (O auth.js novo e as regras novas dependem um do outro: perfil por UID, sem auto-cadastro, `liberado_v2`.)
10. Logo depois, entre no painel com a conta `t.i@` e com um usuário comum já ativo: os dois devem entrar.
    Usuário sem perfil deve ver "Seu acesso aguarda liberação da TI. Informe este código ao administrador: <uid>";
    cadastre-o em **Usuários** pelo UID e peça para entrar de novo. Usuário com perfil antigo não conferido
    (sem `liberado_v2`) ou com `emailLower` diferente do e-mail da conta vê a mesma mensagem.
10a. **Agora** (regras novas já publicadas e conferidas no passo 10) habilite **Authentication → Sign-in method
    → Anônimo** (A2-02). Logo em seguida, revise `usuarios` de novo procurando documentos **sem `email`/
    `emailLower`** (o painel mostra o selo "sem e-mail"): podem ter sido criados por uma conta anônima numa
    janela em que as regras antigas ainda valiam. Apague-os.

## C. Conferências pós-deploy

11. Abra `https://<site>/.git/config` e `https://<site>/public/index.html`: devem dar 404.
12. Cabeçalhos (DevTools → Network): `X-Frame-Options: DENY`, `X-Content-Type-Options: nosniff`,
    `Referrer-Policy`, `Permissions-Policy: geolocation=(), camera=(), microphone=()`,
    `Content-Security-Policy: frame-ancestors 'none'; object-src 'none'; base-uri 'self'; form-action 'self'`
    e, nos `.html`/`.js`, `Cache-Control: no-cache` (sem isso o navegador pode continuar com o auth.js antigo
    depois do deploy).
13. Em **Movimentações**, filtros de data funcionando (a lista traz no máximo 500 por vez).

## D. Piloto (1 a 3 PCs)

14. Instale o quiosque/agente v2 **já ajustado** para: `ultimo_contato` e `criado_em` como REQUEST_TIME,
    campo `codigo` no registro, heartbeat no máximo 1 a cada 60 s por dispositivo aprovado (quiosque + agente
    somados; pendente 1 a cada 6 h; revogado nenhum), `origem` ∈ `quiosque_v2`, `auto_logoff_on_login`,
    `agente_v2`, e o texto "Código do dispositivo: XXXXXX" na tela.
15. Em **Dispositivos**, aprove cada PC digitando o código lido **na tela do PC** (o painel não mostra mais o
    código esperado — A2-04). Se o PC não aparecer entre os 50 pendentes listados, use **"Buscar pendente pelo
    código"**. Desconfie de pendentes duplicados (mesmo MAC/hostname): apague os que não forem do PC.
    Se precisar mesclar equipamentos, o duplicado não pode ter dispositivo vinculado (revogue antes).
16. Valide login, logoff, auto-logoff, bypass, fila offline e localização; confira o selo "dispositivo" nas
    movimentações e o consumo no console (Firestore → Uso).
17. Use "Limpar pendentes antigos" (admin) se aparecerem registros pendentes que não são de PCs reais.

## E. Desligar o legado

18. Com todos os PCs e tablets migrados (nenhuma movimentação nova com origem `script_desktop`,
    `script_offline`, `script_lite_win7` ou `android_app` por alguns dias), desligue **Modo legado** em Dispositivos
    (grava `modo_legado:false`). Não apague o documento `seguranca`.
19. Revise `usuarios` mais uma vez e remova contas do Authentication que não usam mais o painel.

## Reversão
- **Prefira corrigir para frente**: um problema pontual (um perfil sem `liberado_v2`, um PC que não registra)
  se resolve gravando o campo certo ou publicando um ajuste pequeno nas regras — não voltando tudo.
- Se for mesmo preciso reverter as regras: **primeiro desligue o provedor Anônimo** (Authentication →
  Sign-in method), depois republique a versão anterior pelo histórico do console (Firestore → Regras).
  As regras antigas tratam conta anônima como usuário logado; com o provedor ligado, qualquer um criaria
  uma conta anônima e ganharia acesso. Os PCs v2 param até as regras novas voltarem (esperado).
- Hosting: `firebase hosting:rollback` ou "Reverter" no console. Reverter regras e hosting **juntos**.
- Depois de qualquer reversão, revise `usuarios` (perfis criados no período) antes de publicar de novo.
