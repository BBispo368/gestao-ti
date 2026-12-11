// ============================================================
//  linhas.js — Cadastro de linhas telefônicas e pendências
// ------------------------------------------------------------
//  Coleção: linhas/{11 dígitos}. O ID é o próprio número (37998750576),
//  então é impossível cadastrar a mesma linha duas vezes.
//   { numero: "(37) 99875-0576", usuarioAnotado, email,
//     slack, certtus, touch (true/false), situacao, observacoes }
//
//  A ligação com o aparelho NÃO é gravada aqui: ela é descoberta na hora,
//  procurando qual celular tem este número no campo "linha". Assim não
//  existe dado duplicado que possa ficar desatualizado.
//  Pendências de uma linha ativa:
//   - sem aparelho:    nenhum celular usa este número;
//   - sem responsável: o celular existe, mas não está vinculado a ninguém.
// ============================================================
import { db, auth } from '../firebase-config.js';
import {
  collection, doc, updateDoc, deleteDoc, onSnapshot, runTransaction, serverTimestamp
} from 'https://www.gstatic.com/firebasejs/11.7.1/firebase-firestore.js';
import { aguardarAutorizacao, escapar } from './comum.js';
import { formatarLinha, validarLinha, somenteDigitos } from './imei.js';

const $ = (id) => document.getElementById(id);
const SITUACAO = {
  ativa: { rotulo: 'Ativa', classe: 'badge-success' },
  sem_uso: { rotulo: 'Sem uso', classe: 'badge-info' },
  cancelada: { rotulo: 'Cancelada', classe: 'badge-muted' }
};
const PENDENCIA = {
  sem_aparelho: 'Sem aparelho',
  sem_responsavel: 'Sem responsável',
  completa: 'Completa',
  sem_uso: 'Sem uso / cancelada'
};

let linhas = [];
let celularPorNumero = new Map();   // "37998750576" → celular que usa este número
let editandoId = null;

aguardarAutorizacao(() => {
  ouvir();
  if (new URLSearchParams(location.search).has('novo')) abrirFormulario();
}, ['#btnNovaLinha', '#fabNovo', '.filtros-celular', '#resumoLinhas', '#listaLinhas']);

// ── Dados em tempo real (linhas + celulares) ─────────────────
function ouvir() {
  onSnapshot(collection(db, 'linhas'), (snap) => {
    linhas = snap.docs.map((d) => ({ id: d.id, ...d.data() }))
      .sort((a, b) => a.id.localeCompare(b.id));
    desenhar();
  }, (erro) => {
    console.error(erro);
    $('listaLinhas').innerHTML = `<div class="empty-state"><h3>Erro ao carregar</h3><p>${escapar(erro.message)}</p></div>`;
  });
  onSnapshot(collection(db, 'celulares'), (snap) => {
    celularPorNumero = new Map();
    snap.docs.forEach((d) => {
      const c = { id: d.id, ...d.data() };
      const num = somenteDigitos(c.linha);
      if (num && c.status !== 'baixado') celularPorNumero.set(num, c);
    });
    desenhar();
  }, (erro) => console.error('Erro ao ouvir celulares:', erro));
}

/** Classifica a linha numa das pendências (usado no filtro e nos contadores). */
function pendenciaDe(l) {
  if (l.situacao !== 'ativa') return 'sem_uso';
  const c = celularPorNumero.get(l.id);
  if (!c) return 'sem_aparelho';
  if (!c.responsavelAtual) return 'sem_responsavel';
  return 'completa';
}

// ── Lista ────────────────────────────────────────────────────
function desenhar() {
  const contagem = { sem_aparelho: 0, sem_responsavel: 0, completa: 0, sem_uso: 0 };
  linhas.forEach((l) => contagem[pendenciaDe(l)]++);
  $('subtitleCount').textContent = `${linhas.length} linha(s) cadastrada(s)`;
  $('resumoLinhas').innerHTML = `
    <button type="button" class="erro" data-filtro="sem_aparelho"><strong>${contagem.sem_aparelho}</strong><span>sem aparelho</span></button>
    <button type="button" class="aviso" data-filtro="sem_responsavel"><strong>${contagem.sem_responsavel}</strong><span>sem responsável</span></button>
    <button type="button" class="ok" data-filtro="completa"><strong>${contagem.completa}</strong><span>completas</span></button>
    <button type="button" data-filtro="sem_uso"><strong>${contagem.sem_uso}</strong><span>sem uso / canceladas</span></button>`;

  const termo = $('campoBusca').value.trim().toLowerCase();
  const termoDigitos = somenteDigitos(termo);
  const filtro = $('filtroPendencia').value;
  const visiveis = linhas.filter((l) => {
    if (filtro && pendenciaDe(l) !== filtro) return false;
    if (!termo) return true;
    const c = celularPorNumero.get(l.id);
    const texto = [l.usuarioAnotado, l.email, c?.modelo, c?.patrimonio, c?.responsavelAtual?.nome].join(' ').toLowerCase();
    return texto.includes(termo) || (termoDigitos.length >= 3 && l.id.includes(termoDigitos));
  });

  if (!visiveis.length) {
    $('listaLinhas').innerHTML = `<div class="empty-state"><i class="fa-solid fa-sim-card"></i>
      <h3>${linhas.length ? 'Nenhuma linha encontrada' : 'Nenhuma linha cadastrada'}</h3>
      <p>${linhas.length ? 'Ajuste a busca ou o filtro.' : 'Use "Importar" para trazer a sua planilha.'}</p></div>`;
    return;
  }

  $('listaLinhas').innerHTML = visiveis.map((l) => {
    const c = celularPorNumero.get(l.id);
    const st = SITUACAO[l.situacao] || SITUACAO.ativa;
    const pend = pendenciaDe(l);
    const apps = ['slack', 'certtus', 'touch'].filter((a) => l[a]).map((a) => a[0].toUpperCase() + a.slice(1));
    return `
      <button class="cartao-celular" data-id="${escapar(l.id)}">
        <div class="cartao-topo">
          <span class="cartao-modelo">${escapar(l.numero)}</span>
          <span class="badge ${st.classe}">${st.rotulo}</span>
        </div>
        <div class="cartao-sub">${escapar(l.usuarioAnotado || 'Usuário não anotado')}${l.email ? ' · ' + escapar(l.email) : ''}</div>
        <dl class="cartao-dados">
          <div><dt>Aparelho</dt><dd>${c ? escapar(`${c.modelo}${c.patrimonio ? ' · ' + c.patrimonio : ''}`) : '<span class="pendente">pendente</span>'}</dd></div>
          <div><dt>Responsável</dt><dd>${c?.responsavelAtual ? escapar(c.responsavelAtual.nome) : (c ? '<span class="pendente">pendente</span>' : '—')}</dd></div>
          <div><dt>Apps</dt><dd>${apps.length ? escapar(apps.join(', ')) : '—'}</dd></div>
        </dl>
        ${l.situacao === 'ativa' && pend !== 'completa' ? `<div class="cartao-pendencia">⚠ ${PENDENCIA[pend]}</div>` : ''}
      </button>`;
  }).join('');
}

$('listaLinhas').addEventListener('click', (e) => {
  const cartao = e.target.closest('.cartao-celular');
  if (cartao) abrirFormulario(linhas.find((l) => l.id === cartao.dataset.id));
});
$('resumoLinhas').addEventListener('click', (e) => {
  const b = e.target.closest('[data-filtro]');
  if (!b) return;
  // Tocar no contador filtra; tocar de novo no mesmo, limpa o filtro.
  $('filtroPendencia').value = $('filtroPendencia').value === b.dataset.filtro ? '' : b.dataset.filtro;
  desenhar();
});
$('campoBusca').addEventListener('input', desenhar);
$('filtroPendencia').addEventListener('change', desenhar);

// ── Formulário ───────────────────────────────────────────────
function abrirFormulario(l = null) {
  editandoId = l ? l.id : null;
  $('formLinha').reset();
  $('errosForm').hidden = true;
  $('formTitulo').textContent = l ? 'Editar linha' : 'Nova linha';
  $('fNumero').readOnly = !!l;               // o número é o ID: não muda
  $('btnExcluir').hidden = !l;
  if (l) {
    $('fNumero').value = l.numero;
    $('fUsuario').value = l.usuarioAnotado || '';
    $('fEmail').value = l.email || '';
    $('fSlack').checked = !!l.slack;
    $('fCerttus').checked = !!l.certtus;
    $('fTouch').checked = !!l.touch;
    $('fSituacao').value = l.situacao || 'ativa';
    $('fObs').value = l.observacoes || '';
  }

  // Mostra o aparelho/responsável que usam o número, com atalho para a ficha.
  const c = l && celularPorNumero.get(l.id);
  $('blocoUso').hidden = !l;
  $('usoLinha').innerHTML = c
    ? `<i class="fa-solid fa-mobile-screen"></i><div><strong>${escapar(c.modelo)}</strong> · patrimônio ${escapar(c.patrimonio || '—')}<br>
       <span class="text-muted">${c.responsavelAtual ? 'Com ' + escapar(c.responsavelAtual.nome) : 'Sem responsável vinculado'}</span><br>
       <a href="celulares.html?id=${encodeURIComponent(c.id)}">Abrir ficha do aparelho</a></div>`
    : '<i class="fa-solid fa-triangle-exclamation"></i><div>Nenhum aparelho usa este número. Ao cadastrar o celular, escolha esta linha no campo <b>Linha</b>.</div>';
  $('formOverlay').classList.add('open');
}

function fecharFormulario() {
  $('formOverlay').classList.remove('open');
  if (location.search) history.replaceState(null, '', location.pathname);
}
$('btnNovaLinha').addEventListener('click', () => abrirFormulario());
$('fabNovo').addEventListener('click', () => abrirFormulario());
$('btnFecharForm').addEventListener('click', fecharFormulario);
$('btnCancelarForm').addEventListener('click', fecharFormulario);
$('fNumero').addEventListener('input', (e) => { e.target.value = formatarLinha(e.target.value); });

function mostrarErros(erros) {
  $('errosForm').innerHTML = `<ul>${erros.map((e) => `<li>${escapar(e)}</li>`).join('')}</ul>`;
  $('errosForm').hidden = false;
}

$('formLinha').addEventListener('submit', async (e) => {
  e.preventDefault();
  const digitos = somenteDigitos($('fNumero').value);
  const dados = {
    numero: formatarLinha(digitos),
    usuarioAnotado: $('fUsuario').value.trim().replace(/\s+/g, ' '),
    email: $('fEmail').value.trim().toLowerCase(),
    slack: $('fSlack').checked,
    certtus: $('fCerttus').checked,
    touch: $('fTouch').checked,
    situacao: $('fSituacao').value,
    observacoes: $('fObs').value.trim()
  };
  const erros = [];
  const rl = validarLinha(digitos);
  if (!digitos) erros.push('Informe o número.');
  else if (!rl.valido) erros.push(rl.motivo);
  if (dados.email && !/^[^\s@]+@[^\s@]+\.[^\s@]+$/.test(dados.email)) erros.push('E-mail inválido.');
  if (erros.length) return mostrarErros(erros);

  const botao = $('btnSalvar');
  botao.disabled = true;
  const usuario = auth.currentUser.email;
  try {
    if (editandoId) {
      await updateDoc(doc(db, 'linhas', editandoId), { ...dados, atualizadoEm: serverTimestamp(), atualizadoPor: usuario });
      showToast('Linha atualizada.');
    } else {
      // Transação: se o número já existir, avisa em vez de sobrescrever.
      const ref = doc(db, 'linhas', digitos);
      await runTransaction(db, async (tx) => {
        if ((await tx.get(ref)).exists()) throw new Error('LINHA_DUPLICADA');
        tx.set(ref, { ...dados, criadoEm: serverTimestamp(), criadoPor: usuario, atualizadoEm: serverTimestamp(), atualizadoPor: usuario });
      });
      showToast('Linha cadastrada.');
    }
    fecharFormulario();
  } catch (erro) {
    console.error(erro);
    mostrarErros([erro.message === 'LINHA_DUPLICADA' ? 'Esta linha já está cadastrada.'
      : erro.code === 'permission-denied' ? 'O banco recusou a gravação (sem permissão ou dados fora do padrão).'
      : `Erro inesperado: ${erro.message}`]);
  } finally {
    botao.disabled = false;
  }
});

$('btnExcluir').addEventListener('click', async () => {
  const c = celularPorNumero.get(editandoId);
  if (c) return mostrarErros([`O aparelho ${c.modelo} (patrimônio ${c.patrimonio || '—'}) usa esta linha. Tire a linha do aparelho antes, ou marque a linha como "Cancelada".`]);
  if (!confirm('Excluir esta linha do cadastro? (Isto não cancela a linha na operadora.)')) return;
  try {
    await deleteDoc(doc(db, 'linhas', editandoId));
    showToast('Linha excluída.');
    fecharFormulario();
  } catch (erro) {
    console.error(erro);
    mostrarErros(['Não foi possível excluir.']);
  }
});
