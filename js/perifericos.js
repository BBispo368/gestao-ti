import { esc, jsArg, LIMITE_LISTA, avisoLimite, cortar, LIM_MOV as LIM } from './utils.js';
import { db, auth } from './firebase-config.js';
import {
  collection, doc, deleteDoc,
  onSnapshot, query, orderBy, limit, serverTimestamp, getDocs, writeBatch
} from "https://www.gstatic.com/firebasejs/11.7.1/firebase-firestore.js";

// ── Permissões ───────────────────────────────────────────────
function canMoveAssets() {
  return window.hasPermission ? window.hasPermission('canMove') : false;
}

function canEditAssets() {
  return window.hasPermission ? window.hasPermission('canEditAssets') : false;
}

function requireMove() {
  return window.checkPermission ? window.checkPermission('canMove', 'processar movimentações') : false;
}

function requireEdit() {
  return window.checkPermission ? window.checkPermission('canEditAssets', 'editar ativos') : false;
}

// ── Estado ───────────────────────────────────────────────────
let todosPerifericos = [];
let todosEquipamentos = [];
let periIdParaDeletar = null;
let modoEdicao = false;
let currentSort = { key: null, asc: true };

// ── DOM refs ─────────────────────────────────────────────────
const tbody        = document.getElementById('periTableBody');
const kTotal       = document.getElementById('kTotal');
const kVinculados  = document.getElementById('kVinculados');
const kAvulsos     = document.getElementById('kAvulsos');
const subtitleCount= document.getElementById('subtitleCount');
const searchInput  = document.getElementById('searchInput');
const filterStatus = document.getElementById('filterStatus');

const modalOverlay = document.getElementById('modalOverlay');
const periForm     = document.getElementById('periForm');
const periId       = document.getElementById('periId');
const fVinculo     = document.getElementById('fVinculo');
const fSeguirStatus= document.getElementById('fSeguirStatus');

// Campos
const F = (id) => document.getElementById(id);

// ── Carregar Opções de Vínculo ─────────────────────────────────
async function carregarEquipamentos() {
  const q = query(collection(db, 'equipamentos'), orderBy('nome'), limit(LIMITE_LISTA));
  const snap = await getDocs(q);
  todosEquipamentos = snap.docs.map(d => ({ ...d.data(), id: d.id }));
  avisoLimite('equipamentos', snap.size, 'equipamentos');
  
  fVinculo.innerHTML = '<option value="">Nenhum (Item Avulso)</option>';
  todosEquipamentos.forEach(e => {
    const opt = document.createElement('option');
    opt.value = e.id;
    opt.textContent = `${e.nome} (${e.nome_pc || 'Sem PC'})`;
    fVinculo.appendChild(opt);
  });

  // Habilita/Desabilita checkbox de seguir status conforme seleção
  fVinculo.addEventListener('change', () => {
    if (!fVinculo.value) {
      fSeguirStatus.checked = false;
      fSeguirStatus.disabled = true;
    } else {
      fSeguirStatus.checked = true;
      fSeguirStatus.disabled = false;
    }
  });
}

// ── Abrir Modal ──────────────────────────────────────────────
function abrirModal(modo = 'novo', dados = null) {
  modoEdicao = modo === 'editar';
  F('modalTitle').textContent = modoEdicao ? 'Editar Periférico' : 'Novo Periférico';
  periForm.reset();
  periId.value = '';

  if (modoEdicao && dados) {
    periId.value = dados.id;
    F('fNome').value = dados.nome || '';
    F('fMarca').value = dados.marca || '';
    F('fModelo').value = dados.modelo || '';
    F('fPatrimonio').value = dados.patrimonio || '';
    F('fNumSerie').value = dados.num_serie || '';
    F('fStatus').value = dados.status || 'Em Estoque';
    F('fVinculo').value = dados.equipamento_id || '';
    // Se o periférico tem a flag seguir_status_equipamento, respeita; caso seja undefined, assume true quando vinculado
    const seguir = (typeof dados.seguir_status_equipamento === 'boolean') ? dados.seguir_status_equipamento : (Boolean(dados.equipamento_id));
    fSeguirStatus.checked = seguir;
    fSeguirStatus.disabled = !dados.equipamento_id;
    F('fObs').value = dados.observacoes || '';
  }
  else {
    // Novo periférico: desabilita checkbox até que um vínculo seja escolhido
    fSeguirStatus.checked = false;
    fSeguirStatus.disabled = true;
  }
  modalOverlay.classList.add('open');
}

function fecharModal() { modalOverlay.classList.remove('open'); }

// ── Renderização ──────────────────────────────────────────────
function statusBadge(status, herdado = false) {
  const map = { 'Em Uso': 'badge-success', 'Em Estoque': 'badge-accent', 'Em Manutenção': 'badge-warning' };
  return `
    <div style="display:flex; flex-direction:column; align-items:flex-start; gap:2px;">
      <span class="badge ${map[status] || 'badge-muted'}">${esc(status || '—')}</span>
      ${herdado ? '<span style="font-size:9px; color:var(--accent); font-weight:600; margin-left:4px;">(Kit)</span>' : ''}
    </div>`;
}

function renderTabela(lista) {
  const cont = document.getElementById('countDisplay');
  if (cont) cont.textContent = lista.length;
  if (!lista.length) {
    tbody.innerHTML = `<tr><td colspan="5"><div class="empty-state">Nenhum item encontrado.</div></td></tr>`;
    return;
  }

  tbody.innerHTML = lista.map(p => {
    const equip = todosEquipamentos.find(e => e.id === p.equipamento_id);
    
    // Lógica de Prioridade de Status: respeita flag `seguir_status_equipamento`
    const seguir = (typeof p.seguir_status_equipamento === 'boolean') ? p.seguir_status_equipamento : !!p.equipamento_id;
    const isHerdado = !!equip && seguir;
    const statusFinal = isHerdado ? equip.status : p.status;

    return `
      <tr>
        <td>
          <div class="equip-name">${esc(p.nome || '—')}</div>
          <div class="equip-meta">${esc(p.marca || '')} ${esc(p.modelo || '')}</div>
        </td>
        <td>
          <div style="font-weight:600;font-size:13px;">Pat: ${esc(p.patrimonio || '—')}</div>
          <div class="equip-meta">${p.num_serie ? 'S/N: ' + esc(p.num_serie) : '—'}</div>
        </td>
        <td>${statusBadge(statusFinal, isHerdado)}</td>
            <td>
              ${equip ? `
                <div class="vinculo-tag" title="Vinculado a: ${esc(equip.nome)}">
                  <i class="fa-solid fa-link"></i> ${esc(equip.nome)}
                </div>
              ` : '<span class="text-muted text-sm">— Avulso —</span>'}
              ${p.usuario_atual ? `<div style="margin-top:6px;"><strong>${esc(p.usuario_atual)}</strong><div class="equip-meta">${esc(p.setor_atual || '')}</div></div>` : ''}
            </td>
        <td>
          <div class="action-btns" style="justify-content:center;">
                ${canMoveAssets() ? (statusFinal !== 'Em Uso' ? `<button class="btn-icon-sm" title="Iniciar Uso" onclick="abrirLoginManualPeri(${jsArg(p.id)})"><i class="fa-solid fa-play"></i></button>` : `<button class="btn-icon-sm done" title="Finalizar Uso" onclick="finalizarUsoPeri(${jsArg(p.id)})"><i class="fa-solid fa-right-from-bracket"></i></button>`) : `<button class="btn-icon-sm" disabled title="Sem permissão para movimentar"><i class="fa-solid fa-ban"></i></button>`}
                ${canEditAssets() ? `<button class="btn-icon-sm" onclick="editarPeri(${jsArg(p.id)})"><i class="fa-solid fa-pen"></i></button>` : ''}
                ${canEditAssets() ? `<button class="btn-icon-sm del" onclick="deletarPeri(${jsArg(p.id)})"><i class="fa-solid fa-trash"></i></button>` : ''}
          </div>
        </td>
      </tr>`;
  }).join('');
}

window.iniciarUsoPeri = async (id) => {
  if (!requireMove()) return;
  const item = todosPerifericos.find(p => p.id === id);
  if (!item) return;
  const updates = {
    status: 'Em Uso',
    seguir_status_equipamento: false,
    data_atualizacao: serverTimestamp()
  };
  try {
    // Periférico + movimentação no MESMO batch (A2-12)
    const batch = writeBatch(db);
    batch.update(doc(db, 'perifericos', id), updates);
    batch.set(doc(collection(db, 'movimentacoes')),
      dadosMovimentacao(id, 'inicio_uso', `Iniciado uso do periférico ${item.nome || ''}`, item.nome));
    await batch.commit();
    showToast('Periférico marcado como "Em Uso"');
  } catch (err) {
    console.error('Erro ao iniciar uso do periférico:', err);
    showToast('Erro ao iniciar uso', 'error');
  }
};

// ── Login Manual para Periféricos (abrir/fechar) ─────────────
window.abrirLoginManualPeri = (id) => {
  if (!requireMove()) return;
  console.debug('[perifericos] abrirLoginManualPeri id=', id);
  try {
    const hid = document.getElementById('loginPeriId');
    const userEl = document.getElementById('lUsuarioPeri');
    const overlay = document.getElementById('loginManualOverlayPeri');
    if (!hid || !overlay) {
      console.error('[perifericos] Missing modal elements', { hid: !!hid, overlay: !!overlay });
      return;
    }
    hid.value = id;
    // Preencher usuário autenticado quando disponível (não bloquear)
    try {
      const uname = auth?.currentUser?.displayName || (auth?.currentUser?.email || '').split('@')[0] || '';
      if (uname && userEl) userEl.value = uname;
    } catch (e) { console.warn('[perifericos] auth read failed', e); }

    // Abrir modal de forma assíncrona para evitar reflows pesados
    setTimeout(() => {
      try {
        overlay.classList.add('open');
        console.debug('[perifericos] loginManualOverlayPeri opened');
      } catch (err) { console.error('[perifericos] erro abrindo overlay', err); }
    }, 0);
  } catch (err) {
    console.error('[perifericos] abrirLoginManualPeri error', err);
  }
};

window.fecharLoginManualPeri = () => {
  document.getElementById('loginManualOverlayPeri').classList.remove('open');
  document.getElementById('loginPeriForm').reset();
};

document.getElementById('loginPeriClose').addEventListener('click', window.fecharLoginManualPeri);
document.getElementById('btnLoginPeriCancelar').addEventListener('click', window.fecharLoginManualPeri);

document.getElementById('loginPeriForm').addEventListener('submit', async (e) => {
  e.preventDefault();
  console.debug('[perifericos] submit loginPeriForm start');
  const id = document.getElementById('loginPeriId').value;
  let user = cortar(document.getElementById('lUsuarioPeri').value, LIM.usuario_nome);
  const setor = cortar(document.getElementById('lSetorPeri').value, LIM.usuario_setor);
  // Se não preencher, tentar usar usuário autenticado
  if (!user) user = cortar(auth?.currentUser?.displayName || (auth?.currentUser?.email || '').split('@')[0] || '', LIM.usuario_nome);
  if (!id || !user) { console.debug('[perifericos] missing id or user', { id, user }); showToast('Informe o nome do usuário antes de iniciar o uso.', 'warning'); return; }
  const item = todosPerifericos.find(p => p.id === id);
  try {
    console.debug('[perifericos] updating periférico', id, { user, setor });
    // Periférico + movimentação no MESMO batch (A2-12)
    const batch = writeBatch(db);
    batch.update(doc(db, 'perifericos', id), {
      status: 'Em Uso',
      usuario_atual: user,
      setor_atual: setor,
      seguir_status_equipamento: false,
      data_ultima_ativacao: serverTimestamp(),
      data_atualizacao: serverTimestamp()
    });
    batch.set(doc(collection(db, 'movimentacoes')), {
      equipamento_id:   cortar(id, LIM.equipamento_id),
      equipamento_nome: cortar(item?.nome, LIM.equipamento_nome) || 'Periférico',
      usuario_nome:     user,
      usuario_setor:    setor || '',
      acao:             'login',
      origem:           'painel_web',
      timestamp:        serverTimestamp()
    });
    await batch.commit();

    showToast(`Uso iniciado para ${user}!`);
    window.fecharLoginManualPeri();
  } catch (err) {
    console.error('[perifericos] Erro ao iniciar uso do periférico:', err);
    showToast('Erro ao iniciar uso', 'error');
  }
});

// ── Finalizar Uso de Periférico ────────────────────────────
window.finalizarUsoPeri = async (id) => {
  if (!requireMove()) return;
  const p = todosPerifericos.find(item => item.id === id);
  if (!p) return;
  if (!confirm(`Deseja finalizar o uso de "${p.nome}" pelo usuário "${p.usuario_atual || ''}"?`)) return;
  try {
    // Periférico + movimentação no MESMO batch (A2-12)
    const batch = writeBatch(db);
    batch.update(doc(db, 'perifericos', id), {
      status: 'Em Estoque',
      usuario_atual: '',
      setor_atual: '',
      data_atualizacao: serverTimestamp()
    });
    batch.set(doc(collection(db, 'movimentacoes')), {
      equipamento_id:   cortar(id, LIM.equipamento_id),
      equipamento_nome: cortar(p?.nome, LIM.equipamento_nome) || 'Periférico',
      usuario_nome:     cortar(p.usuario_atual, LIM.usuario_nome) || 'N/A',
      usuario_setor:    cortar(p.setor_atual, LIM.usuario_setor) || 'N/A',
      acao:             'logoff',
      origem:           'painel_web',
      timestamp:        serverTimestamp()
    });
    await batch.commit();

    showToast(`Uso de "${p.nome}" finalizado com sucesso!`);
  } catch (err) {
    console.error('Erro ao finalizar uso do periférico:', err);
    showToast('Erro ao finalizar uso.', 'error');
  }
};

function atualizarStats(lista) {
  let total = lista.length;
  let vinculados = lista.filter(p => p.equipamento_id).length;
  kTotal.textContent = total;
  kVinculados.textContent = vinculados;
  kAvulsos.textContent = total - vinculados;
  subtitleCount.textContent = `${total} periférico(s) cadastrado(s)`;
}

function filtrar() {
  const termo = searchInput.value.toLowerCase();
  const statusFiltro = filterStatus.value;

  let filtrados = todosPerifericos.filter(p => {
    const equip = todosEquipamentos.find(e => e.id === p.equipamento_id);
    const seguir = (typeof p.seguir_status_equipamento === 'boolean') ? p.seguir_status_equipamento : !!p.equipamento_id;
    const statusReal = (equip && seguir) ? equip.status : p.status;

    const matchTermo = !termo || 
      p.nome.toLowerCase().includes(termo) || 
      p.patrimonio.toLowerCase().includes(termo) || 
      p.num_serie.toLowerCase().includes(termo);
      
    const matchStatus = !statusFiltro || statusReal === statusFiltro;
    
    return matchTermo && matchStatus;
  });

  if (currentSort.key) {
    filtrados = sortPeriData(filtrados, currentSort.key, currentSort.asc);
  }

  renderTabela(filtrados);
}

// ── Sorting ──────────────────────────────────────────────────
function sortPeriData(arr, key, asc) {
  return arr.slice().sort((a, b) => {
    let vA, vB;
    if (key === '_equipamento') {
      const eA = todosEquipamentos.find(e => e.id === a.equipamento_id);
      const eB = todosEquipamentos.find(e => e.id === b.equipamento_id);
      vA = eA?.nome || '';
      vB = eB?.nome || '';
    } else if (key === '_status') {
      const eA = todosEquipamentos.find(e => e.id === a.equipamento_id);
      const eB = todosEquipamentos.find(e => e.id === b.equipamento_id);
      const seguirA = (typeof a.seguir_status_equipamento === 'boolean') ? a.seguir_status_equipamento : !!a.equipamento_id;
      const seguirB = (typeof b.seguir_status_equipamento === 'boolean') ? b.seguir_status_equipamento : !!b.equipamento_id;
      vA = (eA && seguirA) ? eA.status : a.status;
      vB = (eB && seguirB) ? eB.status : b.status;
    } else {
      vA = a[key]; vB = b[key];
    }
    vA = vA ?? ''; vB = vB ?? '';
    if (typeof vA === 'string') vA = vA.toLowerCase();
    if (typeof vB === 'string') vB = vB.toLowerCase();
    if (vA < vB) return asc ? -1 : 1;
    if (vA > vB) return asc ? 1 : -1;
    return 0;
  });
}

window.sortPeriColumn = (key) => {
  if (currentSort.key === key) {
    currentSort.asc = !currentSort.asc;
  } else {
    currentSort.key = key;
    currentSort.asc = true;
  }
  filtrar();
  // Update sort icons
  document.querySelectorAll('#periTable thead th[data-key]').forEach(th => {
    const icon = th.querySelector('.sort-icon');
    if (!icon) return;
    if (th.dataset.key === currentSort.key) {
      icon.className = `fa-solid ${currentSort.asc ? 'fa-caret-up' : 'fa-caret-down'} sort-icon sort-active`;
    } else {
      icon.className = 'fa-solid fa-sort sort-icon';
    }
  });
};

// ── CRUD ──────────────────────────────────────────────────────
periForm.addEventListener('submit', async (e) => {
  e.preventDefault();
  if (!requireEdit()) return;
  const btn = F('btnSalvar');
  btn.disabled = true;
  
  // Textos cortados nos limites das regras / maxlength do formulário (A2-12)
  const dados = {
    nome: cortar(F('fNome').value, LIM.equipamento_nome),
    marca: cortar(F('fMarca').value, 60),
    modelo: cortar(F('fModelo').value, 120),
    patrimonio: cortar(F('fPatrimonio').value, 60),
    num_serie: cortar(F('fNumSerie').value, 80),
    status: F('fStatus').value,
    equipamento_id: F('fVinculo').value || null,
    seguir_status_equipamento: (F('fVinculo').value) ? !!fSeguirStatus.checked : false,
    observacoes: cortar(F('fObs').value, 2000),
    data_atualizacao: serverTimestamp()
  };

  try {
    // Periférico + movimentação no MESMO batch (A2-12)
    const batch = writeBatch(db);
    if (modoEdicao) {
      batch.update(doc(db, 'perifericos', periId.value), dados);
      batch.set(doc(collection(db, 'movimentacoes')),
        dadosMovimentacao(periId.value, 'atualizacao', `Periférico atualizado: ${dados.nome}`, dados.nome));
      await batch.commit();
      showToast('Periférico atualizado!');
    } else {
      const docRef = doc(collection(db, 'perifericos'));
      batch.set(docRef, { ...dados, data_cadastro: serverTimestamp() });
      batch.set(doc(collection(db, 'movimentacoes')),
        dadosMovimentacao(docRef.id, 'ativacao', `Novo Periférico: ${dados.nome}`, dados.nome));
      await batch.commit();
      showToast('Periférico cadastrado!');
    }
    fecharModal();
  } catch (err) {
    console.error(err);
    showToast('Erro ao salvar.', 'error');
  } finally { btn.disabled = false; }
});

window.editarPeri = (id) => {
  if (!requireEdit()) return;
  const item = todosPerifericos.find(p => p.id === id);
  if (item) abrirModal('editar', item);
};

window.deletarPeri = (id, nome) => {
  if (!requireEdit()) return;
  periIdParaDeletar = id;
  F('confirmText').textContent = `Deseja excluir "${nome ?? todosPerifericos.find(p => p.id === id)?.nome ?? ''}"?`;
  F('confirmOverlay').classList.add('open');
};

F('btnConfirmSim').addEventListener('click', async () => {
  try {
    await deleteDoc(doc(db, 'perifericos', periIdParaDeletar));
    showToast('Item excluído.', 'warning');
    F('confirmOverlay').classList.remove('open');
  } catch (err) { console.error(err); }
});

// ── Inicialização ──────────────────────────────────────────────
async function init() {
  // Espera o login/perfil: sem isso a tabela era desenhada antes das permissões
  // chegarem e os botões ficavam todos como "sem permissão".
  try { await (window.authReady || Promise.resolve()); } catch (e) { /* segue */ }
  try {
    await carregarEquipamentos();
  } catch (err) {
    console.error('Erro ao carregar equipamentos:', err);
  }

  const q = query(collection(db, 'perifericos'), orderBy('data_cadastro', 'desc'), limit(LIMITE_LISTA));
  
  onSnapshot(q, (snap) => {
    todosPerifericos = snap.docs.map(d => ({ ...d.data(), id: d.id }));
    avisoLimite('perifericos', snap.size, 'periféricos');
    atualizarStats(todosPerifericos);
    filtrar();
  }, (err) => {
    console.error('Erro no listener de periféricos:', err);
    // Tenta carregar sem o orderBy caso seja erro de índice
    if (err.code === 'failed-precondition' || err.message.includes('index')) {
      onSnapshot(query(collection(db, 'perifericos'), limit(LIMITE_LISTA)), (s) => {
        todosPerifericos = s.docs.map(d => ({ ...d.data(), id: d.id }));
        avisoLimite('perifericos', s.size, 'periféricos');
        atualizarStats(todosPerifericos);
        filtrar();
      });
    } else {
      tbody.innerHTML = `<tr><td colspan="5"><div class="empty-state">Erro ao carregar dados.</div></td></tr>`;
    }
  });
}

// ── Movimentação do painel (campos/limites de movPainelValida nas regras) ──
function dadosMovimentacao(id, acao, obs, nome) {
  return {
    equipamento_id:   cortar(id, LIM.equipamento_id),
    equipamento_nome: cortar(nome, LIM.equipamento_nome) || 'Periférico',
    usuario_nome:     'Sistema',
    usuario_setor:    'TI',
    acao:             cortar(acao, LIM.acao),
    origem:           'painel_web',
    observacoes:      cortar(obs, LIM.observacoes),
    timestamp:        serverTimestamp()
  };
}

init();
window.addEventListener('perfil-carregado', () => { if (todosPerifericos.length) filtrar(); });

F('btnNovoPeriferico').addEventListener('click', () => abrirModal('novo'));
F('modalClose').addEventListener('click', fecharModal);
F('btnCancelar').addEventListener('click', fecharModal);
F('btnConfirmNao').addEventListener('click', () => F('confirmOverlay').classList.remove('open'));
searchInput.addEventListener('input', filtrar);
filterStatus.addEventListener('change', filtrar);
