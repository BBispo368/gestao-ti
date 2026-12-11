# Documentação do Projeto — Inventário TI

Versão: documentação automática gerada.

Objetivo: este documento descreve a estrutura do projeto, cada arquivo/pasta, responsabilidades, e as funções/rotinas principais para facilitar manutenção e evolução.

---

## Visão geral da estrutura

- `index.html` — Dashboard principal (front-end).
- `equipamentos.html` — Tela de gestão de equipamentos.
- `perifericos.html` — Tela de gestão de periféricos.
- `movimentacoes.html` — Tela de histórico / logs de movimentações.
- `manutencoes.html` — Tela de manutenções preventivas/corretivas.
- `css/style.css` — Estilos globais e componentes (modais, toasts, badges, etc.).
- `img/` — Imagens estáticas (logo, favicon, etc.).
- `js/` — Lógica front-end modulada (cada arquivo JS corresponde a uma página ou funcionalidade).
- `python/` — Scripts para versão desktop/tablet (Kivy) e utilitários de build.
- `firebase.json`, `firestore.rules`, `firestore.indexes.json` — configuração e regras do Firebase/Firestore.
- Vários scripts de build (`build_server.sh`, `build.bat`, `build-lite.bat`, `buildozer.spec`) para gerar APKs.

---

## Collections Firestore (conceito)

O sistema usa as coleções Firestore abaixo (nomes como aparecem no código):

- `equipamentos` — documentos que representam ativos (PCs, tablets, servidores). Campos principais:
  - `nome`, `patrimonio`, `num_serie`, `status` (`Em Uso` / `Em Estoque` / `Em Manutenção`),
  - `usuario_atual`, `setor_atual`, `nome_pc`, `mac_address`, `data_cadastro`, `data_ultima_ativacao`, `manutencao_preventiva` (objeto com `intervalo_dias`, `ultima_manutencao`, `proxima_manutencao`).

- `perifericos` — itens avulsos ou vinculados a equipamento. Campos principais:
  - `nome`, `marca`, `modelo`, `patrimonio`, `num_serie`, `status`, `equipamento_id` (foreign key opcional),
  - `usuario_atual`, `setor_atual`, `seguir_status_equipamento` (boolean: herdar status do equipamento), `observacoes`.

- `movimentacoes` — logs imutáveis de ações (login, logoff, ativacao, manutencao, etc.). Campos úteis:
  - `equipamento_id`, `equipamento_nome`, `usuario_nome`, `usuario_setor`, `acao`, `timestamp`, `origem`, `nome_pc`, `mac_address`, `observacoes`.

- `manutencoes` — registros de manutenções (preventiva/corretiva) com campos como `equipamento_id`, `tipo`, `status_manutencao`, `data_agendamento`, `data_execucao`, `descricao`, `observacoes`.

Observação: as regras de segurança (em `firestore.rules`) permitem leitura ampla e escrita controlada — revisar antes de produção.

---

## Front-end — páginas HTML

Cada página importa `js/auth.js` e o script JS específico da página (módulos ES).

- `index.html` (Dashboard)
  - Importa `js/dashboard.js`.
  - Mostra KPIs (total, em uso, em estoque, em manutenção), gráfico de status (Chart.js) e últimas movimentações.
  - `dashboard.js`: funções principais:
    - `loadEquipamentos()` — listener realtime para `equipamentos` e atualização de KPIs + alertas;
    - `loadMovimentacoes()` — listener realtime para `movimentacoes` (exibe últimas 8);
    - `initChart()` — inicializa / atualiza o gráfico Doughnut.

- `equipamentos.html` (Gestão de equipamentos)
  - Importa `js/equipamentos.js`.
  - Oferece CRUD de equipamentos, botões para iniciar / finalizar uso, mesclar equipamentos, exportar CSV.
  - `equipamentos.js`: responsabilidades principais:
    - CRUD (criar, editar, deletar) via `addDoc`, `updateDoc`, `deleteDoc`;
    - `abrirLoginManual(id)` — abre modal para iniciar uso manual preenchendo `usuario` e `setor`;
    - `finalizarUso(id)` — confirmar e finalizar uso (seta status `Em Estoque` e registra movimentação);
    - `registrarMovimentacao(equipId, acao, obs)` — utilitário para criar documentos em `movimentacoes`.

- `perifericos.html` (Gestão de periféricos)
  - Importa `js/perifericos.js`.
  - Permite cadastrar periféricos, vincular a equipamentos, e controlar se o periférico herda o status do equipamento.
  - Recursos adicionados:
    - Checkbox `Usar status do equipamento` (`fSeguirStatus`);
    - Botão `Iniciar Uso` que abre modal para coletar `usuario` e `setor` e marca `status: 'Em Uso'`;
    - Botão `Finalizar Uso` que limpa `usuario_atual`/`setor_atual` e define `status: 'Em Estoque'`.
  - `perifericos.js`: funções principais (resumo):
    - `carregarEquipamentos()` — popula `<select>` de vínculo;
    - `abrirModal(modo, dados)` / `fecharModal()` — modal de cadastro/edição;
    - `renderTabela(lista)` — monta linhas, mostra `usuario_atual` e `setor_atual` abaixo do vínculo;
    - `abrirLoginManualPeri(id)` — abre modal para iniciar uso de periférico;
    - `finalizarUsoPeri(id)` — finaliza uso com confirmação e registro em `movimentacoes`.

- `movimentacoes.html` (Histórico)
  - Importa `js/movimentacoes.js`.
  - Permite filtros (ação, setor, intervalo de datas), paginação e export CSV.
  - `movimentacoes.js` consolida logs com registros de manutenção, aplica filtros e renderiza tabela paginada.

- `manutencoes.html` (Manutenções)
  - Importa `js/manutencoes.js`.
  - CRUD de manutenções; ação rápida `concluirManutencao(id)` atualiza status e sincroniza status do equipamento.

---

## Principais arquivos JS (detalhes)

- `js/firebase-config.js` — inicializa Firebase App e exporta `db` (Firestore) e `auth` (Firebase Auth). Editar as chaves aqui quando necessário.

- `js/auth.js` — gerencia autenticação via Firebase Auth:
  - `checkAuth()` — onAuthStateChanged que redireciona para `login.html` se necessário;
  - `logout()` — desloga e redireciona;
  - `handleProfileUpdate(newName)` — atualiza `displayName` do usuário autenticado.

- `js/dashboard.js` — já descrito acima (gráficos, alertas, últimas movimentações).

- `js/equipamentos.js` — arquivo grande que contém:
  - variáveis de estado `todosEquipamentos`, `todosPerifericos`;
  - renderização da tabela e handlers de botões (iniciar/finalizar uso, mesclar, editar, excluir);
  - listeners realtime (`onSnapshot`) para `equipamentos` e `perifericos`.

- `js/perifericos.js` — descreve acima; atenção a flag `seguir_status_equipamento` que permite herdar status do equipamento ou manter status próprio.

- `js/manutencoes.js` — gerencia CRUD e sincronia com equipamentos (atualiza `equipamentos[].manutencao_preventiva` quando conclusão exigir).

- `js/movimentacoes.js` — consolida dados de `movimentacoes` e `manutencoes` para exibição e CSV.

---

## CSS e UI

- `css/style.css` — contém variáveis CSS (cores, bordas), estilos para:
  - layout principal (sidebar, header, cards), tabelas, badges;
  - modais (`.modal-overlay`, `.modal`) — o padrão é `display: flex;` com `.open` controlando `opacity` e `pointer-events`;
  - toasts em `#toast-container` e animações.

Recomendações: manter a classe `.modal-overlay` consistente entre páginas; evitar modais aninhados (pode travar o layout).

---

## Pasta `python/` (aplicativos nativos)

Contém clientes Kivy e utilitários para rodar em dispositivos Android/Windows como kiosks:

- `main.py` — app Kivy para tablet (monitoramento de um equipamento via `mac_address` e endpoints REST Firestore), funções principais:
  - `TabletLoginApp.monitor_firestore()` — loop que consulta Firestore via REST API e atualiza UI;
  - `_auto_register_device()` — registra dispositivo automaticamente como `equipamento` se não existir;
  - `_perform_login(nome, setor)` — atualiza `equipamentos/{id}` com `status: Em Uso` e registra `movimentacoes` via REST API;
  - suporte a cache local (SQLite) e sincronização offline.

- `android_login.py` — variante do app Kivy para Android (similar a `main.py`).
- `login_screen.py` — app desktop (Tk/CustomTkinter) usado como cliente local com lógica de descoberta de MAC e sincronização offline; funções úteis:
  - `get_mac_robusto()` — várias estratégias para obter MAC real do PC;
  - `_aguardar_internet_estavel()` / `check_registration()` / `sync_offline_data()` — lógica offline/online;
  - UI para liberar acesso e enviar `movimentacoes` via REST API.

- `requirements.txt` — dependências Python para o app (kivy, requests, pyjnius).

---

## Scripts e Build

- `build_server.sh` — script para rodar Buildozer em servidor Linux, instalar dependências e gerar APK.
- `buildozer.spec` — arquivo de configuração Buildozer para empacotar app Kivy para Android.
- `build.bat`, `build-lite.bat` — wrappers para builds em Windows (provavelmente para preparo de pacotes ou chamada do Buildozer em WSL).

---

## Firebase / Deploy

- `firebase.json` — configura Hosting e aponta rules/indexes;
- `firestore.rules` — regras de segurança; revisar antes de produção (atualmente algumas permissões liberais `allow read: if true` / `allow update: if true`).

Deploy está configurado para servir a pasta raiz como `public` (ver `firebase.json`). Arquivos sensíveis e pastas Python estão ignorados no deploy.

---

## Observações operacionais e sugestões

- Valide as regras em `firestore.rules` para restringir gravações em produção (especialmente `delete` e `update`).
- Padronize campos de usuário: atualmente há `usuario_atual`, `usuario_matricula` (em alguns logs) e nomes com origem diversa (`login`, `login_android`). Documente formato de `movimentacoes` para análises futuras.
- Considerar indexar consultas frequentes (ex.: `perifericos` ordenadas por `data_cadastro`) se o Firestore reclamar de índices.
- Remover logs de debug antes de subir em produção (`console.debug`) ou trocá-los por um logger que possa ser desligado.

---

## Arquivos adicionais

- `.gitignore`, `.firebaserc`, `skills-lock.json`, `scratch/update_payload.json` — utilidades e metadados do repositório/IDE.

---

## Arquivos que merecem leitura detalhada (pontos de interesse rápido)

- `js/perifericos.js` — lógica de herança de status (`seguir_status_equipamento`), botões de iniciar/finalizar uso;
- `js/equipamentos.js` — mesclagem de equipamentos (`mesclarEquipamento` com batch update), login manual (`abrirLoginManual`);
- `js/manutencoes.js` — lógica de sincronização de manutenção com `equipamentos` (ao concluir, atualiza status e próxima data);
- `python/main.py` — auto-registro do dispositivo via REST API e modelo de sync local.

---

## Como contribuir / Rodar localmente

1. Configure um projeto Firebase e atualize `js/firebase-config.js` com chaves caso seja necessário.
2. Para desenvolvimento front-end: abra as páginas HTML diretamente no navegador ou rode `firebase serve` / `firebase hosting:deploy` conforme preferir.
3. Para testes offline ou mobile: use scripts em `python/` (requer Kivy e dependências do `requirements.txt`).

---



---

**Sumário por arquivo (resumo das funções e handlers principais)**

- `js/perifericos.js` — Gerencia periféricos, renderização, CRUD e fluxos de iniciar/finalizar uso.
  - Funções/handlers principais: `carregarEquipamentos()`, `abrirModal()`, `fecharModal()`, `renderTabela()`, `statusBadge()`, `iniciarUsoPeri` (global), `abrirLoginManualPeri`, `fecharLoginManualPeri`, submit handler `loginPeriForm` (in-place), `finalizarUsoPeri`, `atualizarStats()`, `filtrar()`, `sortPeriData()`, `sortPeriColumn()`, `registrarMovimentacao()`, `init()`.

- `js/equipamentos.js` — CRUD completo de equipamentos, KPIs, mesclagem e login manual.
  - Funções/handlers principais: `abrirModal()`, `fecharModal()`, `abrirConfirm()`, `fecharConfirm()`, `calcularProxima()`, `tsToDate()`, `sortData()`, `sortEquipColumn()`, `filtrarEExibir()`, `statusBadge()`, `renderTabela()`, `finalizarUso()`, `atualizarKpisEFiltros()`, `registrarMovimentacao()`, `abrirLoginManual()`, `fecharLoginManual()`, login form submit handler, `abrirMesclar()`, `fecharMesclar()`, `mesclarEquipamento()`.

- `js/movimentacoes.js` — Consolida logs + manutenções, filtros, paginação e export CSV.
  - Funções/handlers principais: `tsToDate()`, `formatDate()`, `formatTime()`, `acaoBadge()`, `origemBadge()`, `consolidarDados()`, `aplicarFiltros()`, `setDateRange()`, `atualizarStats()`, `atualizarFiltroSetor()`, paginação (`getPaginado()`, `renderPaginacao()`), `renderTabela()`, export CSV handler, listeners realtime para `equipamentos`, `manutencoes`, `movimentacoes`.

- `js/manutencoes.js` — CRUD de manutenções e sincronização com o `equipamento` quando necessário.
  - Funções/handlers principais: `parseDate()`, `formatDate()`, `formatCusto()`, `isVencida()`, `statusBadge()`, `tipoBadge()`, `agendamentoLabel()`, `aplicarFiltros()`, `atualizarStats()`, `atualizarSelectEquipamentos()`, `renderTabela()`, `abrirModal()`, `fecharModal()`, `abrirConfirm()`, `fecharConfirm()`, salvar handler (form submit), `concluirManutencao()`.

- `js/dashboard.js` — KPIs, alertas e gráfico de status (Chart.js).
  - Funções/handlers principais: `initChart()`, `loadEquipamentos()`, `renderAlertas()`, `loadMovimentacoes()`.

- `js/auth.js` — Autenticação e atualização de perfil.
  - Funções/handlers principais: login form submit handler, `checkAuth()`, `logout()`, `updateUserInfo()`, `handleProfileUpdate()`, `openProfileModal()`, `closeProfileModal()`.

- `js/firebase-config.js` — Inicialização do Firebase e export de `db` e `auth`.

- `perifericos.html` — Estrutura do DOM usada por `js/perifericos.js`: tabela (`periTableBody`), modal (`modalOverlay`), formulário (`periForm`), campos (`fVinculo`, `fSeguirStatus`), modal de login manual (`loginManualOverlayPeri`, `loginPeriForm`, `lUsuarioPeri`, `lSetorPeri`).

- `equipamentos.html` — DOM para `js/equipamentos.js`: tabela (`equipTableBody`), KPIs (`kTotal`, `kEmUso`, `kEstoque`), modais (`modalOverlay`, `confirmOverlay`, `mergeOverlay`), campos de formulário (`fNome`, `fMarca`, etc.), login manual (`loginManualOverlay`).

- `movimentacoes.html` — DOM para `js/movimentacoes.js`: tabela (`movTableBody`), filtros (`filterAcao`, `filterSetor`, `filterDe`, `filterAte`, `filterLimite`) e botões de atalho de datas.

- `manutencoes.html` — DOM para `js/manutencoes.js`: tabela (`manTableBody`), filtros, modais e campos (`fEquipamento`, `fTipo`, `fAgendamento`, `fExecucao`).

- `index.html` — Dashboard que usa `js/dashboard.js` e exibe `statusChart`, `alertsList` e últimas movimentações.

- `css/style.css` — Classes relevantes para comportamentos JS: `.modal-overlay`, `.open` (para mostrar modais), `.badge-*`, `.action-btns`, `.empty-state` — alterar com cuidado para não quebrar scripts que dependem de estilos para layout.

- `python/main.py` — App Kivy para tablets (auto-registro de dispositivo, monitoramento via REST Firestore, rota de login `_perform_login()` e sync/offline). Handlers principais: `monitor_firestore()`, `_auto_register_device()`, `_perform_login()`, `sync_loop()`, `enqueue_movimentacao()`.

- `python/login_screen.py` — App desktop (CustomTkinter) com utilitários: `get_mac_robusto()`, `_aguardar_internet_estavel()`, `sync_offline_data()`, UI de login e fluxo offline/online.

- Scripts de build: `build_server.sh`, `build.bat`, `build-lite.bat`, `buildozer.spec` — configurar ambiente (Buildozer/Android SDK) antes de usar.
