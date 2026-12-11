// Rastreadores / scanners automotivos (Rasther, Raven, Launch...).
// Ficam na coleção histórica "perifericos" (dados já existentes) e são INDEPENDENTES:
// não têm vínculo com equipamentos/notebooks.
import { db } from './firebase-config.js';
import { esc, jsArg, csvCell, LIMITE_LISTA, avisoLimite, cortar, LIM_MOV as LIM } from './utils.js';
import {
  collection, doc, onSnapshot, query, orderBy, limit, serverTimestamp, writeBatch
} from "https://www.gstatic.com/firebasejs/11.7.1/firebase-firestore.js";

const COLECAO = 'perifericos';

// Limites iguais aos maxlength do formulário (rastreadores.html)
const LIM_RAST = { nome: 120, marca: 60, modelo: 120, patrimonio: 60, num_serie: 80, usuario: 100, setor: 100, obs: 2000 };
const STATUS_OK = ['Em Estoque', 'Em Uso', 'Em Manutenção'];

// ── Permissões (a regra do Firestore é quem decide; aqui é só interface) ──
function podeEditar() {
  return window.hasPermission ? window.hasPermission('canEditAssets') : false;
}
function exigirEdicao() {
  if (podeEditar()) return true;
  showToast('Você não tem permissão para editar rastreadores.', 'error');
  return false;
}

// ── Estado ───────────────────────────────────────────────────
let todosRastreadores = [];
let idParaDeletar = null;
let modoEdicao = false;

// ── DOM refs ─────────────────────────────────────────────────
const F = (id) => document.getElementById(id);
const tbody        = F('rastTableBody');
const searchInput  = F('searchInput');
const filterStatus = F('filterStatus');
const modalOverlay = F('modalOverlay');
const rastForm     = F('rastForm');
const rastId       = F('rastId');

function formatarData(ts) {
  if (!ts) return '—';
  const d = ts.toDate ? ts.toDate() : new Date(ts);
  if (isNaN(d.getTime())) return '—';
  return d.toLocaleString('pt-BR', { day: '2-digit', month: '2-digit', year: 'numeric', hour: '2-digit', minute: '2-digit' });
}

// ── Modal ────────────────────────────────────────────────────
function abrirModal(modo = 'novo', dados = null) {
  if (!exigirEdicao()) return;
  modoEdicao = modo === 'editar';
  F('modalTitle').textContent = modoEdicao ? 'Editar Rastreador' : 'Novo Rastreador';
  rastForm.reset();
  rastId.value = '';

  if (modoEdicao && dados) {
    rastId.value = dados.id;
    F('fNome').value       = dados.nome || '';
    F('fMarca').value      = dados.marca || '';
    F('fModelo').value     = dados.modelo || '';
    F('fPatrimonio').value = dados.patrimonio || '';
    F('fNumSerie').value   = dados.num_serie || '';
    F('fStatus').value     = STATUS_OK.includes(dados.status) ? dados.status : 'Em Estoque';
    F('fUsuario').value    = dados.usuario_atual || '';
    F('fSetor').value      = dados.setor_atual || '';
    F('fObs').value        = dados.observacoes || '';
  }
  modalOverlay.classList.add('open');
}

function fecharModal() { modalOverlay.classList.remove('open'); }

// ── Renderização (todo dado do banco passa por esc/jsArg) ────
function statusBadge(status) {
  const map = { 'Em Uso': 'badge-success', 'Em Estoque': 'badge-accent', 'Em Manutenção': 'badge-warning' };
  const classe = Object.prototype.hasOwnProperty.call(map, status) ? map[status] : 'badge-muted';
  return `<span class="badge ${classe}">${esc(status || '—')}</span>`;
}

function renderTabela(lista) {
  F('countDisplay').textContent = lista.length;
  if (!lista.length) {
    tbody.innerHTML = `<tr><td colspan="6"><div class="empty-state">Nenhum rastreador encontrado.</div></td></tr>`;
    return;
  }
  const editar = podeEditar();

  tbody.innerHTML = lista.map(r => `
    <tr>
      <td>
        <div class="equip-name">${esc(r.nome || '—')}</div>
        <div class="equip-meta">${esc(r.marca || '')} ${esc(r.modelo || '')}</div>
      </td>
      <td>
        <div style="font-size:13px;">S/N: ${esc(r.num_serie || '—')}</div>
        <div class="equip-meta">Pat: ${esc(r.patrimonio || '—')}</div>
      </td>
      <td>${statusBadge(r.status)}</td>
      <td>
        <div>${esc(r.usuario_atual || '—')}</div>
        <div class="equip-meta">${esc(r.setor_atual || '')}</div>
      </td>
      <td><span class="text-sm">${formatarData(r.data_ultima_ativacao || r.data_atualizacao)}</span></td>
      <td>
        <div class="action-btns" style="justify-content:center;">
          ${editar
            ? `<button class="btn-icon-sm" title="Editar" onclick="editarRastreador(${jsArg(r.id)})"><i class="fa-solid fa-pen"></i></button>
               <button class="btn-icon-sm del" title="Excluir" onclick="deletarRastreador(${jsArg(r.id)})"><i class="fa-solid fa-trash"></i></button>`
            : `<button class="btn-icon-sm" disabled title="Sem permissão para editar"><i class="fa-solid fa-ban"></i></button>`}
        </div>
      </td>
    </tr>`).join('');
}

function atualizarStats(lista) {
  const total = lista.length;
  F('kTotal').textContent      = total;
  F('kUso').textContent        = lista.filter(r => r.status === 'Em Uso').length;
  F('kEstoque').textContent    = lista.filter(r => r.status === 'Em Estoque').length;
  F('kManutencao').textContent = lista.filter(r => r.status === 'Em Manutenção').length;
  F('subtitleCount').textContent = `${total} rastreador(es) cadastrado(s)`;
}

function filtrar() {
  const termo = searchInput.value.toLowerCase().trim();
  const statusFiltro = filterStatus.value;

  const filtrados = todosRastreadores.filter(r => {
    const campos = [r.nome, r.marca, r.modelo, r.patrimonio, r.num_serie, r.usuario_atual, r.setor_atual];
    const matchTermo = !termo || campos.some(c => String(c || '').toLowerCase().includes(termo));
    const matchStatus = !statusFiltro || r.status === statusFiltro;
    return matchTermo && matchStatus;
  });
  renderTabela(filtrados);
}

// ── Movimentação do painel (campos/limites de movPainelValida nas regras) ──
function dadosMovimentacao(id, nome, acao, obs) {
  return {
    equipamento_id:   cortar(id, LIM.equipamento_id),
    equipamento_nome: cortar(nome, LIM.equipamento_nome) || 'Rastreador',
    usuario_nome:     'Sistema',
    usuario_setor:    'TI',
    acao:             cortar(acao, LIM.acao),
    origem:           'painel_web',
    observacoes:      cortar(obs, LIM.observacoes),
    timestamp:        serverTimestamp()
  };
}

// ── CRUD (rastreador + movimentação no MESMO batch) ──────────
rastForm.addEventListener('submit', async (e) => {
  e.preventDefault();
  if (!exigirEdicao()) return;
  const nome = cortar(F('fNome').value, LIM_RAST.nome);
  if (!nome) { showToast('O campo "Nome" é obrigatório.', 'warning'); return; }

  const btn = F('btnSalvar');
  btn.disabled = true;

  const status = STATUS_OK.includes(F('fStatus').value) ? F('fStatus').value : 'Em Estoque';
  const dados = {
    nome,
    marca:         cortar(F('fMarca').value, LIM_RAST.marca),
    modelo:        cortar(F('fModelo').value, LIM_RAST.modelo),
    patrimonio:    cortar(F('fPatrimonio').value, LIM_RAST.patrimonio),
    num_serie:     cortar(F('fNumSerie').value, LIM_RAST.num_serie),
    status,
    usuario_atual: cortar(F('fUsuario').value, LIM_RAST.usuario),
    setor_atual:   cortar(F('fSetor').value, LIM_RAST.setor),
    observacoes:   cortar(F('fObs').value, LIM_RAST.obs),
    // Rastreador é independente: desfaz qualquer vínculo antigo de "periférico"
    equipamento_id: null,
    seguir_status_equipamento: false,
    data_atualizacao: serverTimestamp()
  };

  try {
    const batch = writeBatch(db);
    if (modoEdicao) {
      const anterior = todosRastreadores.find(r => r.id === rastId.value);
      // Mudou para "Em Uso" (ou trocou o responsável): registra como ativação de uso
      if (status === 'Em Uso' && (anterior?.status !== 'Em Uso' || anterior?.usuario_atual !== dados.usuario_atual)) {
        dados.data_ultima_ativacao = serverTimestamp();
      }
      batch.update(doc(db, COLECAO, rastId.value), dados);
      const mudouStatus = anterior && anterior.status !== status;
      batch.set(doc(collection(db, 'movimentacoes')), dadosMovimentacao(rastId.value, nome, 'atualizacao',
        mudouStatus ? `Rastreador ${nome}: ${anterior.status || '—'} → ${status}` : `Rastreador atualizado: ${nome}`));
      await batch.commit();
      showToast('Rastreador atualizado!');
    } else {
      const ref = doc(collection(db, COLECAO));
      if (status === 'Em Uso') dados.data_ultima_ativacao = serverTimestamp();
      batch.set(ref, { ...dados, data_cadastro: serverTimestamp() });
      batch.set(doc(collection(db, 'movimentacoes')), dadosMovimentacao(ref.id, nome, 'ativacao', `Novo Rastreador: ${nome}`));
      await batch.commit();
      showToast('Rastreador cadastrado!');
    }
    fecharModal();
  } catch (err) {
    console.error(err);
    showToast(err?.code === 'permission-denied' ? 'Sem permissão para salvar.' : 'Erro ao salvar.', 'error');
  } finally { btn.disabled = false; }
});

window.editarRastreador = (id) => {
  const item = todosRastreadores.find(r => r.id === id);
  if (item) abrirModal('editar', item);
};

window.deletarRastreador = (id) => {
  if (!exigirEdicao()) return;
  const item = todosRastreadores.find(r => r.id === id);
  if (!item) return;
  idParaDeletar = id;
  F('confirmText').textContent = `Deseja excluir "${item.nome || 'este rastreador'}"?`;
  F('confirmOverlay').classList.add('open');
};

F('btnConfirmSim').addEventListener('click', async () => {
  if (!idParaDeletar || !exigirEdicao()) return;
  const item = todosRastreadores.find(r => r.id === idParaDeletar);
  try {
    const batch = writeBatch(db);
    batch.delete(doc(db, COLECAO, idParaDeletar));
    batch.set(doc(collection(db, 'movimentacoes')),
      dadosMovimentacao(idParaDeletar, item?.nome, 'exclusao', `Rastreador excluído: ${item?.nome || ''}`));
    await batch.commit();
    showToast('Rastreador excluído.', 'warning');
    F('confirmOverlay').classList.remove('open');
    idParaDeletar = null;
  } catch (err) {
    console.error(err);
    showToast('Erro ao excluir.', 'error');
  }
});

// ── Exportar CSV (protegido contra fórmulas do Excel) ────────
window.exportarRastreadoresCSV = () => {
  const cab = ['Nome', 'Marca', 'Modelo', 'Patrimônio', 'Nº Série', 'Status', 'Responsável', 'Setor', 'Observações'];
  const linhas = todosRastreadores.map(r => [r.nome, r.marca, r.modelo, r.patrimonio, r.num_serie, r.status,
    r.usuario_atual, r.setor_atual, r.observacoes].map(csvCell).join(';'));
  const blob = new Blob(['﻿' + [cab.map(csvCell).join(';'), ...linhas].join('\n')], { type: 'text/csv;charset=utf-8' });
  const a = document.createElement('a');
  a.href = URL.createObjectURL(blob);
  a.download = 'rastreadores.csv';
  a.click();
  setTimeout(() => URL.revokeObjectURL(a.href), 1000);
};

// ── Inicialização ────────────────────────────────────────────
function aplicarSnapshot(snap) {
  todosRastreadores = snap.docs.map(d => ({ ...d.data(), id: d.id }));
  avisoLimite('rastreadores', snap.size, 'rastreadores');
  atualizarStats(todosRastreadores);
  filtrar();
}

async function init() {
  // Espera login/perfil: sem isso a tabela sai antes das permissões e os botões somem
  try { await (window.authReady || Promise.resolve()); } catch (e) { /* segue */ }
  onSnapshot(query(collection(db, COLECAO), orderBy('data_cadastro', 'desc'), limit(LIMITE_LISTA)), aplicarSnapshot, (err) => {
    console.error('Erro no listener de rastreadores:', err);
    if (err.code === 'failed-precondition' || String(err.message).includes('index')) {
      onSnapshot(query(collection(db, COLECAO), limit(LIMITE_LISTA)), aplicarSnapshot);
    } else {
      tbody.innerHTML = `<tr><td colspan="6"><div class="empty-state">Erro ao carregar dados.</div></td></tr>`;
    }
  });
}

init();
window.addEventListener('perfil-carregado', () => { if (todosRastreadores.length) filtrar(); });

F('btnNovoRastreador').addEventListener('click', () => abrirModal('novo'));
F('modalClose').addEventListener('click', fecharModal);
F('btnCancelar').addEventListener('click', fecharModal);
F('btnConfirmNao').addEventListener('click', () => F('confirmOverlay').classList.remove('open'));
searchInput.addEventListener('input', filtrar);
filterStatus.addEventListener('change', filtrar);
