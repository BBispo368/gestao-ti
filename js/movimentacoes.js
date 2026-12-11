import { esc, jsArg, csvCell, LIMITE_LISTA, avisoLimite } from './utils.js';
// ============================================================
//  movimentacoes.js — Histórico de Movimentações
// ============================================================
import { db } from './firebase-config.js';
import {
  collection, onSnapshot, query, orderBy, limit, where, Timestamp
} from "https://www.gstatic.com/firebasejs/11.7.1/firebase-firestore.js";

// ── Estado ───────────────────────────────────────────────────
let todasMovimentacoes = [];
let filtradas          = [];
let paginaAtual        = 0;

// ── DOM refs ─────────────────────────────────────────────────
const tbody         = document.getElementById('movTableBody');
const countDisplay  = document.getElementById('countDisplay');
const subtitleCount = document.getElementById('subtitleCount');
const searchInput   = document.getElementById('searchInput');
const filterAcao    = document.getElementById('filterAcao');
const filterSetor   = document.getElementById('filterSetor');
const filterDe      = document.getElementById('filterDe');
const filterAte     = document.getElementById('filterAte');
const filterLimite  = document.getElementById('filterLimite');
const paginationInfo= document.getElementById('paginationInfo');
const paginationBtns= document.getElementById('paginationBtns');

// Stats
const sTotal      = document.getElementById('sTotal');
const sLogins     = document.getElementById('sLogins');
const sAtivacoes  = document.getElementById('sAtivacoes');
const sManutencoes= document.getElementById('sManutencoes');
const sLogoffs    = document.getElementById('sLogoffs');

// ── Helpers ───────────────────────────────────────────────────
function tsToDate(ts) {
  if (!ts) return null;
  if (ts.toDate) return ts.toDate();
  if (ts.seconds) return new Date(ts.seconds * 1000);
  return new Date(ts);
}

function formatDate(d) {
  if (!d) return '—';
  return d.toLocaleDateString('pt-BR');
}

function formatTime(d) {
  if (!d) return '';
  return d.toLocaleTimeString('pt-BR', { hour: '2-digit', minute: '2-digit', second: '2-digit' });
}

const acaoCfg = {
  login:      { label: 'Login',      cls: 'badge-success', icon: 'fa-right-to-bracket',    dot: '#10b981' },
  logoff:     { label: 'Logoff',     cls: 'badge-muted',   icon: 'fa-right-from-bracket',  dot: '#64748b' },
  ativacao:   { label: 'Ativação',   cls: 'badge-accent',  icon: 'fa-plug-circle-check',   dot: '#6366f1' },
  manutencao: { label: 'Manutenção', cls: 'badge-warning', icon: 'fa-wrench',              dot: '#f59e0b' },
  // v2 (quiosque/agente C# e painel) — ARQUITETURA_V2.md
  login_offline:        { label: 'Login (offline)',      cls: 'badge-info',    icon: 'fa-wifi',               dot: '#22d3ee' },
  bypass:               { label: 'Bypass',               cls: 'badge-bypass',  icon: 'fa-triangle-exclamation', dot: '#ef4444' },
  auto_logoff:          { label: 'Logoff automático',    cls: 'badge-warning', icon: 'fa-clock-rotate-left',  dot: '#f59e0b' },
  dispositivo_aprovado: { label: 'Dispositivo aprovado', cls: 'badge-success', icon: 'fa-laptop-code',        dot: '#10b981' },
  dispositivo_revogado: { label: 'Dispositivo revogado', cls: 'badge-danger',  icon: 'fa-ban',                dot: '#ef4444' },
};

function acaoBadge(acao) {
  const cfg = (Object.prototype.hasOwnProperty.call(acaoCfg, acao) && acaoCfg[acao]) || { label: acao || '—', cls: 'badge-muted', icon: 'fa-circle', dot: '#64748b' };
  return `<span class="badge ${cfg.cls}">
    <i class="fa-solid ${cfg.icon}"></i> ${esc(cfg.label)}
  </span>`;
}

function origemBadgeTexto(origem) {
  if (!origem) return '<span class="text-muted text-sm">—</span>';
  if (origem === 'auto_logoff_on_login') {
    return `<span class="badge badge-warning" title="Logoff gerado porque outra pessoa fez login no equipamento"><i class="fa-solid fa-user-clock" style="margin-right:4px;"></i>Auto-logoff (novo login)</span>`;
  }
  if (origem === 'quiosque_v2') {
    return `<span class="badge badge-muted"><i class="fa-solid fa-desktop" style="margin-right:4px;"></i>Quiosque</span>`;
  }
  if (origem === 'agente_v2') {
    return `<span class="badge badge-muted"><i class="fa-solid fa-gears" style="margin-right:4px;"></i>Agente</span>`;
  }
  const isDesktop = origem === 'script_desktop';
  return isDesktop
    ? `<span class="badge badge-muted"><i class="fa-solid fa-desktop" style="margin-right:4px;"></i>Script</span>`
    : `<span class="badge badge-muted"><i class="fa-solid fa-globe" style="margin-right:4px;"></i>Web</span>`;
}

// Origem + selo "dispositivo" quando a movimentação veio de um dispositivo autenticado
// (dispositivo_uid só é aceito pelas regras quando é o próprio PC aprovado que grava).
function origemBadge(m) {
  const base = origemBadgeTexto(m.origem);
  if (typeof m.dispositivo_uid !== 'string' || !m.dispositivo_uid) return base;
  return `${base} <span class="badge badge-accent" title="Registrado pelo dispositivo ${esc(m.dispositivo_uid)}"><i class="fa-solid fa-laptop-code" style="margin-right:4px;"></i>dispositivo</span>`;
}

let todosEquipamentos = [];
let todasManutencoes  = [];

function consolidarDados() {
  const logs = todasMovimentacoes.map(m => {
    const equip = todosEquipamentos.find(e => e.id === m.equipamento_id);
    return {
      ...m,
      equipamento_nome: m.equipamento_nome || equip?.nome || 'Equipamento',
      nome_pc:          m.nome_pc || equip?.nome_pc || '',
      mac_address:      m.mac_address || equip?.mac_address || '',
      source:           'log'
    };
  });
  
  const mans = todasManutencoes.map(m => {
    const equip = todosEquipamentos.find(e => e.id === m.equipamento_id);
    return {
      id:               m.id,
      timestamp:        m.data_cadastro || m.data_atualizacao,
      equipamento_id:   m.equipamento_id,
      equipamento_nome: equip?.nome || 'Equipamento',
      nome_pc:          equip?.nome_pc || '',
      mac_address:      equip?.mac_address || '',
      usuario_nome:     'Técnico',
      usuario_setor:    'TI',
      acao:             'manutencao',
      origem:           'painel_web',
      observacoes:      `${m.tipo}: ${m.descricao} (${m.status_manutencao})`,
      source:           'manutencao'
    };
  });

  const base = [...logs, ...mans];
  base.sort((a, b) => {
    const tA = tsToDate(a.timestamp)?.getTime() || 0;
    const tB = tsToDate(b.timestamp)?.getTime() || 0;
    return tB - tA;
  });

  todasMovimentacoesConsolidadas = base;
  aplicarFiltros();
}

let todasMovimentacoesConsolidadas = [];

function aplicarFiltros() {
  const termo  = searchInput.value.toLowerCase().trim();
  const acao   = filterAcao.value;
  const setor  = filterSetor.value;

  let de  = filterDe.value  ? new Date(filterDe.value  + 'T00:00:00') : null;
  let ate = filterAte.value ? new Date(filterAte.value + 'T23:59:59') : null;

  filtradas = todasMovimentacoesConsolidadas.filter(m => {
    const ts = tsToDate(m.timestamp);
    if (de  && ts && ts < de)  return false;
    if (ate && ts && ts > ate) return false;
    if (acao === 'origem:auto_logoff_on_login') {
      if (m.origem !== 'auto_logoff_on_login') return false;
    } else if (acao && m.acao !== acao)       return false;
    if (setor && m.usuario_setor !== setor)   return false;
    if (termo) {
      const campos = [
        m.equipamento_nome, m.usuario_nome,
        m.nome_pc, m.mac_address, m.usuario_setor, m.observacoes
      ].map(v => (v || '').toLowerCase());
      if (!campos.some(c => c.includes(termo))) return false;
    }
    return true;
  });

  paginaAtual = 0;
  atualizarStats();
  atualizarFiltroSetor();
  renderTabela();
}

// Atalhos de data
function setDateRange(de, ate) {
  filterDe.value  = de  ? de.toISOString().split('T')[0]  : '';
  filterAte.value = ate ? ate.toISOString().split('T')[0] : '';
  assinarMovimentacoes();
  aplicarFiltros();
}

document.getElementById('btnHoje').addEventListener('click', () => {
  const hoje = new Date();
  setDateRange(hoje, hoje);
});
document.getElementById('btnSemana').addEventListener('click', () => {
  const hoje = new Date();
  const inicio = new Date(hoje);
  inicio.setDate(hoje.getDate() - hoje.getDay());
  setDateRange(inicio, hoje);
});
document.getElementById('btnMes').addEventListener('click', () => {
  const hoje = new Date();
  const inicio = new Date(hoje.getFullYear(), hoje.getMonth(), 1);
  setDateRange(inicio, hoje);
});
document.getElementById('btnLimpar').addEventListener('click', () => {
  searchInput.value  = '';
  filterAcao.value   = '';
  filterSetor.value  = '';
  filterDe.value     = '';
  filterAte.value    = '';
  assinarMovimentacoes();
  aplicarFiltros();
});

// Eventos
[searchInput, filterAcao, filterSetor, filterDe, filterAte, filterLimite].forEach(el => {
  el.addEventListener('change', aplicarFiltros);
});
searchInput.addEventListener('input', aplicarFiltros);

// ── Stats ─────────────────────────────────────────────────────
function atualizarStats() {
  sTotal.textContent      = filtradas.length;
  sLogins.textContent     = filtradas.filter(m => m.acao === 'login').length;
  sAtivacoes.textContent  = filtradas.filter(m => m.acao === 'ativacao').length;
  sManutencoes.textContent= filtradas.filter(m => m.acao === 'manutencao').length;
  sLogoffs.textContent    = filtradas.filter(m => m.acao === 'logoff').length;
}

// ── Setor filter dinâmico ─────────────────────────────────────
function atualizarFiltroSetor() {
  const setorAtual = filterSetor.value;
  const setores = new Set(todasMovimentacoesConsolidadas.map(m => m.usuario_setor).filter(Boolean));
  filterSetor.innerHTML = '<option value="">Todos os setores</option>';
  [...setores].sort().forEach(s => {
    const opt = document.createElement('option');
    opt.value = s; opt.textContent = s;
    if (s === setorAtual) opt.selected = true;
    filterSetor.appendChild(opt);
  });
}

// ── Paginação ─────────────────────────────────────────────────
function getPaginado() {
  const limite = parseInt(filterLimite.value) || 0;
  if (limite === 0) return { pagina: filtradas, totalPags: 1 };
  const totalPags = Math.max(1, Math.ceil(filtradas.length / limite));
  if (paginaAtual >= totalPags) paginaAtual = totalPags - 1;
  const inicio = paginaAtual * limite;
  return { pagina: filtradas.slice(inicio, inicio + limite), totalPags, inicio, limite };
}

function renderPaginacao(totalPags) {
  const limite = parseInt(filterLimite.value) || 0;
  if (limite === 0 || totalPags <= 1) {
    paginationBtns.innerHTML = '';
    paginationInfo.textContent = `${filtradas.length} registro(s) no total`;
    return;
  }
  const inicio = paginaAtual * limite;
  const fim = Math.min(inicio + limite, filtradas.length);
  paginationInfo.textContent = `${inicio + 1}–${fim} de ${filtradas.length}`;

  const maxBtns = 5;
  let html = `<button class="page-btn" id="prevPage" ${paginaAtual === 0 ? 'disabled' : ''}>
    <i class="fa-solid fa-chevron-left"></i></button>`;

  let start = Math.max(0, paginaAtual - Math.floor(maxBtns / 2));
  let end   = Math.min(totalPags, start + maxBtns);
  if (end - start < maxBtns) start = Math.max(0, end - maxBtns);

  for (let i = start; i < end; i++) {
    html += `<button class="page-btn ${i === paginaAtual ? 'active' : ''}" data-page="${i}">${i + 1}</button>`;
  }
  html += `<button class="page-btn" id="nextPage" ${paginaAtual >= totalPags - 1 ? 'disabled' : ''}>
    <i class="fa-solid fa-chevron-right"></i></button>`;
  paginationBtns.innerHTML = html;

  document.getElementById('prevPage')?.addEventListener('click', () => { paginaAtual--; renderTabela(); });
  document.getElementById('nextPage')?.addEventListener('click', () => { paginaAtual++; renderTabela(); });
  paginationBtns.querySelectorAll('[data-page]').forEach(btn => {
    btn.addEventListener('click', () => { paginaAtual = parseInt(btn.dataset.page); renderTabela(); });
  });
}

// ── Renderizar Tabela ─────────────────────────────────────────
function renderTabela() {
  countDisplay.textContent = filtradas.length;

  const { pagina, totalPags } = getPaginado();
  renderPaginacao(totalPags);

  if (!pagina.length) {
    tbody.innerHTML = `
      <tr><td colspan="6">
        <div class="empty-state">
          <i class="fa-solid fa-filter-circle-xmark"></i>
          <h3>Nenhum registro encontrado</h3>
          <p>Ajuste os filtros ou aguarde novos registros do script desktop.</p>
        </div>
      </td></tr>`;
    return;
  }

  tbody.innerHTML = pagina.map(m => {
    const ts   = tsToDate(m.timestamp);
    const data = formatDate(ts);
    const hora = formatTime(ts);
    return `
      <tr>
        <td>
          <div style="font-weight:600;font-size:13px;">${data}</div>
          <div style="font-size:11px;color:var(--text-muted);">${hora}</div>
        </td>
        <td>
          <div class="equip-name">${esc(m.equipamento_nome || '—')}</div>
          <div class="equip-meta">${esc(m.nome_pc || m.mac_address || '')}</div>
        </td>
        <td>
          <div style="font-weight:500;">${esc(m.usuario_nome || '—')}</div>
        </td>
        <td>
          <span class="badge badge-muted">${esc(m.usuario_setor || '—')}</span>
        </td>
        <td>${acaoBadge(m.acao)}</td>
        <td>${origemBadge(m)}</td>
      </tr>`;
  }).join('');
}

// ── Exportar CSV ──────────────────────────────────────────────
document.getElementById('btnExportar').addEventListener('click', () => {
  const lista = filtradas.length ? filtradas : todasMovimentacoes;
  if (!lista.length) { showToast('Nenhum dado para exportar.', 'warning'); return; }

  const headers = ['Data','Hora','Equipamento','Nome PC','Usuário','Setor','Ação','Status Anterior','Status Novo','Origem'];
  const rows = lista.map(m => {
    const ts   = tsToDate(m.timestamp);
    return [
      formatDate(ts), formatTime(ts),
      m.equipamento_nome, m.nome_pc,
      m.usuario_nome, m.usuario_setor,
      m.acao, m.status_anterior, m.status_novo, m.origem
    ].map(csvCell).join(',');
  });

  const csv  = [headers.join(','), ...rows].join('\n');
  const blob = new Blob(['\ufeff' + csv], { type: 'text/csv;charset=utf-8;' });
  const url  = URL.createObjectURL(blob);
  const a    = document.createElement('a');
  a.href = url;
  a.download = `movimentacoes_${new Date().toISOString().split('T')[0]}.csv`;
  a.click();
  URL.revokeObjectURL(url);
  showToast(`${lista.length} registros exportados com sucesso!`);
});

// ── Listeners Firestore ───────────────────────────────────────
// movimentacoes cresce sem parar (e o legado/dispositivos gravam nela): o listener
// traz no máximo LIMITE_MOVS, as mais recentes. Com filtro de datas, a consulta vai
// ao servidor com where no timestamp (mesmo campo do orderBy: sem índice composto).
const LIMITE_MOVS = 500;
let pararMovs = null;
let chaveMovs = null;

function erroMovs(err) {
  console.error(err);
  document.getElementById('connectionStatus').textContent = 'Erro';
  document.querySelector('.status-dot').style.background = '#ef4444';
}

function assinarMovimentacoes() {
  const de  = filterDe.value  ? new Date(filterDe.value  + 'T00:00:00') : null;
  const ate = filterAte.value ? new Date(filterAte.value + 'T23:59:59.999') : null;
  const chave = `${de?.getTime() || ''}|${ate?.getTime() || ''}`;
  if (chave === chaveMovs) return;        // mesmo intervalo: mantém o listener
  chaveMovs = chave;
  if (pararMovs) pararMovs();

  const filtros = [];
  if (de  && !isNaN(de))  filtros.push(where('timestamp', '>=', Timestamp.fromDate(de)));
  if (ate && !isNaN(ate)) filtros.push(where('timestamp', '<=', Timestamp.fromDate(ate)));
  const q = query(collection(db, 'movimentacoes'), ...filtros, orderBy('timestamp', 'desc'), limit(LIMITE_MOVS));

  pararMovs = onSnapshot(q, (snap) => {
    todasMovimentacoes = snap.docs.map(d => ({ ...d.data(), id: d.id }));
    subtitleCount.textContent = snap.size >= LIMITE_MOVS
      ? `Exibindo as ${LIMITE_MOVS} movimentações mais recentes${filtros.length ? ' do período' : ''} — use o filtro de datas para ver outras.`
      : `${snap.size} movimentação(ões) carregada(s)${filtros.length ? ' no período' : ''}.`;
    consolidarDados();
  }, erroMovs);
}

[filterDe, filterAte].forEach(el => el.addEventListener('change', assinarMovimentacoes));

onSnapshot(query(collection(db, 'equipamentos'), limit(LIMITE_LISTA)), (snap) => {
  todosEquipamentos = snap.docs.map(d => ({ ...d.data(), id: d.id }));
  avisoLimite('equipamentos', snap.size, 'equipamentos');
  consolidarDados();
});

onSnapshot(query(collection(db, 'manutencoes'), limit(LIMITE_LISTA)), (snap) => {
  todasManutencoes = snap.docs.map(d => ({ ...d.data(), id: d.id }));
  avisoLimite('manutencoes', snap.size, 'manutenções');
  consolidarDados();
});

assinarMovimentacoes();
