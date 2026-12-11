import { esc, jsArg, csvCell, LIMITE_LISTA, avisoLimite, cortar, LIM_MOV as LIM } from './utils.js';
// ============================================================
//  equipamentos.js — CRUD completo de Equipamentos
// ============================================================
import { db } from './firebase-config.js';
import {
  collection, doc, updateDoc, deleteDoc,
  onSnapshot, query, orderBy, limit, serverTimestamp, getDoc,
  where, getDocs, writeBatch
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
let todosEquipamentos = [];
let todosPerifericos = [];
let equipIdParaDeletar = null;
let modoEdicao = false;
let currentSort = { key: null, asc: true };

// ── DOM refs ─────────────────────────────────────────────────
const tbody        = document.getElementById('equipTableBody');
const countDisplay = document.getElementById('countDisplay');
const subtitleCount= document.getElementById('subtitleCount');
const searchInput  = document.getElementById('searchInput');
const filterStatus = document.getElementById('filterStatus');
const filterSetor  = document.getElementById('filterSetor');

const kTotal     = document.getElementById('kTotal');
const kEmUso     = document.getElementById('kEmUso');
const kEstoque   = document.getElementById('kEstoque');
const kManutencao= document.getElementById('kManutencao');

// Modal form
const modalOverlay = document.getElementById('modalOverlay');
const modalTitle   = document.getElementById('modalTitle');
const equipForm    = document.getElementById('equipForm');
const equipId      = document.getElementById('equipId');

// Campos do formulário
const F = (id) => document.getElementById(id);

// Confirm modal
const confirmOverlay = document.getElementById('confirmOverlay');
const confirmText    = document.getElementById('confirmText');
const mergeOverlay   = document.getElementById('mergeOverlay');

// ── Abrir / Fechar Modais ─────────────────────────────────────
function abrirModal(modo = 'novo', dados = null) {
  modoEdicao = modo === 'editar';
  modalTitle.textContent = modoEdicao ? 'Editar Equipamento' : 'Novo Equipamento';

  equipForm.reset();
  equipId.value = '';

  if (modoEdicao && dados) {
    equipId.value = dados.id;
    F('fNome').value  = dados.nome || '';
    F('fMarca').value = dados.marca || '';
    F('fModelo').value= dados.modelo || '';
    F('fNumSerie').value = dados.num_serie || '';
    F('fPatrimonio').value = dados.patrimonio || '';
    F('fStatus').value    = dados.status || 'Em Estoque';
    F('fSetor').value     = dados.setor_atual || '';
    F('fUsuario').value   = dados.usuario_atual || '';
    F('fMac').value       = dados.mac_address || '';
    F('fNomePc').value    = dados.nome_pc || '';
    F('fObs').value       = dados.observacoes || '';
    const mp = dados.manutencao_preventiva || {};
    F('fIntervalo').value         = mp.intervalo_dias || '';
    F('fUltimaManutencao').value  = mp.ultima_manutencao || '';
    F('fProximaManutencao').value = mp.proxima_manutencao || '';
  }

  modalOverlay.classList.add('open');
  F('fNome').focus();
}

function fecharModal() {
  modalOverlay.classList.remove('open');
}

function abrirConfirm(id, nome) {
  equipIdParaDeletar = id;
  confirmText.textContent = `Você está prestes a excluir "${nome}". Esta ação não pode ser desfeita.`;
  confirmOverlay.classList.add('open');
}

function fecharConfirm() {
  confirmOverlay.classList.remove('open');
  equipIdParaDeletar = null;
}

// ── Eventos dos botões ────────────────────────────────────────
document.getElementById('btnNovoEquipamento').addEventListener('click', () => abrirModal('novo'));
document.getElementById('modalClose').addEventListener('click', fecharModal);
document.getElementById('btnCancelar').addEventListener('click', fecharModal);
document.getElementById('btnConfirmNao').addEventListener('click', fecharConfirm);

modalOverlay.addEventListener('click', (e) => { if (e.target === modalOverlay) fecharModal(); });
confirmOverlay.addEventListener('click', (e) => { if (e.target === confirmOverlay) fecharConfirm(); });
mergeOverlay.addEventListener('click', (e) => { if (e.target === mergeOverlay) fecharMesclar(); });

// Calcular próxima manutenção automaticamente
F('fUltimaManutencao').addEventListener('change', calcularProxima);
F('fIntervalo').addEventListener('input', calcularProxima);

function calcularProxima() {
  const ultima = F('fUltimaManutencao').value;
  const intervalo = parseInt(F('fIntervalo').value);
  if (ultima && intervalo > 0) {
    const data = new Date(ultima + 'T00:00:00');
    data.setDate(data.getDate() + intervalo);
    F('fProximaManutencao').value = data.toISOString().split('T')[0];
  }
}

function tsToDate(ts) {
  if (!ts) return null;
  if (ts.toDate) return ts.toDate();
  if (ts.seconds) return new Date(ts.seconds * 1000);
  return new Date(ts);
}

// ── Exportar CSV ──────────────────────────────────────────────
document.getElementById('btnExportar').addEventListener('click', () => {
  if (!todosEquipamentos.length) {
    showToast('Nenhum dado para exportar.', 'warning');
    return;
  }
  const headers = ['Nome','Marca','Modelo','Nº Série','Patrimônio','Status','Setor','Usuário','MAC Address','Nome PC','Último Login','Observações'];
  const rows = todosEquipamentos.map(e => [
    e.nome, e.marca, e.modelo, e.num_serie, e.patrimonio,
    e.status, e.setor_atual, e.usuario_atual, e.mac_address, e.nome_pc,
    (() => {
      const d = tsToDate(e.data_atualizacao || e.data_cadastro);
      return d ? d.toLocaleString('pt-BR') : '';
    })(),
    e.observacoes
  ].map(csvCell).join(','));

  const csv = [headers.join(','), ...rows].join('\n');
  const blob = new Blob(['\ufeff' + csv], { type: 'text/csv;charset=utf-8;' });
  const url  = URL.createObjectURL(blob);
  const a    = document.createElement('a');
  a.href = url;
  a.download = `equipamentos_${new Date().toISOString().split('T')[0]}.csv`;
  a.click();
  URL.revokeObjectURL(url);
  showToast('CSV exportado com sucesso!');
});

// ── Sorting ───────────────────────────────────────────────────
function sortData(arr, key, asc) {
  return arr.slice().sort((a, b) => {
    let vA = a[key], vB = b[key];
    // Handle timestamps
    if (vA && typeof vA === 'object' && (vA.toDate || vA.seconds)) vA = (vA.toDate ? vA.toDate() : new Date(vA.seconds * 1000)).getTime();
    if (vB && typeof vB === 'object' && (vB.toDate || vB.seconds)) vB = (vB.toDate ? vB.toDate() : new Date(vB.seconds * 1000)).getTime();
    vA = vA ?? '';
    vB = vB ?? '';
    if (typeof vA === 'string') vA = vA.toLowerCase();
    if (typeof vB === 'string') vB = vB.toLowerCase();
    if (vA < vB) return asc ? -1 : 1;
    if (vA > vB) return asc ? 1 : -1;
    return 0;
  });
}

window.sortEquipColumn = (key) => {
  if (currentSort.key === key) {
    currentSort.asc = !currentSort.asc;
  } else {
    currentSort.key = key;
    currentSort.asc = true;
  }
  filtrarEExibir();
  updateSortIcons('equipTable');
};

function updateSortIcons(tableId) {
  const table = document.getElementById(tableId);
  if (!table) return;
  table.querySelectorAll('thead th[data-key]').forEach(th => {
    const icon = th.querySelector('.sort-icon');
    if (!icon) return;
    if (th.dataset.key === currentSort.key) {
      icon.className = `fa-solid ${currentSort.asc ? 'fa-caret-up' : 'fa-caret-down'} sort-icon sort-active`;
    } else {
      icon.className = 'fa-solid fa-sort sort-icon';
    }
  });
}

// ── Filtros e Busca ───────────────────────────────────────────
function filtrarEExibir() {
  const termo   = searchInput.value.toLowerCase().trim();
  const status  = filterStatus.value;
  const setor   = filterSetor.value;

  let filtrados = todosEquipamentos.filter(e => {
    const matchTermo =
      !termo ||
      (e.nome        || '').toLowerCase().includes(termo) ||
      (e.modelo      || '').toLowerCase().includes(termo) ||
      (e.num_serie   || '').toLowerCase().includes(termo) ||
      (e.patrimonio  || '').toLowerCase().includes(termo) ||
      (e.marca       || '').toLowerCase().includes(termo) ||
      (e.nome_pc     || '').toLowerCase().includes(termo);
    const matchStatus = !status || e.status === status;
    const matchSetor  = !setor  || e.setor_atual === setor;
    return matchTermo && matchStatus && matchSetor;
  });

  if (currentSort.key) {
    filtrados = sortData(filtrados, currentSort.key, currentSort.asc);
  }

  renderTabela(filtrados);
}

searchInput.addEventListener('input', filtrarEExibir);
filterStatus.addEventListener('change', filtrarEExibir);
filterSetor.addEventListener('change', filtrarEExibir);

// ── Renderizar Tabela ─────────────────────────────────────────
function statusBadge(status) {
  const map = {
    'Em Uso':       'badge-success',
    'Em Estoque':   'badge-accent',
    'Em Manutenção':'badge-warning',
  };
  return `<span class="badge ${map[status] || 'badge-muted'}">${esc(status || '—')}</span>`;
}

function ultimoLoginLabel(equip) {
  const d = tsToDate(equip?.data_atualizacao || equip?.data_cadastro);
  if (!d) return '<span class="text-muted text-sm">—</span>';
  
  const dateStr = d.toLocaleDateString('pt-BR');
  const timeStr = d.toLocaleTimeString('pt-BR', { hour: '2-digit', minute: '2-digit' });
  return `
    <div style="font-weight:600;font-size:13px;">${dateStr}</div>
    <div style="font-size:11px;color:var(--text-muted);">${timeStr}</div>
  `;
}

function renderTabela(lista) {
  countDisplay.textContent = lista.length;

  if (!lista.length) {
    tbody.innerHTML = `
      <tr><td colspan="6">
        <div class="empty-state">
          <i class="fa-solid fa-magnifying-glass"></i>
          <h3>Nenhum equipamento encontrado</h3>
          <p>Tente ajustar os filtros ou cadastre um novo ativo.</p>
        </div>
      </td></tr>`;
    updateSortIcons('equipTable');
    return;
  }

  tbody.innerHTML = lista.map(e => `
    <tr>
      <td>
        <div class="equip-name">${esc(e.nome || '—')}</div>
        <div class="equip-meta">${esc(e.marca || '')}${e.modelo ? ' · ' + esc(e.modelo) : ''}</div>
      </td>
      <td>
        <div style="font-weight:600;font-size:13px;">${esc(e.patrimonio || '—')}</div>
        <div class="equip-meta serial">${e.num_serie ? 'S/N: ' + esc(e.num_serie) : ''}</div>

      </td>
      <td>${statusBadge(e.status)}</td>
      <td>
        <div>${esc(e.usuario_atual || '—')}</div>
        <div class="equip-meta">${esc(e.setor_atual || '')}</div>
      </td>
      <td>${ultimoLoginLabel(e)}</td>
      <td style="text-align:center;">
        <div class="action-btns" style="justify-content:center;">
          ${canMoveAssets() ? (e.status === 'Em Uso' 
            ? `<button class="btn-icon-sm done" title="Finalizar Uso" onclick="finalizarUso(${jsArg(e.id)})">
                <i class="fa-solid fa-right-from-bracket"></i>
               </button>`
            : e.status === 'Em Estoque'
              ? `<button class="btn-icon-sm" style="color:var(--success); border-color:var(--success-light);" title="Iniciar Uso" onclick="abrirLoginManual(${jsArg(e.id)})">
                  <i class="fa-solid fa-right-to-bracket"></i>
                 </button>`
              : '')
            : `<button class="btn-icon-sm" disabled title="Sem permissão para movimentar"><i class="fa-solid fa-ban"></i></button>`
          }
          ${canEditAssets() ? `
            <button class="btn-icon-sm" style="color:var(--accent); border-color:var(--accent-light);" title="Mesclar Equipamento" onclick="abrirMesclar(${jsArg(e.id)})">
              <i class="fa-solid fa-code-merge"></i>
            </button>
            <button class="btn-icon-sm" title="Editar" onclick="editarEquipamento(${jsArg(e.id)})">
              <i class="fa-solid fa-pen"></i>
            </button>
            <button class="btn-icon-sm del" title="Excluir" onclick="deletarEquipamento(${jsArg(e.id)})">
              <i class="fa-solid fa-trash"></i>
            </button>
          ` : ''}
        </div>
      </td>
    </tr>`).join('');
  updateSortIcons('equipTable');
}

// ── Finalizar Uso (Logoff Manual) ─────────────────────────────
window.finalizarUso = async (id) => {
  if (!requireMove()) return;
  const e = todosEquipamentos.find(item => item.id === id);
  if (!e) return;

  if (!confirm(`Deseja finalizar o uso de "${e.nome}" pelo usuário "${e.usuario_atual}"?`)) return;

  try {
    // Equipamento + movimentação de logoff no MESMO batch (A2-12): ou grava os dois, ou nenhum
    const batch = writeBatch(db);
    batch.update(doc(db, 'equipamentos', id), {
      status: 'Em Estoque',
      usuario_atual: '',
      setor_atual: '',
      data_atualizacao: serverTimestamp()
    });
    batch.set(doc(collection(db, 'movimentacoes')), {
      equipamento_id:   cortar(id, LIM.equipamento_id),
      equipamento_nome: cortar(e.nome, LIM.equipamento_nome) || 'Equipamento',
      nome_pc:          cortar(e.nome_pc, LIM.nome_pc),
      mac_address:      cortar(e.mac_address, LIM.mac_address),
      usuario_nome:     cortar(e.usuario_atual, LIM.usuario_nome) || 'N/A',
      usuario_setor:    cortar(e.setor_atual, LIM.usuario_setor) || 'N/A',
      acao:             'logoff',
      timestamp:        serverTimestamp(),
      origem:           'painel_web'
    });
    await batch.commit();

    showToast(`Uso de "${e.nome}" finalizado com sucesso!`);
  } catch (err) {
    console.error(err);
    showToast('Erro ao finalizar uso.', 'error');
  }
};

// ── Atualizar KPIs e Setor Filter ────────────────────────────
function atualizarKpisEFiltros(lista) {
  let total = 0, emUso = 0, estoque = 0, manutencao = 0;
  const setores = new Set();
  lista.forEach(e => {
    total++;
    if (e.status === 'Em Uso')           emUso++;
    else if (e.status === 'Em Estoque')  estoque++;
    else if (e.status === 'Em Manutenção') manutencao++;
    if (e.setor_atual) setores.add(e.setor_atual);
  });

  kTotal.textContent      = total;
  kEmUso.textContent      = emUso;
  kEstoque.textContent    = estoque;
  kManutencao.textContent = manutencao;
  subtitleCount.textContent = `${total} ativo(s) cadastrado(s)`;

  // Atualiza select de setor preservando seleção atual
  const setorAtual = filterSetor.value;
  filterSetor.innerHTML = '<option value="">Todos os setores</option>';
  [...setores].sort().forEach(s => {
    const opt = document.createElement('option');
    opt.value = s; opt.textContent = s;
    if (s === setorAtual) opt.selected = true;
    filterSetor.appendChild(opt);
  });
}

// ── Listener Firestore (tempo real) ──────────────────────────
const q = query(collection(db, 'equipamentos'), orderBy('data_cadastro', 'desc'), limit(LIMITE_LISTA));

onSnapshot(q, (snap) => {
  todosEquipamentos = snap.docs.map(d => ({ ...d.data(), id: d.id }));
  avisoLimite('equipamentos', snap.size, 'equipamentos');
  atualizarKpisEFiltros(todosEquipamentos);
  filtrarEExibir();
}, (err) => {
  console.error(err);
  showToast('Erro ao carregar dados do Firebase.', 'error');
  document.getElementById('connectionStatus').textContent = 'Erro';
  document.querySelector('.status-dot').style.background = '#ef4444';
});

// Redesenha os botões quando o perfil (permissões) chega depois dos dados
window.addEventListener('perfil-carregado', () => { if (todosEquipamentos.length) filtrarEExibir(); });

// (Periféricos viraram "Rastreadores", independentes dos equipamentos: sem kit nem listener aqui)

// ── Salvar (criar ou editar) ──────────────────────────────────
equipForm.addEventListener('submit', async (e) => {
  e.preventDefault();

  if (!requireEdit()) return;
  const nome = F('fNome').value.trim();
  if (!nome) { showToast('O campo "Nome" é obrigatório.', 'warning'); return; }

  const btnSalvar = document.getElementById('btnSalvar');
  btnSalvar.disabled = true;
  btnSalvar.innerHTML = '<i class="fa-solid fa-spinner fa-spin"></i> Salvando...';

  // Textos cortados nos mesmos limites das regras / maxlength do formulário (A2-12)
  const dados = {
    nome:          cortar(F('fNome').value, LIM.equipamento_nome),
    marca:         cortar(F('fMarca').value, 60),
    modelo:        cortar(F('fModelo').value, 120),
    num_serie:     cortar(F('fNumSerie').value, 80),
    patrimonio:    cortar(F('fPatrimonio').value, 60),
    status:        F('fStatus').value,
    setor_atual:   cortar(F('fSetor').value, LIM.usuario_setor),
    usuario_atual: cortar(F('fUsuario').value, LIM.usuario_nome),
    mac_address:   cortar(F('fMac').value, LIM.mac_address).toUpperCase(),
    nome_pc:       cortar(F('fNomePc').value, LIM.nome_pc).toUpperCase(),
    observacoes:   cortar(F('fObs').value, 2000),
    manutencao_preventiva: {
      intervalo_dias:      parseInt(F('fIntervalo').value) || null,
      ultima_manutencao:   F('fUltimaManutencao').value || null,
      proxima_manutencao:  F('fProximaManutencao').value || null,
    }
  };

  try {
    if (modoEdicao) {
      const id = equipId.value;
      await updateDoc(doc(db, 'equipamentos', id), {
        ...dados,
        data_atualizacao: serverTimestamp()
      });
      showToast('Equipamento atualizado com sucesso!');
    } else {
      // Equipamento + movimentação 'ativacao' no MESMO batch (A2-12)
      const batch = writeBatch(db);
      const docRef = doc(collection(db, 'equipamentos'));
      batch.set(docRef, {
        ...dados,
        data_cadastro: serverTimestamp(),
        data_ultima_ativacao: null,
        matricula_atual: null
      });
      batch.set(doc(collection(db, 'movimentacoes')),
        dadosMovimentacao(docRef.id, 'ativacao', 'Equipamento cadastrado manualmente', dados));
      await batch.commit();
      showToast('Equipamento cadastrado com sucesso!');
    }
    fecharModal();
  } catch (err) {
    console.error(err);
    showToast('Erro ao salvar. Verifique o Firebase.', 'error');
  } finally {
    btnSalvar.disabled = false;
    btnSalvar.innerHTML = '<i class="fa-solid fa-floppy-disk"></i> Salvar';
  }
});

// ── Editar (exposto globalmente) ──────────────────────────────
window.editarEquipamento = (id) => {
  if (!requireEdit()) return;
  const equip = todosEquipamentos.find(e => e.id === id);
  if (equip) abrirModal('editar', equip);
};

// ── Deletar ───────────────────────────────────────────────────
window.deletarEquipamento = (id, nome) => {
  if (!requireEdit()) return;
  abrirConfirm(id, nome ?? todosEquipamentos.find(e => e.id === id)?.nome ?? '');
};

document.getElementById('btnConfirmSim').addEventListener('click', async () => {
  if (!equipIdParaDeletar) return;
  const btn = document.getElementById('btnConfirmSim');
  btn.disabled = true;
  btn.innerHTML = '<i class="fa-solid fa-spinner fa-spin"></i>';
  try {
    await deleteDoc(doc(db, 'equipamentos', equipIdParaDeletar));
    showToast('Equipamento excluído.', 'warning');
    fecharConfirm();
  } catch (err) {
    console.error(err);
    showToast('Erro ao excluir.', 'error');
  } finally {
    btn.disabled = false;
    btn.innerHTML = '<i class="fa-solid fa-trash"></i> Excluir';
  }
});

// ── Movimentação do painel (campos/limites de movPainelValida nas regras) ──
function dadosMovimentacao(equipId, acao, obs, equip) {
  return {
    equipamento_id:   cortar(equipId, LIM.equipamento_id),
    equipamento_nome: cortar(equip?.nome, LIM.equipamento_nome) || 'Equipamento',
    usuario_nome:     'Sistema',
    usuario_setor:    cortar(equip?.setor_atual, LIM.usuario_setor) || 'TI',
    acao:             cortar(acao, LIM.acao),
    nome_pc:          cortar(equip?.nome_pc, LIM.nome_pc),
    mac_address:      cortar(equip?.mac_address, LIM.mac_address),
    origem:           'painel_web',
    observacoes:      cortar(obs, LIM.observacoes),
    timestamp:        serverTimestamp()
  };
}

// ── Login Manual via Web ─────────────────────────────────────
window.abrirLoginManual = (id) => {
  if (!requireMove()) return;
  document.getElementById('loginEquipId').value = id;
  document.getElementById('loginManualOverlay').classList.add('open');
};

window.fecharLoginManual = () => {
  document.getElementById('loginManualOverlay').classList.remove('open');
  document.getElementById('loginManualForm').reset();
};

document.getElementById('loginManualForm').addEventListener('submit', async (e) => {
  e.preventDefault();
  const id = document.getElementById('loginEquipId').value;
  const user = cortar(document.getElementById('lUsuario').value, LIM.usuario_nome);
  const setor = cortar(document.getElementById('lSetor').value, LIM.usuario_setor);
  
  try {
    const equip = todosEquipamentos.find(item => item.id === id);
    // Equipamento + movimentação no MESMO batch (A2-12)
    const batch = writeBatch(db);
    batch.update(doc(db, 'equipamentos', id), {
      status: 'Em Uso',
      usuario_atual: user,
      setor_atual: setor,
      data_ultima_ativacao: serverTimestamp(),
      data_atualizacao: serverTimestamp()
    });
    batch.set(doc(collection(db, 'movimentacoes')), {
      equipamento_id:   cortar(id, LIM.equipamento_id),
      equipamento_nome: cortar(equip?.nome, LIM.equipamento_nome) || 'Manual',
      usuario_nome:     user,
      usuario_setor:    setor,
      acao:             'login',
      origem:           'painel_web',
      nome_pc:          cortar(equip?.nome_pc, LIM.nome_pc),
      mac_address:      cortar(equip?.mac_address, LIM.mac_address),
      timestamp:        serverTimestamp()
    });
    await batch.commit();

    showToast(`Uso iniciado para ${user}!`);
    fecharLoginManual();
  } catch (err) {
    console.error(err);
    showToast('Erro ao processar login manual.', 'error');
  }
});

// ── Mesclar Equipamentos ─────────────────────────────────────
window.abrirMesclar = (id, nome) => {
  if (!requireEdit()) return;
  const equipDuplicado = todosEquipamentos.find(item => item.id === id);
  if (!equipDuplicado) return;

  document.getElementById('mergeOrigemId').value = id;
  
  const macStr = equipDuplicado.mac_address ? ` (MAC: ${equipDuplicado.mac_address})` : '';
  const pcStr = equipDuplicado.nome_pc ? ` [PC: ${equipDuplicado.nome_pc}]` : '';
  document.getElementById('mergeOrigemInfo').textContent = `${nome ?? equipDuplicado.nome ?? ''}${pcStr}${macStr}`;
  
  // Preencher o select com outros equipamentos
  const select = document.getElementById('mergeDestinoSelect');
  select.innerHTML = '<option value="">Selecione o equipamento original...</option>';
  
  // Filtrar apenas equipamentos que não são o próprio e ordenar por nome
  const outrosEquips = todosEquipamentos
    .filter(item => item.id !== id)
    .sort((a, b) => (a.nome || '').localeCompare(b.nome || ''));

  outrosEquips.forEach(item => {
    const opt = document.createElement('option');
    opt.value = item.id;
    const mStr = item.mac_address ? ` (MAC: ${item.mac_address})` : '';
    const pStr = item.nome_pc ? ` [PC: ${item.nome_pc}]` : '';
    opt.textContent = `${item.nome}${pStr}${mStr}`;
    select.appendChild(opt);
  });

  document.getElementById('mergeOverlay').classList.add('open');
};

window.fecharMesclar = () => {
  document.getElementById('mergeOverlay').classList.remove('open');
  document.getElementById('mergeForm').reset();
};

window.mesclarEquipamento = async (origemId, destinoId) => {
  const original = todosEquipamentos.find(e => e.id === destinoId);
  const duplicado = todosEquipamentos.find(e => e.id === origemId);
  if (!original || !duplicado) {
    showToast('Equipamento não encontrado.', 'error');
    return;
  }
  // A2-13: o duplicado (que será APAGADO) não pode ter dispositivo vinculado: o dispositivo
  // ficaria 'aprovado' apontando para um equipamento inexistente. Revogue/reaprove antes.
  if (duplicado.device_uid) {
    showToast('O equipamento duplicado tem um dispositivo vinculado. Revogue o dispositivo em ' +
      'Dispositivos (ou aprove-o no equipamento original) antes de mesclar.', 'warning');
    return;
  }

  try {
    const batch = writeBatch(db);

    // 1. Buscar movimentacoes do duplicado
    const qMovs = query(collection(db, 'movimentacoes'), where('equipamento_id', '==', origemId));
    const snapMovs = await getDocs(qMovs);
    snapMovs.forEach(docSnap => {
      batch.update(doc(db, 'movimentacoes', docSnap.id), {
        equipamento_id: destinoId,
        // observacoes ≤ 2000 na regra de update de movimentacoes
        observacoes: cortar(`${docSnap.data().observacoes || ''} (Migrado via mesclagem de ${duplicado.nome_pc || duplicado.nome})`, 2000)
      });
    });

    // 2. Buscar manutencoes do duplicado
    const qManuts = query(collection(db, 'manutencoes'), where('equipamento_id', '==', origemId));
    const snapManuts = await getDocs(qManuts);
    snapManuts.forEach(docSnap => {
      batch.update(doc(db, 'manutencoes', docSnap.id), {
        equipamento_id: destinoId
      });
    });

    // 3. Buscar perifericos do duplicado
    const qPerifs = query(collection(db, 'perifericos'), where('equipamento_id', '==', origemId));
    const snapPerifs = await getDocs(qPerifs);
    snapPerifs.forEach(docSnap => {
      batch.update(doc(db, 'perifericos', docSnap.id), {
        equipamento_id: destinoId
      });
    });

    // 4. Atualizar o original com observação sobre a mescla
    let novasObs = original.observacoes || '';
    const dataMescla = new Date().toLocaleDateString('pt-BR');
    const macDuplicado = duplicado.mac_address || 'N/A';
    const pcDuplicado = duplicado.nome_pc || 'N/A';
    
    const mesclaMsg = `[Mesclado em ${dataMescla}: Antigo PC: ${pcDuplicado} | MAC: ${macDuplicado}]`;
    novasObs = novasObs ? `${novasObs}\n${mesclaMsg}` : mesclaMsg;

    batch.update(doc(db, 'equipamentos', destinoId), {
      observacoes: novasObs,
      data_atualizacao: serverTimestamp()
    });

    // 5. Excluir o duplicado
    batch.delete(doc(db, 'equipamentos', origemId));

    // Executar batch
    await batch.commit();

    showToast(`Equipamentos mesclados com sucesso!`);
    fecharMesclar();
  } catch (err) {
    console.error('Erro ao mesclar:', err);
    showToast('Erro ao mesclar equipamentos.', 'error');
  }
};

document.getElementById('mergeForm').addEventListener('submit', async (e) => {
  e.preventDefault();
  const origemId = document.getElementById('mergeOrigemId').value;
  const destinoId = document.getElementById('mergeDestinoSelect').value;
  
  if (!destinoId) {
    showToast('Por favor, selecione o equipamento original.', 'warning');
    return;
  }
  
  const btn = document.getElementById('btnConfirmMerge');
  btn.disabled = true;
  btn.innerHTML = '<i class="fa-solid fa-spinner fa-spin"></i> Mesclando...';
  
  await window.mesclarEquipamento(origemId, destinoId);
  
  btn.disabled = false;
  btn.innerHTML = '<i class="fa-solid fa-code-merge"></i> Mesclar';
});

F('refreshBtn').addEventListener('click', () => location.reload());
