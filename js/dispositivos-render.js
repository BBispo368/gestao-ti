import { esc, jsArg } from './utils.js';
// ============================================================
//  dispositivos-render.js — Renderização pura (sem Firebase)
//  TODO campo vindo de `dispositivos/*` é controlado pelo próprio
//  PC (potencial atacante): sempre esc()/jsArg(), números via num().
// ============================================================

export const ONLINE_MS = 25 * 60 * 1000;

// Converte Timestamp do Firestore / Date / número / string em Date válido (ou null)
export function tsToDate(ts) {
  if (ts === null || ts === undefined || ts === '') return null;
  let d = null;
  try {
    if (typeof ts.toDate === 'function') d = ts.toDate();
    else if (typeof ts === 'object' && typeof ts.seconds === 'number') d = new Date(ts.seconds * 1000);
    else if (typeof ts === 'number' || typeof ts === 'string') d = new Date(ts);
  } catch (_) { d = null; }
  return d instanceof Date && Number.isFinite(d.getTime()) ? d : null;
}

// Número finito ou null (não aceita bool/null/objeto: Number(true) seria 1)
export function num(v) {
  if (typeof v !== 'number') return null;
  return Number.isFinite(v) ? v : null;
}

// Texto curto e seguro para exibição (o esc é feito no ponto de uso)
export function txt(v, max = 120) {
  if (v === null || v === undefined) return '';
  if (typeof v !== 'string' && typeof v !== 'number') return '';
  const s = String(v);
  return s.length > max ? s.slice(0, max) + '…' : s;
}

export function formatDataHora(d) {
  if (!d) return '—';
  return d.toLocaleDateString('pt-BR') + ' ' + d.toLocaleTimeString('pt-BR', { hour: '2-digit', minute: '2-digit' });
}

export function isOnline(d, agoraMs = Date.now()) {
  const dt = tsToDate(d?.ultimo_contato);
  if (!dt) return false;
  const diff = agoraMs - dt.getTime();
  return diff >= -5 * 60 * 1000 && diff < ONLINE_MS; // tolera relógio levemente adiantado
}

export function statusAprovacao(d) {
  const s = d?.status_aprovacao;
  return (s === 'aprovado' || s === 'revogado' || s === 'pendente') ? s : 'pendente';
}

// RustDesk ID: só letras/dígitos (IDs numéricos ou alias), até 32
export function rustdeskIdValido(id) {
  return typeof id === 'string' && /^[A-Za-z0-9]{1,32}$/.test(id);
}

export function rustdeskLink(id) {
  return rustdeskIdValido(id) ? `rustdesk://${id}` : null;
}

// Coordenadas validadas; retorna null se inválidas
export function coordenadas(loc) {
  const lat = num(loc?.lat);
  const lon = num(loc?.lon);
  if (lat === null || lon === null) return null;
  if (lat < -90 || lat > 90 || lon < -180 || lon > 180) return null;
  return { lat, lon };
}

export function osmLink(loc) {
  const c = coordenadas(loc);
  if (!c) return null;
  const la = c.lat.toFixed(6), lo = c.lon.toFixed(6);
  return `https://www.openstreetmap.org/?mlat=${la}&mlon=${lo}#map=16/${la}/${lo}`;
}

// ── Badges ───────────────────────────────────────────────────
export function badgeAprovacao(d) {
  const s = statusAprovacao(d);
  const map = {
    pendente: ['badge-warning', 'fa-hourglass-half', 'Pendente'],
    aprovado: ['badge-success', 'fa-circle-check',   'Aprovado'],
    revogado: ['badge-danger',  'fa-ban',            'Revogado'],
  };
  const [cls, icon, label] = map[s];
  return `<span class="badge ${cls}"><i class="fa-solid ${icon}"></i> ${label}</span>`;
}

function badgeConexao(d, agoraMs) {
  const dt = tsToDate(d?.ultimo_contato);
  const online = isOnline(d, agoraMs);
  const badge = online
    ? '<span class="badge badge-success"><i class="fa-solid fa-circle" style="font-size:7px;"></i> Online</span>'
    : '<span class="badge badge-muted"><i class="fa-regular fa-circle" style="font-size:7px;"></i> Offline</span>';
  return `${badge}<div class="equip-meta">${esc(dt ? formatDataHora(dt) : 'sem contato')}</div>`;
}

function selos(d) {
  const out = [];
  if (d?.diagnostico_ativo === true) {
    const procs = Array.isArray(d.diagnostico_processos)
      ? d.diagnostico_processos.slice(0, 10).map(p => txt(p, 60)).filter(Boolean)
      : [];
    const title = procs.length ? 'Processos: ' + procs.join(', ') : 'Diagnóstico ativo';
    out.push(`<span class="badge badge-warning disp-selo" title="${esc(title)}"><i class="fa-solid fa-stethoscope"></i> DIAGNÓSTICO</span>`);
  }
  if (d?.remoto_bloqueado === true) {
    out.push('<span class="badge badge-danger disp-selo"><i class="fa-solid fa-lock"></i> REMOTO BLOQUEADO</span>');
  }
  return out.length ? `<div class="disp-selos">${out.join('')}</div>` : '';
}

function recursos(d) {
  const linhas = [];
  const dl = num(d?.disco_livre_gb), dt = num(d?.disco_total_gb);
  if (dl !== null || dt !== null) {
    const pouco = dl !== null && dt !== null && dt > 0 && dl / dt < 0.1;
    const s = `${dl !== null ? dl.toFixed(1) : '?'} / ${dt !== null ? dt.toFixed(1) : '?'} GB`;
    linhas.push(`<div${pouco ? ' class="disp-alerta"' : ''}><i class="fa-solid fa-hard-drive"></i> ${esc(s)}</div>`);
  }
  const rl = num(d?.ram_livre_mb), rt = num(d?.ram_total_mb);
  if (rl !== null || rt !== null) {
    const s = `${rl !== null ? (rl / 1024).toFixed(1) : '?'} / ${rt !== null ? (rt / 1024).toFixed(1) : '?'} GB`;
    linhas.push(`<div><i class="fa-solid fa-memory"></i> ${esc(s)}</div>`);
  }
  const bat = num(d?.bateria_pct);
  if (bat !== null) {
    if (bat === -1) linhas.push('<div><i class="fa-solid fa-plug"></i> Sem bateria</div>');
    else if (bat >= 0 && bat <= 100) {
      const icon = bat < 20 ? 'fa-battery-quarter' : bat < 60 ? 'fa-battery-half' : 'fa-battery-full';
      linhas.push(`<div${bat < 20 ? ' class="disp-alerta"' : ''}><i class="fa-solid ${icon}"></i> ${esc(Math.round(bat))}%</div>`);
    }
  }
  const up = num(d?.uptime_horas);
  if (up !== null && up >= 0) linhas.push(`<div class="equip-meta">Ligado há ${esc(up.toFixed(1))} h</div>`);
  return linhas.length ? `<div class="disp-recursos">${linhas.join('')}</div>` : '<span class="text-muted text-sm">—</span>';
}

function rustdesk(d) {
  const id = d?.rustdesk_id;
  if (id === undefined || id === null || id === '') return '<span class="text-muted text-sm">—</span>';
  const link = rustdeskLink(id);
  if (!link) {
    return `<span class="text-muted text-sm" title="ID com caracteres inválidos">${esc(txt(id, 32))}</span>`;
  }
  return `<a class="disp-rustdesk" href="${esc(link)}" title="Abrir no RustDesk"><i class="fa-solid fa-display"></i> ${esc(id)}</a>`;
}

function equipamentoVinculado(d, ctx) {
  const eid = d?.equipamento_id;
  if (typeof eid !== 'string' || !eid) return '<span class="text-muted text-sm">—</span>';
  const equip = ctx?.equipamentos?.get ? ctx.equipamentos.get(eid) : null;
  const nome = equip ? (equip.nome || equip.nome_pc || eid) : eid;
  const revogado = statusAprovacao(d) === 'revogado';
  return `<div class="equip-name"${revogado ? ' style="opacity:.55;"' : ''}>${esc(txt(nome, 120))}</div>`
    + (equip ? (equip.patrimonio ? `<div class="equip-meta">${esc(txt(equip.patrimonio, 60))}</div>` : '')
             : '<div class="equip-meta">não encontrado</div>')
    + (revogado ? '<div class="equip-meta">vínculo removido</div>' : '');
}

function acoes(d, ctx) {
  const id = jsArg(d?.id);
  const s = statusAprovacao(d);
  const b = [];
  if (ctx?.podeEditar) {
    if (s !== 'aprovado') {
      b.push(`<button class="btn-icon-sm ok" title="Aprovar" onclick="abrirAprovar(${id})"><i class="fa-solid fa-check"></i></button>`);
    }
    if (s === 'aprovado') {
      b.push(`<button class="btn-icon-sm warn" title="Revogar" onclick="revogarDispositivo(${id})"><i class="fa-solid fa-ban"></i></button>`);
    }
  }
  if (ctx?.podeLocalizacao) {
    b.push(`<button class="btn-icon-sm" title="Localização" onclick="abrirLocalizacao(${id})"><i class="fa-solid fa-location-dot"></i></button>`);
  }
  if (ctx?.isAdmin) {
    b.push(`<button class="btn-icon-sm del" title="Excluir" onclick="excluirDispositivo(${id})"><i class="fa-solid fa-trash"></i></button>`);
  }
  if (!b.length) return '<span class="text-muted text-sm">—</span>';
  return `<div class="action-btns" style="justify-content:center;">${b.join('')}</div>`;
}

// ── Linha da tabela ──────────────────────────────────────────
// ctx: { agoraMs, equipamentos: Map<id, equip>, podeEditar, podeLocalizacao, isAdmin }
export function renderLinhaDispositivo(d, ctx = {}) {
  const agoraMs = num(ctx.agoraMs) ?? Date.now();
  const tipo = d?.tipo === 'notebook' ? 'fa-laptop' : 'fa-desktop';
  const host = txt(d?.hostname, 80) || '(sem hostname)';
  const versoes = [];
  if (d?.versao_quiosque) versoes.push('Quiosque ' + txt(d.versao_quiosque, 20));
  if (d?.versao_agente)   versoes.push('Agente ' + txt(d.versao_agente, 20));

  return `
    <tr>
      <td>
        <div class="equip-name"><i class="fa-solid ${tipo}" style="color:var(--text-muted);margin-right:6px;"></i>${esc(host)}</div>
        <div class="equip-meta">${esc(txt(d?.mac_address, 64) || 'MAC —')}${d?.ip_local ? ' · ' + esc(txt(d.ip_local, 64)) : ''}</div>
        ${selos(d)}
      </td>
      <td>${badgeAprovacao(d)}</td>
      <td>${badgeConexao(d, agoraMs)}</td>
      <td>
        <div>${esc(txt(d?.sistema, 120) || '—')}</div>
        <div class="equip-meta">${esc(versoes.join(' · '))}</div>
      </td>
      <td>${esc(txt(d?.usuario_windows, 100) || '—')}</td>
      <td>${recursos(d)}</td>
      <td>${rustdesk(d)}</td>
      <td>${equipamentoVinculado(d, ctx)}</td>
      <td style="text-align:center;">${acoes(d, ctx)}</td>
    </tr>`;
}

// ── Localização (modal) ──────────────────────────────────────
function fonteLabel(f) {
  if (f === 'gps') return 'GPS';
  if (f === 'windows') return 'Windows';
  return txt(f, 20) || '—';
}

export function renderLinhaLocalizacao(loc) {
  const dt = tsToDate(loc?.quando);
  const prec = num(loc?.precisao_m);
  const link = osmLink(loc);
  const c = coordenadas(loc);
  return `
    <tr>
      <td>${esc(dt ? formatDataHora(dt) : '—')}</td>
      <td>${prec !== null && prec >= 0 ? esc('± ' + Math.round(prec) + ' m') : '—'}</td>
      <td>${esc(fonteLabel(loc?.fonte))}</td>
      <td>${link
        ? `<a href="${esc(link)}" target="_blank" rel="noopener noreferrer">${esc(c.lat.toFixed(5) + ', ' + c.lon.toFixed(5))} <i class="fa-solid fa-arrow-up-right-from-square"></i></a>`
        : '<span class="text-muted text-sm">coordenadas inválidas</span>'}</td>
    </tr>`;
}

export function renderLocalizacaoAtual(loc) {
  if (!loc) return '<p class="text-muted text-sm">Nenhuma posição atual registrada.</p>';
  const dt = tsToDate(loc.quando);
  const prec = num(loc.precisao_m);
  const link = osmLink(loc);
  const c = coordenadas(loc);
  if (!link) return '<p class="text-muted text-sm">Posição atual com coordenadas inválidas.</p>';
  return `
    <div class="alert-box success" style="margin-bottom:0;">
      <i class="fa-solid fa-location-crosshairs" style="margin-top:2px;"></i>
      <div class="alert-body">
        <strong>${esc(c.lat.toFixed(5) + ', ' + c.lon.toFixed(5))}</strong><br>
        <span>${esc(dt ? formatDataHora(dt) : 'data desconhecida')} · ${esc(prec !== null && prec >= 0 ? '± ' + Math.round(prec) + ' m' : 'precisão desconhecida')} · ${esc(fonteLabel(loc.fonte))}</span><br>
        <a href="${esc(link)}" target="_blank" rel="noopener noreferrer">Abrir no OpenStreetMap <i class="fa-solid fa-arrow-up-right-from-square"></i></a>
      </div>
    </div>`;
}

// ── Busca (texto plano, sem HTML) ────────────────────────────
export function textoBusca(d, equip) {
  return [d?.hostname, d?.mac_address, d?.usuario_windows, d?.rustdesk_id, d?.ip_local, d?.sistema,
          equip?.nome, equip?.patrimonio]
    .map(v => (typeof v === 'string' ? v : '').toLowerCase()).join(' ');
}
