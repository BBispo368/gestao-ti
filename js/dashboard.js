import { esc, jsArg, LIMITE_LISTA, avisoLimite } from './utils.js';
// ============================================================
//  dashboard.js — Lógica do Dashboard Principal
// ============================================================
import { db } from './firebase-config.js';
import {
  collection, onSnapshot, query, orderBy, limit, where, Timestamp
} from "https://www.gstatic.com/firebasejs/11.7.1/firebase-firestore.js";

// ── Referências DOM ──────────────────────────────────────────
const kpiTotal      = document.getElementById('kpiTotal');
const kpiEmUso      = document.getElementById('kpiEmUso');
const kpiEstoque    = document.getElementById('kpiEstoque');
const kpiManutencao = document.getElementById('kpiManutencao');
const alertsList    = document.getElementById('alertsList');
const alertBadge    = document.getElementById('alertBadge');
const movBody       = document.getElementById('movimentacoesBody');
const lastUpdate    = document.getElementById('lastUpdate');
const connStatus    = document.getElementById('connectionStatus');

// ── Gráfico de Status ────────────────────────────────────────
let statusChart = null;

function initChart(emUso, estoque, manutencao) {
  const ctx = document.getElementById('statusChart').getContext('2d');
  const data = {
    labels: ['Em Uso', 'Em Estoque', 'Em Manutenção'],
    datasets: [{
      data: [emUso, estoque, manutencao],
      backgroundColor: [
        'rgba(16,185,129,0.85)',
        'rgba(99,102,241,0.85)',
        'rgba(245,158,11,0.85)'
      ],
      borderColor: [
        'rgba(16,185,129,1)',
        'rgba(99,102,241,1)',
        'rgba(245,158,11,1)'
      ],
      borderWidth: 2,
      hoverOffset: 8
    }]
  };

  if (statusChart) {
    statusChart.data.datasets[0].data = [emUso, estoque, manutencao];
    statusChart.update();
    return;
  }

  statusChart = new Chart(ctx, {
    type: 'doughnut',
    data,
    options: {
      responsive: true,
      maintainAspectRatio: false,
      cutout: '68%',
      plugins: {
        legend: {
          position: 'bottom',
          labels: {
            color: '#94a3b8',
            padding: 16,
            font: { family: 'Inter', size: 12 },
            usePointStyle: true,
            pointStyleWidth: 8
          }
        },
        tooltip: {
          backgroundColor: '#1e2438',
          borderColor: 'rgba(255,255,255,0.08)',
          borderWidth: 1,
          titleColor: '#e2e8f0',
          bodyColor: '#94a3b8',
          padding: 12,
          callbacks: {
            label: (ctx) => ` ${ctx.label}: ${ctx.raw} equipamento(s)`
          }
        }
      }
    }
  });
}

// ── Carregar Equipamentos (tempo real) ───────────────────────
function loadEquipamentos() {
  const q = query(collection(db, 'equipamentos'), limit(LIMITE_LISTA));

  onSnapshot(q, (snap) => {
    avisoLimite('equipamentos', snap.size, 'equipamentos');
    let total = 0, emUso = 0, estoque = 0, manutencao = 0;
    const hoje = new Date();
    const em7dias = new Date();
    em7dias.setDate(hoje.getDate() + 7);

    const alertas = [];

    snap.forEach(doc => {
      const d = doc.data();
      total++;
      if (d.status === 'Em Uso')         emUso++;
      else if (d.status === 'Em Estoque') estoque++;
      else if (d.status === 'Em Manutenção') manutencao++;

      // Lógica de Alertas de Manutenção
      const proxima = d.manutencao_preventiva?.proxima_manutencao;
      const ultima  = d.data_ultima_manutencao;

      // 1. Checar Agendamento Vencido
      if (proxima) {
        const dtProx = new Date(proxima + 'T00:00:00');
        if (dtProx < hoje) {
          alertas.push({ id: doc.id, nome: d.nome, tipo: 'vencida', data: dtProx });
        } else if (dtProx <= em7dias) {
          alertas.push({ id: doc.id, nome: d.nome, tipo: 'proxima', data: dtProx });
        }
      }

      // 2. Checar Regra de 6 Meses (Se não estiver no alerta acima)
      if (ultima && !alertas.some(a => a.id === doc.id)) {
        const dtUlt = ultima.toDate ? ultima.toDate() : new Date(ultima);
        const dias = Math.floor((hoje - dtUlt) / (1000 * 60 * 60 * 24));
        if (dias >= 180) {
          alertas.push({ id: doc.id, nome: d.nome, tipo: 'atrasada_6m', dias });
        }
      }
    });

    kpiTotal.textContent      = total;
    kpiEmUso.textContent      = emUso;
    kpiEstoque.textContent    = estoque;
    kpiManutencao.textContent = manutencao;
    initChart(emUso, estoque, manutencao);
    renderAlertas(alertas);

    // Atualiza status de conexão e timestamp
    connStatus.textContent = 'Conectado';
    const now = new Date();
    lastUpdate.textContent = `Atualizado em ${now.toLocaleDateString('pt-BR')} às ${now.toLocaleTimeString('pt-BR', { hour:'2-digit', minute:'2-digit' })}`;

  }, (err) => {
    console.error('Erro ao carregar equipamentos:', err);
    connStatus.textContent = 'Erro de conexão';
    connStatus.parentElement.style.borderColor = 'rgba(239,68,68,0.5)';
    document.querySelector('.status-dot').style.background = '#ef4444';
    document.querySelector('.status-dot').style.boxShadow = '0 0 6px #ef4444';
    showToast('Erro ao conectar ao Firebase. Verifique as credenciais.', 'error');
  });
}

// ── Renderizar Alertas ───────────────────────────────────────
function renderAlertas(alertas) {
  alertBadge.style.display = alertas.length ? 'flex' : 'none';
  alertBadge.textContent   = alertas.length;

  if (!alertas.length) {
    alertsList.innerHTML = `
      <div class="empty-state">
        <i class="fa-solid fa-circle-check" style="color:var(--success);opacity:1;font-size:32px;margin-bottom:12px;"></i>
        <h3>Nenhum alerta pendente</h3>
        <p>Todas as manutenções preventivas estão em dia.</p>
      </div>`;
    return;
  }

  alertsList.innerHTML = alertas.map(a => {
    let icon = 'fa-triangle-exclamation';
    let label = 'Próxima';
    let type = 'warning';
    let desc = '';
    let extra = '';

    if (a.tipo === 'vencida') {
      icon = 'fa-circle-xmark';
      label = 'Vencida';
      type = 'danger';
      desc = `Agendada para: ${a.data.toLocaleDateString('pt-BR')}`;
      extra = 'pulse-danger';
    } else if (a.tipo === 'atrasada_6m') {
      icon = 'fa-clock-rotate-left';
      label = 'CRÍTICO';
      type = 'danger';
      desc = `Sem manutenção há ${a.dias} dias`;
      extra = 'pulse-danger';
    } else {
      desc = `Agendada para: ${a.data.toLocaleDateString('pt-BR')}`;
    }

    return `
      <div class="alert-box ${type} ${extra}">
        <i class="fa-solid ${icon}"></i>
        <div class="alert-body">
          <strong>${esc(a.nome)}</strong>
          <br><span><i class="fa-regular fa-clock" style="margin-right:4px;"></i>${desc}</span>
        </div>
        <span class="badge badge-${type}" style="margin-left:auto;white-space:nowrap;">${label}</span>
      </div>`;
  }).join('');
}

// ── Carregar Movimentações Recentes ──────────────────────────
function loadMovimentacoes() {
  const q = query(
    collection(db, 'movimentacoes'),
    orderBy('timestamp', 'desc'),
    limit(8)
  );

  onSnapshot(q, (snap) => {
    if (snap.empty) {
      movBody.innerHTML = `
        <tr><td colspan="5">
          <div class="empty-state">
            <i class="fa-solid fa-clock-rotate-left"></i>
            <h3>Nenhuma movimentação registrada</h3>
            <p>As ativações dos PCs aparecerão aqui automaticamente.</p>
          </div>
        </td></tr>`;
      return;
    }

    movBody.innerHTML = snap.docs.map(doc => {
      const d = doc.data();
      const ts = d.timestamp?.toDate ? d.timestamp.toDate() : new Date(d.timestamp);
      const dataFmt = ts.toLocaleDateString('pt-BR');
      const horaFmt = ts.toLocaleTimeString('pt-BR', { hour:'2-digit', minute:'2-digit' });

      const acaoBadge = {
        'login':      '<span class="badge badge-success">Login</span>',
        'logoff':     '<span class="badge badge-muted">Logoff</span>',
        'ativacao':   '<span class="badge badge-accent">Ativação</span>',
        'manutencao': '<span class="badge badge-warning">Manutenção</span>',
        'login_offline':        '<span class="badge badge-info">Login (offline)</span>',
        'bypass':               '<span class="badge badge-bypass">Bypass</span>',
        'auto_logoff':          '<span class="badge badge-warning">Logoff automático</span>',
        'dispositivo_aprovado': '<span class="badge badge-success">Dispositivo aprovado</span>',
        'dispositivo_revogado': '<span class="badge badge-danger">Dispositivo revogado</span>',
      };

      return `
        <tr>
          <td>
            <div style="font-weight:600;">${esc(d.equipamento_nome || '—')}</div>
            <div style="font-size:11px;color:var(--text-muted);">${esc(d.nome_pc || '')}</div>
          </td>
          <td>
            <div>${esc(d.usuario_nome || '—')}</div>
            <div style="font-size:11px;color:var(--text-muted);">Mat: ${esc(d.usuario_matricula || '—')}</div>
          </td>
          <td><span class="badge badge-muted">${esc(d.usuario_setor || '—')}</span></td>
          <td>${Object.prototype.hasOwnProperty.call(acaoBadge, d.acao) ? acaoBadge[d.acao] : `<span class="badge badge-muted">${esc(d.acao)}</span>`}</td>
          <td>
            <div>${dataFmt}</div>
            <div style="font-size:11px;color:var(--text-muted);">${horaFmt}</div>
          </td>
        </tr>`;
    }).join('');
  }, (err) => {
    console.error('Erro ao carregar movimentações:', err);
  });
}

// ── Inicialização ────────────────────────────────────────────
loadEquipamentos();
loadMovimentacoes();
