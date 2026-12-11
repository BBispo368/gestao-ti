// ============================================================
//  dispositivos.js — Dispositivos (identidade anônima por PC)
//  Contrato: ARQUITETURA_V2.md §2 e §4.
//  Dados de `dispositivos/*` são gravados pelo próprio PC => não
//  confiáveis. Toda renderização passa por js/dispositivos-render.js.
// ============================================================
import { db, auth } from './firebase-config.js';
import {
  collection, doc, onSnapshot, getDoc, getDocs, setDoc, query, orderBy, limit, where,
  startAfter, writeBatch, serverTimestamp, deleteField, Timestamp
} from "https://www.gstatic.com/firebasejs/11.7.1/firebase-firestore.js";
import {
  renderLinhaDispositivo, renderLinhaLocalizacao, renderLocalizacaoAtual,
  statusAprovacao, isOnline, textoBusca, txt
} from './dispositivos-render.js';
import { LIMITE_LISTA, avisoLimite } from './utils.js';

// ── Permissões ───────────────────────────────────────────────
function isAdmin() { return window.isAdminUser === true; }
function podeEditar() { return window.hasPermission ? window.hasPermission('canEditAssets') : false; }
function podeLocalizacao() { return isAdmin() || window.currentUserProfile?.canEditAssets === true; }
function requireEdit() {
  return window.checkPermission ? window.checkPermission('canEditAssets', 'aprovar ou revogar dispositivos') : false;
}

// ── Estado ───────────────────────────────────────────────────
let dispositivos = [];                 // [{id, ...data}] (pendentes + aprovados/revogados)
let listaPendentes = [];               // listener 1: status 'pendente' (limit 50)
let listaOutros    = [];               // listener 2: status 'aprovado' | 'revogado'
let listaBusca     = [];               // resultado da busca de pendente pelo código (A2-05; getDocs)
const LIMITE_PENDENTES = 50;
const mapDisp  = new Map();            // uid -> dispositivo
const mapEquip = new Map();            // id  -> equipamento
let aprovarUid = null;

// ── DOM ──────────────────────────────────────────────────────
const $ = (id) => document.getElementById(id);
const tbody         = $('dispTableBody');
const countDisplay  = $('countDisplay');
const subtitleCount = $('subtitleCount');
const searchInput   = $('searchInput');
const filterStatus  = $('filterStatus');
const filterConexao = $('filterConexao');

// Valor bruto limitado (para GRAVAR no Firestore; a exibição sempre usa esc)
function clip(v, max) {
  return (typeof v === 'string' ? v : '').trim().slice(0, max);
}

function emailLogado() {
  return clip(auth.currentUser?.email || window.currentUserProfile?.email || '', 120);
}

function nomeLogado() {
  return clip(window.currentUserProfile?.displayName || emailLogado() || 'Painel', 100);
}

function marcarErroConexao() {
  $('connectionStatus').textContent = 'Erro';
  document.querySelector('.status-dot').style.background = '#ef4444';
}

// ── Render ───────────────────────────────────────────────────
function ctxRender() {
  return {
    agoraMs: Date.now(),
    equipamentos: mapEquip,
    podeEditar: podeEditar(),
    podeLocalizacao: podeLocalizacao(),
    isAdmin: isAdmin()
  };
}

function ordenar(lista, agoraMs) {
  const peso = { pendente: 0, aprovado: 1, revogado: 2 };
  return lista.slice().sort((a, b) => {
    const pa = peso[statusAprovacao(a)], pb = peso[statusAprovacao(b)];
    if (pa !== pb) return pa - pb;
    const oa = isOnline(a, agoraMs) ? 0 : 1, ob = isOnline(b, agoraMs) ? 0 : 1;
    if (oa !== ob) return oa - ob;
    return String(a.hostname || '').localeCompare(String(b.hostname || ''));
  });
}

function atualizarKpis(agoraMs) {
  const maisPend = listaPendentes.length >= LIMITE_PENDENTES ? '+' : '';
  $('kTotal').textContent       = dispositivos.length + maisPend;
  $('kPendentes').textContent   = listaPendentes.length + maisPend;
  $('kOnline').textContent      = dispositivos.filter(d => isOnline(d, agoraMs)).length;
  $('kDiagnostico').textContent = dispositivos.filter(d => d.diagnostico_ativo === true).length;
  subtitleCount.textContent = `${dispositivos.length} dispositivo(s) registrado(s)`;
}

function filtrarEExibir() {
  const ctx = ctxRender();
  atualizarKpis(ctx.agoraMs);

  const termo   = searchInput.value.toLowerCase().trim();
  const status  = filterStatus.value;
  const conexao = filterConexao.value;

  const filtrados = ordenar(dispositivos.filter(d => {
    if (status && statusAprovacao(d) !== status) return false;
    if (conexao) {
      const on = isOnline(d, ctx.agoraMs);
      if (conexao === 'online' && !on) return false;
      if (conexao === 'offline' && on) return false;
    }
    if (termo) {
      const equip = typeof d.equipamento_id === 'string' ? mapEquip.get(d.equipamento_id) : null;
      if (!textoBusca(d, equip).includes(termo)) return false;
    }
    return true;
  }), ctx.agoraMs);

  countDisplay.textContent = filtrados.length;

  if (!filtrados.length) {
    tbody.innerHTML = `
      <tr><td colspan="9">
        <div class="empty-state">
          <i class="fa-solid fa-magnifying-glass"></i>
          <h3>Nenhum dispositivo encontrado</h3>
          <p>Ajuste os filtros ou aguarde o agente/quiosque registrar os PCs.</p>
        </div>
      </td></tr>`;
    return;
  }

  tbody.innerHTML = filtrados.map(d => renderLinhaDispositivo(d, ctx)).join('');
}

searchInput.addEventListener('input', filtrarEExibir);
filterStatus.addEventListener('change', filtrarEExibir);
filterConexao.addEventListener('change', filtrarEExibir);

// ── Confirmação genérica (modal) ─────────────────────────────
const confirmOverlay = $('confirmOverlay');
let confirmResolver = null;

function confirmar({ titulo, texto, botao = 'Confirmar', icone = 'fa-triangle-exclamation' }) {
  $('confirmTitulo').textContent = titulo;
  $('confirmText').textContent   = texto;     // textContent: pode conter hostname do dispositivo
  $('btnConfirmSim').textContent = botao;
  $('confirmIcon').className     = `fa-solid ${icone}`;
  confirmOverlay.classList.add('open');
  return new Promise(resolve => { confirmResolver = resolve; });
}

function fecharConfirm(resultado) {
  confirmOverlay.classList.remove('open');
  if (confirmResolver) { confirmResolver(resultado); confirmResolver = null; }
}

$('btnConfirmSim').addEventListener('click', () => fecharConfirm(true));
$('btnConfirmNao').addEventListener('click', () => fecharConfirm(false));
confirmOverlay.addEventListener('click', (e) => { if (e.target === confirmOverlay) fecharConfirm(false); });

function nomeDisp(d) {
  return txt(d?.hostname, 80) || '(sem hostname)';
}

// ── Aprovar ──────────────────────────────────────────────────
const aprovarOverlay = $('aprovarOverlay');
const aprovarEquip   = $('aprovarEquip');
const novoEquipBox   = $('novoEquipBox');

function preencherSelectEquipamentos(uid) {
  aprovarEquip.innerHTML = '';
  const add = (value, label) => {
    const opt = document.createElement('option');
    opt.value = value;
    opt.textContent = label;              // textContent: nada vira HTML
    aprovarEquip.appendChild(opt);
  };
  add('', 'Selecione...');
  add('__novo__', '+ Criar novo equipamento a partir do hostname/MAC');

  [...mapEquip.values()]
    .filter(e => !e.device_uid || e.device_uid === uid)
    .sort((a, b) => String(a.nome || '').localeCompare(String(b.nome || '')))
    .forEach(e => {
      const pc  = e.nome_pc ? ` [PC: ${txt(e.nome_pc, 80)}]` : '';
      const mac = e.mac_address ? ` (MAC: ${txt(e.mac_address, 64)})` : '';
      add(e.id, `${txt(e.nome, 120) || e.id}${pc}${mac}`);
    });
}

// Código que o quiosque mostra: "Código do dispositivo: XXXXXX" = 6 primeiros caracteres do uid, maiúsculos
function codigoDispositivo(uid) {
  return String(uid || '').slice(0, 6).toUpperCase();
}

// Outros pendentes com o mesmo MAC ou hostname (possível registro falso/clonado)
function pendentesDuplicados(d) {
  const mac  = clip(d.mac_address, 64).toUpperCase();
  const host = clip(d.hostname, 80).toUpperCase();
  return listaPendentes.filter(o => o.id !== d.id && (
    (mac  && clip(o.mac_address, 64).toUpperCase() === mac) ||
    (host && clip(o.hostname, 80).toUpperCase() === host)));
}

const aprovarCodigo  = $('aprovarCodigo');
const btnAprovar     = $('btnAprovarSalvar');
function codigoConfere() {
  if (!aprovarUid) return false;
  return aprovarCodigo.value.trim().toUpperCase() === codigoDispositivo(aprovarUid);
}
function atualizarBotaoAprovar() {
  const ok = codigoConfere();
  btnAprovar.disabled = !ok;
  const st = $('aprovarCodigoStatus');
  if (!aprovarCodigo.value.trim()) {
    st.textContent = 'O botão "Aprovar" só é liberado quando o código digitado for igual ao do registro.';
    st.style.color = 'var(--text-muted)';
  } else if (ok) {
    st.textContent = 'Código confere com o registro.';
    st.style.color = 'var(--success)';
  } else {
    st.textContent = 'Código diferente do registro: confira se está aprovando o PC certo.';
    st.style.color = 'var(--danger)';
  }
}
aprovarCodigo.addEventListener('input', atualizarBotaoAprovar);

function sugerirEquipamento(d) {
  // Pré-seleciona o equipamento com mesmo MAC ou hostname (se houver e estiver livre),
  // MAS não quando houver outro pendente com o mesmo MAC/hostname (a TI escolhe à mão).
  if (pendentesDuplicados(d).length) return;
  const mac  = clip(d.mac_address, 64).toUpperCase();
  const host = clip(d.hostname, 80).toUpperCase();
  for (const opt of aprovarEquip.options) {
    const e = mapEquip.get(opt.value);
    if (!e) continue;
    if ((mac && String(e.mac_address || '').toUpperCase() === mac) ||
        (host && String(e.nome_pc || '').toUpperCase() === host)) {
      aprovarEquip.value = opt.value;
      return;
    }
  }
}

aprovarEquip.addEventListener('change', () => {
  novoEquipBox.style.display = aprovarEquip.value === '__novo__' ? '' : 'none';
});

window.abrirAprovar = (uid) => {
  if (!requireEdit()) return;
  const d = mapDisp.get(uid);
  if (!d) return;
  aprovarUid = uid;
  $('aprovarInfo').textContent = nomeDisp(d);
  $('aprovarInfoMeta').textContent = [txt(d.mac_address, 64), txt(d.sistema, 120), txt(d.usuario_windows, 100)]
    .filter(Boolean).join(' · ');
  // A2-04: o código esperado NÃO aparece no painel (nem os dos duplicados): a TI só
  // consegue aprová-lo lendo na tela do PC. O painel apenas compara o que foi digitado.
  aprovarCodigo.value = '';
  const dups = pendentesDuplicados(d);
  $('aprovarAvisoDup').style.display = dups.length ? '' : 'none';
  $('aprovarAvisoDupTexto').textContent = dups.length
    ? `Há ${dups.length} outro(s) dispositivo(s) pendente(s) com o mesmo MAC ou hostname. ` +
      'O equipamento não foi pré-selecionado: confira o código na tela do PC antes de aprovar ' +
      'e apague os registros que não forem dele.'
    : '';
  preencherSelectEquipamentos(uid);
  sugerirEquipamento(d);
  atualizarBotaoAprovar();
  $('novoNome').value  = clip(d.hostname, 120);
  $('novoMarca').value = '';
  novoEquipBox.style.display = aprovarEquip.value === '__novo__' ? '' : 'none';
  aprovarOverlay.classList.add('open');
};

function fecharAprovar() {
  aprovarOverlay.classList.remove('open');
  aprovarUid = null;
}
$('aprovarClose').addEventListener('click', fecharAprovar);
$('aprovarCancelar').addEventListener('click', fecharAprovar);
aprovarOverlay.addEventListener('click', (e) => { if (e.target === aprovarOverlay) fecharAprovar(); });

$('aprovarForm').addEventListener('submit', async (ev) => {
  ev.preventDefault();
  if (!requireEdit()) return;
  const uid = aprovarUid;
  const d = mapDisp.get(uid);
  if (!d) { showToast('Dispositivo não encontrado.', 'error'); return; }
  if (!codigoConfere()) {
    showToast('Digite o código exibido na tela do PC (precisa ser igual ao do registro).', 'warning');
    return;
  }

  const escolha = aprovarEquip.value;
  if (!escolha) { showToast('Selecione o equipamento a vincular.', 'warning'); return; }

  const mac  = clip(d.mac_address, 64).toUpperCase();
  const host = clip(d.hostname, 80).toUpperCase();
  const batch = writeBatch(db);
  let equipRef, equipNome, obs;

  if (escolha === '__novo__') {
    const nome = clip($('novoNome').value, 120);
    if (!nome) { showToast('Informe o nome do novo equipamento.', 'warning'); return; }
    equipRef  = doc(collection(db, 'equipamentos'));
    equipNome = nome;
    obs = 'Dispositivo aprovado; equipamento criado a partir do hostname/MAC';
    // Mesmos campos que equipamentos.js grava ao cadastrar manualmente
    batch.set(equipRef, {
      nome,
      marca:         clip($('novoMarca').value, 60),
      modelo:        '',
      num_serie:     '',
      patrimonio:    '',
      status:        'Em Estoque',
      setor_atual:   '',
      usuario_atual: '',
      mac_address:   mac,
      nome_pc:       host,
      observacoes:   '',
      manutencao_preventiva: { intervalo_dias: null, ultima_manutencao: null, proxima_manutencao: null },
      data_cadastro: serverTimestamp(),
      data_ultima_ativacao: null,
      matricula_atual: null,
      device_uid:    uid
    });
  } else {
    const equip = mapEquip.get(escolha);
    if (!equip) { showToast('Equipamento não encontrado.', 'error'); return; }
    if (equip.device_uid && equip.device_uid !== uid) {
      showToast('Este equipamento já está vinculado a outro dispositivo.', 'warning');
      return;
    }
    equipRef  = doc(db, 'equipamentos', equip.id);
    equipNome = clip(equip.nome, 120) || 'Equipamento';
    obs = 'Dispositivo aprovado e vinculado a equipamento existente';
    const upd = { device_uid: uid, data_atualizacao: serverTimestamp() };
    if (mac)  upd.mac_address = mac;
    if (host) upd.nome_pc = host;
    batch.update(equipRef, upd);
  }

  batch.update(doc(db, 'dispositivos', uid), {
    status_aprovacao: 'aprovado',
    equipamento_id:   equipRef.id,
    aprovado_por:     emailLogado(),
    aprovado_em:      serverTimestamp()
  });

  // Movimentação no mesmo formato do painel (campos aceitos pelas regras; <= 16)
  batch.set(doc(collection(db, 'movimentacoes')), {
    equipamento_id:   equipRef.id,
    equipamento_nome: equipNome,
    usuario_nome:     nomeLogado(),
    usuario_setor:    'TI',
    acao:             'dispositivo_aprovado',
    nome_pc:          host,
    mac_address:      mac,
    origem:           'painel_web',
    // Sem 'dispositivo_uid': as regras reservam esse campo para movimentações do próprio dispositivo
    observacoes:      clip(`${obs} (uid ${uid})`, 500),
    timestamp:        serverTimestamp()
  });

  const btn = btnAprovar;
  btn.disabled = true;
  btn.innerHTML = '<i class="fa-solid fa-spinner fa-spin"></i> Aprovando...';
  try {
    await batch.commit();
    listaBusca = listaBusca.filter(x => x.id !== uid);   // agora vem pelo listener de aprovados
    showToast(`Dispositivo "${nomeDisp(d)}" aprovado.`);
    fecharAprovar();
  } catch (err) {
    console.error('Erro ao aprovar dispositivo:', err);
    showToast('Erro ao aprovar. Verifique permissões/regras do Firebase.', 'error');
  } finally {
    btn.innerHTML = '<i class="fa-solid fa-check"></i> Aprovar';
    atualizarBotaoAprovar();
  }
});

// ── Desvincular equipamento (revogar/excluir) ────────────────
// Lê o equipamento no SERVIDOR (não confia no cache local, que pode estar
// desatualizado ou incompleto) e, se existir, remove device_uid no mesmo batch.
// Só não remove se o device_uid já apontar para OUTRO dispositivo (vínculo novo,
// que não é deste). Retorna os dados do equipamento (ou null).
async function desvincularEquipamento(batch, eid, uid) {
  if (!eid) return null;
  const ref = doc(db, 'equipamentos', eid);
  const snap = await getDoc(ref);
  if (!snap.exists()) return null;
  const equip = snap.data();
  const atual = typeof equip.device_uid === 'string' ? equip.device_uid : '';
  if (!atual || atual === uid) {
    batch.update(ref, { device_uid: deleteField(), data_atualizacao: serverTimestamp() });
  }
  return equip;
}

// ── Revogar ──────────────────────────────────────────────────
window.revogarDispositivo = async (uid) => {
  if (!requireEdit()) return;
  const d = mapDisp.get(uid);
  if (!d) return;
  const ok = await confirmar({
    titulo: 'Revogar dispositivo?',
    texto: `"${nomeDisp(d)}" deixa de registrar movimentações e o vínculo com o equipamento é removido. Você pode aprovar de novo depois.`,
    botao: 'Revogar',
    icone: 'fa-ban'
  });
  if (!ok) return;

  try {
    const batch = writeBatch(db);
    batch.update(doc(db, 'dispositivos', uid), { status_aprovacao: 'revogado' });

    const eid = typeof d.equipamento_id === 'string' ? d.equipamento_id : '';
    const equip = await desvincularEquipamento(batch, eid, uid);
    if (eid) {
      batch.set(doc(collection(db, 'movimentacoes')), {
        equipamento_id:   clip(eid, 64),
        equipamento_nome: clip(equip?.nome, 120) || 'Equipamento',
        usuario_nome:     nomeLogado(),
        usuario_setor:    'TI',
        acao:             'dispositivo_revogado',
        nome_pc:          clip(d.hostname, 80).toUpperCase(),
        mac_address:      clip(d.mac_address, 64).toUpperCase(),
        origem:           'painel_web',
        observacoes:      clip(`Dispositivo revogado no painel (uid ${uid})`, 500),
        timestamp:        serverTimestamp()
      });
    }
    await batch.commit();
    showToast(`Dispositivo "${nomeDisp(d)}" revogado.`, 'warning');
  } catch (err) {
    console.error('Erro ao revogar dispositivo:', err);
    showToast('Erro ao revogar dispositivo.', 'error');
  }
};

// ── Excluir (só admin) ───────────────────────────────────────
window.excluirDispositivo = async (uid) => {
  if (!isAdmin()) { showToast('Apenas administradores podem excluir dispositivos.', 'warning'); return; }
  const d = mapDisp.get(uid);
  if (!d) return;
  const ok = await confirmar({
    titulo: 'Excluir dispositivo?',
    texto: `"${nomeDisp(d)}" será removido, junto com o histórico de localização. Esta ação não pode ser desfeita.`,
    botao: 'Excluir',
    icone: 'fa-trash'
  });
  if (!ok) return;

  try {
    // 1) Primeiro revoga e desvincula: dispositivo revogado não grava mais localização
    //    (as regras exigem 'aprovado'), então o laço abaixo esvazia de verdade.
    const eid = typeof d.equipamento_id === 'string' ? d.equipamento_id : '';
    if (statusAprovacao(d) !== 'revogado' || eid) {
      const b0 = writeBatch(db);
      b0.update(doc(db, 'dispositivos', uid), { status_aprovacao: 'revogado' });
      await desvincularEquipamento(b0, eid, uid);
      await b0.commit();
    }

    // 2) Localizações (LGPD): lotes de até 450 até a subcoleção ficar vazia
    const apagadas = await apagarLocalizacoes(uid);

    // 3) O documento do dispositivo
    const b2 = writeBatch(db);
    b2.delete(doc(db, 'dispositivos', uid));
    await b2.commit();
    listaBusca = listaBusca.filter(x => x.id !== uid);
    juntarDispositivos();
    showToast(`Dispositivo excluído${apagadas ? ` (${apagadas} ponto(s) de localização apagados)` : ''}.`, 'warning');
  } catch (err) {
    console.error('Erro ao excluir dispositivo:', err);
    // Não apaga o doc do dispositivo se as localizações não foram apagadas: ele continua
    // na lista (revogado) para a TI tentar de novo — senão o histórico ficaria órfão.
    showToast('Erro ao excluir dispositivo (localizações ou regras). Tente de novo.', 'error');
  }
};

async function apagarLocalizacoes(uid) {
  const col = collection(db, 'dispositivos', uid, 'localizacoes');
  let total = 0;
  for (let rodada = 0; rodada < 1000; rodada++) {   // trava de segurança (450 mil docs)
    const snap = await getDocs(query(col, limit(450)));
    if (snap.empty) return total;
    const bl = writeBatch(db);
    snap.docs.forEach(s => bl.delete(s.ref));
    await bl.commit();
    total += snap.size;
  }
  throw new Error('Localizações não esvaziaram após o limite de rodadas.');
}

// ── Localização (sob demanda: getDocs, sem listener) ─────────
const locOverlay = $('locOverlay');
function fecharLoc() {
  locOverlay.classList.remove('open');
  $('locAtual').innerHTML = '';
  $('locHistBody').innerHTML = '';
}
$('locClose').addEventListener('click', fecharLoc);
$('locFechar').addEventListener('click', fecharLoc);
locOverlay.addEventListener('click', (e) => { if (e.target === locOverlay) fecharLoc(); });

window.abrirLocalizacao = async (uid) => {
  if (!podeLocalizacao()) { showToast('Sem permissão para ver localização.', 'warning'); return; }
  const d = mapDisp.get(uid);
  if (!d) return;
  $('locTitulo').textContent = nomeDisp(d);
  $('locAtual').innerHTML = '<p class="text-muted text-sm"><i class="fa-solid fa-spinner fa-spin"></i> Carregando...</p>';
  $('locHistBody').innerHTML = '';
  locOverlay.classList.add('open');

  try {
    const col = collection(db, 'dispositivos', uid, 'localizacoes');
    const [atualSnap, histSnap] = await Promise.all([
      getDoc(doc(col, 'atual')),
      getDocs(query(col, orderBy('quando', 'desc'), limit(51)))   // 51: o doc 'atual' pode vir junto
    ]);
    $('locAtual').innerHTML = renderLocalizacaoAtual(atualSnap.exists() ? atualSnap.data() : null);
    const hist = histSnap.docs.filter(s => s.id !== 'atual').slice(0, 50).map(s => s.data());
    $('locHistBody').innerHTML = hist.length
      ? hist.map(renderLinhaLocalizacao).join('')
      : '<tr><td colspan="4" class="text-muted text-sm">Sem histórico.</td></tr>';
  } catch (err) {
    console.error('Erro ao carregar localização:', err);
    $('locAtual').innerHTML = '<p class="text-muted text-sm">Erro ao carregar localização (permissão ou conexão).</p>';
  }
};

// ── Modo legado (só admin) ───────────────────────────────────
const legadoToggle = $('legadoToggle');
const legadoLabel  = $('legadoLabel');
const segurancaRef = doc(db, 'configuracoes', 'seguranca');
let legadoAtual = null;

function mostrarLegado(valor) {
  legadoAtual = valor;
  legadoToggle.checked = valor === true;
  legadoLabel.textContent = valor === true ? 'Ligado' : 'Desligado';
}

async function carregarLegado() {
  try {
    const s = await getDoc(segurancaRef);
    mostrarLegado(s.exists() && s.data().modo_legado === true);
    legadoToggle.disabled = false;
  } catch (err) {
    console.error('Erro ao ler configuracoes/seguranca:', err);
    legadoLabel.textContent = 'Erro ao ler';
  }
}

legadoToggle.addEventListener('change', async () => {
  if (!isAdmin()) { mostrarLegado(legadoAtual); return; }
  const novo = legadoToggle.checked;
  if (!novo) {
    const ok = await confirmar({
      titulo: 'Desligar o modo legado?',
      texto: 'O AcessoTI antigo (Python) e o app do tablet sem login deixam de conseguir gravar no banco. Confirme que todos os PCs e tablets já usam a versão nova.',
      botao: 'Desligar',
      icone: 'fa-shield-halved'
    });
    if (!ok) { mostrarLegado(legadoAtual); return; }
  }
  legadoToggle.disabled = true;
  try {
    await setDoc(segurancaRef, { modo_legado: novo, atualizado_em: serverTimestamp(), atualizado_por: emailLogado() }, { merge: true });
    mostrarLegado(novo);
    showToast(novo ? 'Modo legado ligado.' : 'Modo legado desligado.', novo ? 'warning' : 'success');
  } catch (err) {
    console.error('Erro ao gravar configuracoes/seguranca:', err);
    showToast('Erro ao salvar o modo legado (regras do Firestore).', 'error');
    mostrarLegado(legadoAtual);
  } finally {
    legadoToggle.disabled = false;
  }
});

// ── Listeners Firestore (tempo real) ─────────────────────────
function juntarDispositivos() {
  // Map: durante uma troca de status o mesmo doc pode aparecer nos dois listeners por um instante.
  // listaBusca vem primeiro: os listeners (tempo real) prevalecem se o doc estiver nos dois.
  mapDisp.clear();
  [...listaBusca, ...listaPendentes, ...listaOutros].forEach(d => mapDisp.set(d.id, d));
  dispositivos = [...mapDisp.values()];
  filtrarEExibir();
}

function erroDispositivos(err) {
  console.error(err);
  showToast('Erro ao carregar dispositivos.', 'error');
  marcarErroConexao();
}

function iniciar() {
  // Dois listeners (cota): pendentes limitados a 50 (qualquer conta anônima pode criar
  // um pendente; sem limite, registros falsos fariam cada abertura da página ler tudo).
  // Sem orderBy para não exigir índice composto: a ordenação é no cliente (ordenar()).
  onSnapshot(query(collection(db, 'dispositivos'),
                   where('status_aprovacao', '==', 'pendente'), limit(LIMITE_PENDENTES)), (snap) => {
    listaPendentes = snap.docs.map(s => ({ ...s.data(), id: s.id }));   // id do doc prevalece
    juntarDispositivos();
  }, erroDispositivos);

  onSnapshot(query(collection(db, 'dispositivos'),
                   where('status_aprovacao', 'in', ['aprovado', 'revogado'])), (snap) => {
    listaOutros = snap.docs.map(s => ({ ...s.data(), id: s.id }));
    juntarDispositivos();
  }, erroDispositivos);

  if (isAdmin()) $('limparPendentesBox').style.display = '';

  onSnapshot(query(collection(db, 'equipamentos'), limit(LIMITE_LISTA)), (snap) => {
    avisoLimite('equipamentos', snap.size, 'equipamentos');
    mapEquip.clear();
    snap.docs.forEach(s => mapEquip.set(s.id, { ...s.data(), id: s.id }));
    filtrarEExibir();
  }, (err) => console.error('Erro ao carregar equipamentos:', err));

  if (isAdmin()) carregarLegado();

  // Recalcula online/offline sem nova leitura
  setInterval(filtrarEExibir, 60 * 1000);
}

$('refreshBtn').addEventListener('click', () => location.reload());

// ── Buscar pendente pelo código (A2-05) ──────────────────────
// O listener de pendentes só traz 50. Um PC legítimo pode ficar fora deles (ex.: muitos
// registros falsos). A busca consulta pelo campo `codigo` (gravado pelo dispositivo no
// registro e conferido pelas regras contra o uid): duas igualdades, sem orderBy, sem
// índice composto. O resultado entra na tabela mesmo fora dos 50.
const buscaCodigoInput  = $('buscaCodigoInput');
const buscaCodigoStatus = $('buscaCodigoStatus');

async function buscarPendentePorCodigo() {
  const codigo = String(buscaCodigoInput.value || '').trim().toUpperCase();
  if (!/^[A-Z0-9]{6}$/.test(codigo)) {
    buscaCodigoStatus.textContent = 'Digite os 6 caracteres do código exibido na tela do PC.';
    return;
  }
  buscaCodigoStatus.textContent = 'Buscando...';
  try {
    const snap = await getDocs(query(collection(db, 'dispositivos'),
      where('status_aprovacao', '==', 'pendente'), where('codigo', '==', codigo), limit(10)));
    listaBusca = snap.docs.map(s => ({ ...s.data(), id: s.id }));
    buscaCodigoStatus.textContent = snap.empty
      ? 'Nenhum pendente com esse código. Confira o código ou aguarde o PC se registrar.'
      : `${snap.size} pendente(s) encontrado(s) com esse código — exibido(s) na tabela.`;
    if (!snap.empty) {
      filterStatus.value = 'pendente';
      searchInput.value = '';
    }
    juntarDispositivos();
  } catch (err) {
    console.error('Erro ao buscar pendente pelo código:', err);
    buscaCodigoStatus.textContent = 'Erro ao buscar (permissão ou conexão).';
  }
}
$('btnBuscaCodigo').addEventListener('click', buscarPendentePorCodigo);
buscaCodigoInput.addEventListener('keydown', (e) => {
  if (e.key === 'Enter') { e.preventDefault(); buscarPendentePorCodigo(); }
});

// ── Limpar pendentes antigos (só admin) ──────────────────────
// Apaga pendentes com criado_em > 7 dias. Consulta só por criado_em (índice simples,
// sem índice composto), paginada; o filtro de status é feito aqui no cliente.
// Pendente nunca grava localização (as regras exigem 'aprovado'), então não há subcoleção.
$('btnLimparPendentes').addEventListener('click', async () => {
  if (!isAdmin()) { showToast('Apenas administradores podem limpar pendentes.', 'warning'); return; }
  const ok = await confirmar({
    titulo: 'Limpar pendentes antigos?',
    texto: 'Apaga todos os dispositivos PENDENTES registrados há mais de 7 dias. Aprovados e revogados não são tocados. ' +
           'Um PC legítimo apagado por engano volta a aparecer como pendente na próxima vez que o agente/quiosque se registrar.',
    botao: 'Limpar',
    icone: 'fa-broom'
  });
  if (!ok) return;

  const btn = $('btnLimparPendentes');
  btn.disabled = true;
  const corte = Timestamp.fromMillis(Date.now() - 7 * 24 * 60 * 60 * 1000);
  let apagados = 0;
  try {
    let ultimo = null;
    for (let rodada = 0; rodada < 200; rodada++) {
      const q = ultimo
        ? query(collection(db, 'dispositivos'), where('criado_em', '<', corte), orderBy('criado_em'), startAfter(ultimo), limit(450))
        : query(collection(db, 'dispositivos'), where('criado_em', '<', corte), orderBy('criado_em'), limit(450));
      const snap = await getDocs(q);
      if (snap.empty) break;
      const alvo = snap.docs.filter(s => s.data().status_aprovacao === 'pendente');
      if (alvo.length) {
        const b = writeBatch(db);
        alvo.forEach(s => b.delete(s.ref));
        await b.commit();
        apagados += alvo.length;
      }
      ultimo = snap.docs[snap.docs.length - 1];
      if (snap.size < 450) break;
    }
    showToast(`${apagados} pendente(s) antigo(s) apagado(s).`, apagados ? 'warning' : 'success');
  } catch (err) {
    console.error('Erro ao limpar pendentes:', err);
    showToast(`Erro ao limpar pendentes (${apagados} apagado(s) antes do erro).`, 'error');
  } finally {
    btn.disabled = false;
  }
});

(window.authReady || Promise.resolve()).then(() => {
  if (window.isActiveUser === false) return;   // auth.js já está deslogando
  iniciar();
});

