// ============================================================
//  responsaveis.js — Cadastro de responsáveis pelos celulares
// ------------------------------------------------------------
//  Coleção: responsaveis/{id automático}
//   { nome, tipoVinculo: 'CLT'|'PJ', documento (só números/letras),
//     setor, ativo, criadoEm/Por, atualizadoEm/Por }
//
//  Por que o ID é automático e não o CPF?
//  O ID do documento aparece em links, logs e em outras coleções
//  (vinculos guarda o responsavelId). Usar o CPF como ID espalharia
//  o número pelo sistema; com um ID aleatório, o CPF fica num lugar só.
// ============================================================
import { db, auth } from '../firebase-config.js';
import {
  collection, doc, addDoc, updateDoc, deleteDoc, onSnapshot,
  query, where, getDocs, limit, serverTimestamp
} from 'https://www.gstatic.com/firebasejs/11.7.1/firebase-firestore.js';
import {
  validarDocumento, formatarDocumento, mascararDocumento, somenteDigitos, limparCNPJ
} from './documentos.js';
import { aguardarAutorizacao, escapar, formatarData } from './comum.js';

const $ = (id) => document.getElementById(id);

let responsaveis = [];      // cópia local, atualizada em tempo real
let aparelhoAtualPor = {};  // { responsavelId: celular } — quem está com qual aparelho hoje
let editandoId = null;

// ============================================================
//  1. INÍCIO: só depois de confirmar a autorização
// ============================================================
aguardarAutorizacao(() => {
  onSnapshot(collection(db, 'responsaveis'), (snap) => {
    responsaveis = snap.docs.map((d) => ({ id: d.id, ...d.data() }));
    // Ordem alfabética; localeCompare respeita acentos ("Ângela" junto com "Ana").
    responsaveis.sort((a, b) => (a.nome || '').localeCompare(b.nome || '', 'pt-BR'));
    atualizarSetores();
    renderizar();
  }, (erro) => mostrarErroLista(erro));

  // Também ouvimos os celulares, só para mostrar "está com o aparelho X" em cada pessoa.
  onSnapshot(collection(db, 'celulares'), (snap) => {
    aparelhoAtualPor = {};
    snap.docs.forEach((d) => {
      const c = d.data();
      if (c.responsavelAtual?.id) aparelhoAtualPor[c.responsavelAtual.id] = { id: d.id, ...c };
    });
    renderizar();
  });

  if (new URLSearchParams(location.search).has('novo')) abrirFormulario();
}, ['#btnNovoResponsavel', '#fabNovo', '.filtros-celular', '#listaResponsaveis']);

function mostrarErroLista(erro) {
  console.error(erro);
  $('listaResponsaveis').innerHTML = `<div class="empty-state"><h3>Erro ao carregar</h3><p>${escapar(erro.message)}</p></div>`;
}

// ============================================================
//  2. LISTA (com documento MASCARADO — LGPD)
// ============================================================
function renderizar() {
  const termo = $('campoBusca').value.trim().toLowerCase();
  const filtro = $('filtroTipo').value;

  const lista = responsaveis.filter((r) => {
    if (filtro === 'inativos') { if (r.ativo !== false) return false; }
    else {
      if (r.ativo === false) return false;            // inativos só aparecem no filtro próprio
      if (filtro && r.tipoVinculo !== filtro) return false;
    }
    return !termo || `${r.nome} ${r.setor}`.toLowerCase().includes(termo);
  });

  const ativos = responsaveis.filter((r) => r.ativo !== false).length;
  $('subtitleCount').textContent = `${ativos} ativo(s) · ${responsaveis.length - ativos} inativo(s)`;

  if (!lista.length) {
    $('listaResponsaveis').innerHTML = `
      <div class="empty-state"><i class="fa-solid fa-users"></i>
        <h3>${responsaveis.length ? 'Ninguém encontrado' : 'Nenhum responsável cadastrado'}</h3>
        <p>${responsaveis.length ? 'Ajuste a busca ou o filtro.' : 'Toque em "Novo responsável" para começar.'}</p>
      </div>`;
    return;
  }

  $('listaResponsaveis').innerHTML = lista.map((r) => {
    const cel = aparelhoAtualPor[r.id];
    return `
      <button class="cartao-celular" data-id="${escapar(r.id)}">
        <div class="cartao-topo">
          <span class="cartao-modelo">${escapar(r.nome)}</span>
          <span class="badge ${r.tipoVinculo === 'PJ' ? 'badge-warning' : 'badge-accent'}">${escapar(r.tipoVinculo)}</span>
        </div>
        <div class="cartao-sub">${escapar(r.setor || '')}${r.ativo === false ? ' · <b>inativo</b>' : ''}</div>
        <dl class="cartao-dados">
          <div><dt>${r.tipoVinculo === 'PJ' ? 'CNPJ' : 'CPF'}</dt><dd>${escapar(mascararDocumento(r.tipoVinculo, r.documento))}</dd></div>
          <div><dt>Aparelho atual</dt><dd>${cel ? escapar(cel.modelo) : '—'}</dd></div>
          <div><dt>Linha</dt><dd>${cel ? escapar(cel.linha || '—') : '—'}</dd></div>
        </dl>
      </button>`;
  }).join('');
}

$('listaResponsaveis').addEventListener('click', (e) => {
  const cartao = e.target.closest('.cartao-celular');
  if (cartao) abrirFormulario(responsaveis.find((r) => r.id === cartao.dataset.id));
});
$('campoBusca').addEventListener('input', renderizar);
$('filtroTipo').addEventListener('change', renderizar);

/** Preenche o <datalist> com os setores já usados (padroniza a escrita). */
function atualizarSetores() {
  const setores = [...new Set(responsaveis.map((r) => r.setor).filter(Boolean))].sort();
  $('listaSetores').innerHTML = setores.map((s) => `<option value="${escapar(s)}">`).join('');
}

// ============================================================
//  3. FORMULÁRIO
// ============================================================
const tipoSelecionado = () => document.querySelector('input[name="tipoVinculo"]:checked').value;

/** Troca rótulo, teclado e máscara do campo conforme CLT (CPF) ou PJ (CNPJ). */
function ajustarCampoDocumento() {
  const pj = tipoSelecionado() === 'PJ';
  $('rotuloDocumento').textContent = pj ? 'CNPJ *' : 'CPF *';
  $('fDocumento').placeholder = pj ? '00.000.000/0000-00' : '000.000.000-00';
  // CNPJ novo pode ter letras: no PJ o teclado precisa ser o de texto.
  $('fDocumento').inputMode = pj ? 'text' : 'numeric';
  $('fDocumento').value = formatarDocumento(tipoSelecionado(), $('fDocumento').value);
  validarAoVivo();
}

function validarAoVivo() {
  const valor = $('fDocumento').value;
  const dica = $('dicaDocumento');
  if (!valor.trim()) { dica.textContent = ''; dica.className = 'dica-campo'; return; }
  const tamanhoCompleto = tipoSelecionado() === 'PJ' ? limparCNPJ(valor).length >= 14 : somenteDigitos(valor).length >= 11;
  if (!tamanhoCompleto) { dica.textContent = ''; dica.className = 'dica-campo'; return; }  // ainda digitando
  const r = validarDocumento(tipoSelecionado(), valor);
  dica.textContent = r.valido ? '✓ Documento válido' : r.motivo;
  dica.className = `dica-campo ${r.valido ? 'ok' : 'erro'}`;
}

document.querySelectorAll('input[name="tipoVinculo"]').forEach((r) => r.addEventListener('change', ajustarCampoDocumento));
$('fDocumento').addEventListener('input', (e) => {
  e.target.value = formatarDocumento(tipoSelecionado(), e.target.value);
  validarAoVivo();
});

async function abrirFormulario(dados = null) {
  editandoId = dados?.id || null;
  $('formResponsavel').reset();
  $('formTitulo').textContent = dados ? 'Editar responsável' : 'Novo responsável';
  $('errosForm').hidden = true;
  $('btnExcluir').hidden = !dados;
  $('blocoHistorico').hidden = !dados;

  if (dados) {
    $('fNome').value = dados.nome || '';
    document.querySelector(`input[name="tipoVinculo"][value="${dados.tipoVinculo === 'PJ' ? 'PJ' : 'CLT'}"]`).checked = true;
    // Aqui (tela de edição, usuário autorizado) o documento aparece completo:
    // é preciso para conferir e corrigir.
    $('fDocumento').value = formatarDocumento(dados.tipoVinculo, dados.documento);
    $('fSetor').value = dados.setor || '';
    $('fAtivo').checked = dados.ativo !== false;
    carregarHistorico(dados.id);
  }
  ajustarCampoDocumento();
  $('formOverlay').classList.add('open');
}

function fecharFormulario() {
  $('formOverlay').classList.remove('open');
  if (location.search) history.replaceState(null, '', location.pathname);
}

$('btnNovoResponsavel').addEventListener('click', () => abrirFormulario());
$('fabNovo').addEventListener('click', () => abrirFormulario());
$('btnFecharForm').addEventListener('click', fecharFormulario);
$('btnCancelarForm').addEventListener('click', fecharFormulario);

/** Lista os aparelhos que a pessoa já teve (coleção vinculos). */
async function carregarHistorico(responsavelId) {
  const ul = $('historicoResponsavel');
  ul.innerHTML = '<li class="text-muted">Carregando...</li>';
  try {
    const snap = await getDocs(query(collection(db, 'vinculos'), where('responsavelId', '==', responsavelId)));
    const itens = snap.docs.map((d) => d.data())
      .sort((a, b) => (b.inicio?.toMillis?.() || 0) - (a.inicio?.toMillis?.() || 0));
    ul.innerHTML = itens.length
      ? itens.map((v) => `
          <li>
            <strong>${escapar(v.celularModelo || v.celularId)}</strong> · ${escapar(v.linha || 'sem linha')}<br>
            <span class="text-muted">${formatarData(v.inicio)} → ${v.ativo ? '<b>atual</b>' : formatarData(v.fim)}</span>
          </li>`).join('')
      : '<li class="text-muted">Nenhum aparelho vinculado até hoje.</li>';
  } catch (erro) {
    console.error(erro);
    ul.innerHTML = '<li class="text-muted">Não foi possível carregar o histórico.</li>';
  }
}

// ============================================================
//  4. SALVAR
// ============================================================
$('formResponsavel').addEventListener('submit', async (e) => {
  e.preventDefault();
  const botao = $('btnSalvar');
  botao.disabled = true;
  $('errosForm').hidden = true;

  try {
    const tipo = tipoSelecionado();
    const docValidado = validarDocumento(tipo, $('fDocumento').value);
    const dados = {
      nome: $('fNome').value.trim().replace(/\s+/g, ' '),
      tipoVinculo: tipo,
      documento: docValidado.documento || '',
      setor: $('fSetor').value.trim(),
      ativo: $('fAtivo').checked
    };

    const erros = [];
    if (dados.nome.length < 3) erros.push('Informe o nome completo.');
    if (!docValidado.valido) erros.push(`${tipo === 'PJ' ? 'CNPJ' : 'CPF'}: ${docValidado.motivo}`);
    if (!dados.setor) erros.push('Informe o setor.');

    // Mesmo documento cadastrado em outra pessoa?
    if (docValidado.valido) {
      const snap = await getDocs(query(collection(db, 'responsaveis'), where('documento', '==', dados.documento), limit(2)));
      const outro = snap.docs.find((d) => d.id !== editandoId);
      if (outro) erros.push(`Este documento já está cadastrado para ${outro.data().nome}.`);
    }
    if (erros.length) return mostrarErros(erros);

    const usuario = auth.currentUser.email;
    if (editandoId) {
      await updateDoc(doc(db, 'responsaveis', editandoId), { ...dados, atualizadoEm: serverTimestamp(), atualizadoPor: usuario });
      showToast('Responsável atualizado.');
    } else {
      await addDoc(collection(db, 'responsaveis'), {
        ...dados, criadoEm: serverTimestamp(), criadoPor: usuario, atualizadoEm: serverTimestamp(), atualizadoPor: usuario
      });
      showToast('Responsável cadastrado.');
    }
    fecharFormulario();
  } catch (erro) {
    console.error(erro);
    mostrarErros([erro.code === 'permission-denied'
      ? 'O banco recusou a gravação (sem permissão ou dados fora do padrão).'
      : `Erro inesperado: ${erro.message}`]);
  } finally {
    botao.disabled = false;
  }
});

function mostrarErros(erros) {
  const caixa = $('errosForm');
  caixa.innerHTML = `<strong>Corrija antes de salvar:</strong><ul>${erros.map((e) => `<li>${escapar(e)}</li>`).join('')}</ul>`;
  caixa.hidden = false;
  caixa.scrollIntoView({ behavior: 'smooth', block: 'center' });
}

// ============================================================
//  5. EXCLUIR (só quem nunca teve aparelho)
// ============================================================
// Quem já teve aparelho faz parte do histórico (e do termo assinado):
// em vez de excluir, marque como inativo.
$('btnExcluir').addEventListener('click', async () => {
  const snap = await getDocs(query(collection(db, 'vinculos'), where('responsavelId', '==', editandoId), limit(1)));
  if (!snap.empty) {
    mostrarErros(['Esta pessoa já teve aparelho vinculado e faz parte do histórico. Desmarque "Ativo" em vez de excluir.']);
    return;
  }
  $('confirmTexto').textContent = `${$('fNome').value}. Use só para corrigir um cadastro feito por engano.`;
  $('confirmOverlay').classList.add('open');
});
$('btnConfirmNao').addEventListener('click', () => $('confirmOverlay').classList.remove('open'));
$('btnConfirmSim').addEventListener('click', async () => {
  try {
    await deleteDoc(doc(db, 'responsaveis', editandoId));
    showToast('Responsável excluído.', 'warning');
    $('confirmOverlay').classList.remove('open');
    fecharFormulario();
  } catch (erro) {
    console.error(erro);
    showToast('Não foi possível excluir.', 'error');
  }
});
