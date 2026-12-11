// ============================================================
//  utils.js — Helpers de segurança para renderização
// ============================================================

const HTML_ESCAPES = { '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' };

// Escapa qualquer valor para uso seguro dentro de HTML (texto ou atributo).
export function esc(value) {
  return String(value ?? '').replace(/[&<>"']/g, c => HTML_ESCAPES[c]);
}

// Gera um argumento JS seguro para handlers inline: onclick="fn(${jsArg(id)})".
// JSON.stringify protege o contexto JS; esc protege o contexto do atributo HTML.
export function jsArg(value) {
  return esc(JSON.stringify(String(value ?? '')));
}

// Célula de CSV segura (CSV/Formula injection): texto vindo do banco (nome de usuário,
// hostname, observações...) que começa com = + - @ TAB ou CR vira fórmula no Excel/
// LibreOffice. Prefixa ' nesses casos, duplica aspas e sempre envolve em aspas.
export function csvCell(value) {
  let s = String(value ?? '');
  if (/^[=+\-@\t\r]/.test(s)) s = "'" + s;
  return '"' + s.replace(/"/g, '""') + '"';
}

// ── Limite das listas em tempo real (A2-09) ──────────────────
// Listeners de equipamentos / periféricos / manutenções usam limit(LIMITE_LISTA): um
// painel de empresa pequena não passa disso, e o limite evita que um volume anormal
// (dados lixo, script) faça cada abertura de página ler a coleção inteira (cota Spark).
// Se o limite for atingido, mostra um aviso visível no topo da página.
export const LIMITE_LISTA = 1000;

const limitesAtingidos = new Map();   // chave -> rótulo

export function avisoLimite(chave, tamanho, rotulo, limite = LIMITE_LISTA) {
  if (typeof document === 'undefined') return;
  if (tamanho >= limite) limitesAtingidos.set(chave, rotulo);
  else limitesAtingidos.delete(chave);

  let el = document.getElementById('avisoLimiteLista');
  if (!limitesAtingidos.size) { if (el) el.remove(); return; }
  if (!el) {
    el = document.createElement('div');
    el.id = 'avisoLimiteLista';
    el.setAttribute('role', 'alert');
    el.style.cssText = 'margin:0 0 16px;padding:10px 14px;border-radius:8px;' +
      'background:rgba(245,158,11,.12);border:1px solid #f59e0b;color:#f59e0b;font-size:13px;';
    const alvo = document.querySelector('.main-content') || document.body;
    alvo.insertBefore(el, alvo.firstChild);
  }
  // textContent: nada vira HTML
  el.textContent = `Atenção: o limite de ${limite} registros foi atingido em ` +
    `${[...limitesAtingidos.values()].join(', ')}. A lista está INCOMPLETA (totais, buscas e ` +
    'exportação consideram só os registros carregados). Fale com a TI: verifique registros ' +
    'duplicados/lixo ou aumente o limite.';
}

// ── Limites de texto das movimentações (movBaseValida em firestore.rules, A2-12) ──
export const LIM_MOV = Object.freeze({
  equipamento_id: 64, equipamento_nome: 120, usuario_nome: 100, usuario_setor: 100,
  nome_pc: 80, mac_address: 64, acao: 40, origem: 40, observacoes: 500
});

// Texto aparado e cortado em `max` caracteres (não-texto vira '')
export function cortar(v, max) {
  return (typeof v === 'string' ? v : (v == null ? '' : String(v))).trim().slice(0, max);
}
