// ============================================================
//  comum.js — Funções usadas por mais de uma tela do módulo
//  (celulares.html e responsaveis.html). Ter um lugar só evita
//  copiar e colar código — e corrigir um bug em um lugar só.
// ============================================================
import { db, auth } from '../firebase-config.js';
import { onAuthStateChanged } from 'https://www.gstatic.com/firebasejs/11.7.1/firebase-auth.js';
import { doc, getDoc } from 'https://www.gstatic.com/firebasejs/11.7.1/firebase-firestore.js';

/**
 * Espera o login e confere se o usuário está em autorizados/{uid}.
 * - Autorizado: chama aoLiberar(usuario).
 * - Não autorizado: mostra o aviso com o UID (elementos #avisoAcesso,
 *   #uidUsuario e #btnCopiarUid da página) e esconde os seletores em esconder.
 */
export function aguardarAutorizacao(aoLiberar, esconder = []) {
  onAuthStateChanged(auth, async (usuario) => {
    if (!usuario) return;   // o auth.js já manda para o login

    // Na v2, o auth.js confere o perfil do painel (usuarios/{uid}) e cria a promessa
    // window.authReady. Se o perfil não estiver liberado, ele já desloga a pessoa.
    if (window.authReady) await window.authReady;
    if (window.isActiveUser === false || !auth.currentUser) return;

    let autorizado = false;
    try {
      autorizado = (await getDoc(doc(db, 'autorizados', usuario.uid))).exists();
    } catch (erro) {
      // "permission-denied" aqui também significa "não autorizado".
      console.warn('Verificação de autorização falhou:', erro.code);
    }

    if (autorizado) {
      aoLiberar(usuario);
      return;
    }
    document.getElementById('avisoAcesso').hidden = false;
    document.getElementById('uidUsuario').textContent = usuario.uid;
    esconder.forEach((sel) => document.querySelectorAll(sel).forEach((el) => { el.hidden = true; }));
    document.getElementById('btnCopiarUid').onclick = async () => {
      await navigator.clipboard.writeText(usuario.uid);
      window.showToast?.('UID copiado.');
    };
  });
}

/** Troca < > & " ' por códigos HTML, para texto do banco nunca virar código na tela. */
export function escapar(texto) {
  return String(texto ?? '').replace(/[&<>"']/g, (c) => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c]));
}

/** Data do Firestore (Timestamp) ou Date → "11/12/2026". */
export function formatarData(valor) {
  const d = valor?.toDate ? valor.toDate() : (valor instanceof Date ? valor : null);
  return d ? d.toLocaleDateString('pt-BR') : '—';
}

/** "2026-12-11" (valor de <input type="date">) → Date ao meio-dia local (evita virar o dia por fuso). */
export function dataDoInput(texto) {
  if (!texto) return null;
  const [a, m, d] = texto.split('-').map(Number);
  return new Date(a, m - 1, d, 12, 0, 0);
}

/** Date → "2026-12-11" para preencher <input type="date">. */
export function dataParaInput(data = new Date()) {
  const p = (n) => String(n).padStart(2, '0');
  return `${data.getFullYear()}-${p(data.getMonth() + 1)}-${p(data.getDate())}`;
}
