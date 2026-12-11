// ============================================================
//  etiquetas.js — Etiquetas de patrimônio com QR Code
// ------------------------------------------------------------
//  Cada etiqueta tem:
//   - um QR que abre celulares.html?id=IMEI1 (a ficha do aparelho);
//   - o número do patrimônio em destaque e o modelo.
//  LGPD: a etiqueta NÃO mostra nome, CPF nem linha. Quem lê o QR sem
//  login cai na tela de login; sem estar em autorizados/, não vê nada.
//
//  Fluxo: escolher aparelhos e tamanho → pré-visualização → Imprimir
//  (o CSS @media print esconde menu e opções e deixa só a folha).
// ============================================================
import { db } from '../firebase-config.js';
import { collection, getDocs } from 'https://www.gstatic.com/firebasejs/11.7.1/firebase-firestore.js';
import { aguardarAutorizacao, escapar } from './comum.js';

const $ = (id) => document.getElementById(id);
let aparelhos = [];
const selecionados = new Set();   // IDs (IMEI 1) marcados para imprimir

aguardarAutorizacao(carregar, ['#opcoesEtiqueta', '#folhaEtiquetas', '#btnImprimir']);

async function carregar() {
  // Leitura única (getDocs): a tela de etiquetas não precisa de atualização em tempo real.
  const snap = await getDocs(collection(db, 'celulares'));
  aparelhos = snap.docs.map((d) => ({ id: d.id, ...d.data() }))
    .filter((c) => c.status !== 'baixado')
    // Ordena pelo patrimônio como número quando der (0947 antes de 1001), senão como texto.
    .sort((a, b) => (a.patrimonio || '').localeCompare(b.patrimonio || '', 'pt-BR', { numeric: true }));

  // etiquetas.html?ids=IMEI1,IMEI2 (botão da ficha) já vem com esses marcados; sem ids, marca todos.
  const pedidos = new URLSearchParams(location.search).get('ids');
  const lista = pedidos ? pedidos.split(',') : aparelhos.map((c) => c.id);
  lista.forEach((id) => { if (aparelhos.some((c) => c.id === id)) selecionados.add(id); });

  $('subtitleCount').textContent = `${aparelhos.length} aparelho(s) disponíveis (baixados ficam de fora)`;
  desenharSelecao();
  desenharFolha();
}

// ── Lista de escolha (só na tela) ────────────────────────────
function desenharSelecao() {
  const termo = $('buscaEtiqueta').value.trim().toLowerCase();
  const visiveis = aparelhos.filter((c) =>
    !termo || [c.patrimonio, c.modelo, c.imei1].join(' ').toLowerCase().includes(termo));
  $('listaSelecao').innerHTML = visiveis.map((c) => `
    <li><label class="check-linha">
      <input type="checkbox" data-id="${escapar(c.id)}" ${selecionados.has(c.id) ? 'checked' : ''}>
      <span><strong>${escapar(c.patrimonio || 'SEM PATRIMÔNIO')}</strong> · ${escapar(c.modelo)}
        <span class="text-muted">· IMEI ${escapar(c.imei1)}</span></span>
    </label></li>`).join('') || '<li class="text-muted">Nenhum aparelho encontrado.</li>';
  $('contagemSelecao').textContent = `${selecionados.size} selecionado(s)`;
}

$('listaSelecao').addEventListener('change', (e) => {
  const id = e.target.dataset.id;
  if (!id) return;
  e.target.checked ? selecionados.add(id) : selecionados.delete(id);
  $('contagemSelecao').textContent = `${selecionados.size} selecionado(s)`;
  desenharFolha();
});
$('buscaEtiqueta').addEventListener('input', desenharSelecao);
$('btnMarcarTodos').addEventListener('click', () => { aparelhos.forEach((c) => selecionados.add(c.id)); desenharSelecao(); desenharFolha(); });
$('btnDesmarcarTodos').addEventListener('click', () => { selecionados.clear(); desenharSelecao(); desenharFolha(); });
$('tamanho').addEventListener('change', () => { $('folhaEtiquetas').className = `folha-etiquetas ${$('tamanho').value}`; });

// ── QR Code ──────────────────────────────────────────────────
/**
 * Gera o QR como SVG (desenho vetorial: fica nítido em qualquer impressora).
 * Nível de correção 'M' = ~15% da etiqueta pode estar riscada/suja e ainda lê.
 */
export function qrSvg(texto) {
  const qr = window.qrcode(0, 'M');   // 0 = escolhe o tamanho automaticamente
  qr.addData(texto);
  qr.make();
  return qr.createSvgTag({ cellSize: 4, margin: 8, scalable: true });   // margem de 2 "quadradinhos": ajuda a câmera a achar o QR
}

/** Endereço gravado no QR: a ficha do aparelho neste mesmo site. */
function linkDoAparelho(id) {
  return `${location.origin}/celulares.html?id=${encodeURIComponent(id)}`;
}

// ── Folha de etiquetas (tela e papel) ────────────────────────
function desenharFolha() {
  const escolhidos = aparelhos.filter((c) => selecionados.has(c.id));
  $('folhaEtiquetas').innerHTML = escolhidos.map((c) => `
    <div class="etiqueta">
      <div class="etiqueta-qr">${qrSvg(linkDoAparelho(c.id))}</div>
      <div class="etiqueta-texto">
        <span class="etiqueta-empresa">BOMBAS DIESEL BD · TI</span>
        <span class="etiqueta-rotulo">PATRIMÔNIO</span>
        <strong class="etiqueta-patrimonio">${escapar(c.patrimonio || '—')}</strong>
        <span class="etiqueta-modelo">${escapar(c.modelo || '')}</span>
      </div>
    </div>`).join('') || '<p class="text-muted nao-imprimir">Marque ao menos um aparelho.</p>';
  $('btnImprimir').disabled = !escolhidos.length;
}

$('btnImprimir').addEventListener('click', () => window.print());
