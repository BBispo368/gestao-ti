// ============================================================
//  celulares.js — Tela de cadastro de celulares corporativos
// ------------------------------------------------------------
//  Responsável por:
//   1. Conferir se o usuário logado está autorizado (LGPD).
//   2. Listar os aparelhos em tempo real (onSnapshot).
//   3. Abrir o formulário, ler códigos pela câmera e validar.
//   4. Preencher o modelo automaticamente pela tabela TAC.
//   5. Gravar sem permitir IMEI duplicado.
//
//  Coleções usadas no Firestore:
//   - celulares/{IMEI1}    → um documento por aparelho; o ID é o próprio IMEI 1
//   - modelos_tac/{TAC}    → "dicionário" TAC → modelo comercial + número do modelo
//   - autorizados/{UID}    → quem pode usar o módulo (criado só pelo Console)
// ============================================================
import { db, auth } from '../firebase-config.js';
import { onAuthStateChanged } from 'https://www.gstatic.com/firebasejs/11.7.1/firebase-auth.js';
import {
  collection, doc, getDoc, getDocs, setDoc, updateDoc, deleteDoc,
  onSnapshot, query, where, runTransaction, serverTimestamp
} from 'https://www.gstatic.com/firebasejs/11.7.1/firebase-firestore.js';
import { validarIMEI, extrairTAC, formatarLinha, validarLinha, somenteDigitos } from './imei.js';
import { abrirLeitor } from './scanner.js';

// ── Constantes ───────────────────────────────────────────────
// Guardamos no banco um "código" curto (em_uso) e mostramos um rótulo bonito.
// Assim, se um dia o texto mudar, não precisamos alterar os dados gravados.
const STATUS = {
  em_uso:     { rotulo: 'Em uso',     classe: 'badge-success' },
  estoque:    { rotulo: 'Estoque',    classe: 'badge-info' },
  manutencao: { rotulo: 'Manutenção', classe: 'badge-warning' },
  baixado:    { rotulo: 'Baixado',    classe: 'badge-muted' }
};

// ── Estado da tela ───────────────────────────────────────────
let celulares = [];        // cópia local da coleção, atualizada pelo onSnapshot
let editandoId = null;     // null = cadastro novo; senão, o IMEI do aparelho em edição
let tacAtual = null;       // { tac, dados } do IMEI 1 digitado (dados = null se TAC novo)
let modeloVeioDoTac = false; // true se os campos de modelo foram preenchidos automaticamente

// Atalho para pegar elementos pelo id.
const $ = (id) => document.getElementById(id);

// ============================================================
//  1. AUTORIZAÇÃO
// ============================================================
// O auth.js já manda para o login quem não está logado.
// Aqui esperamos o Firebase dizer QUEM é o usuário antes de consultar
// o banco — se consultarmos antes, as regras recusam (ainda sem login).
onAuthStateChanged(auth, async (usuario) => {
  if (!usuario) return;

  // Na v2, o auth.js confere o perfil do painel (usuarios/{uid}) e cria a promessa
  // window.authReady. Esperamos ela terminar: se o perfil não estiver liberado, o
  // auth.js já desloga a pessoa e não há por que consultar os celulares.
  if (window.authReady) await window.authReady;
  if (window.isActiveUser === false || !auth.currentUser) return;

  if (await estaAutorizado(usuario.uid)) {
    iniciarListaEmTempoReal();
    // Atalho do app instalado: celulares.html?novo=1 já abre o cadastro.
    if (new URLSearchParams(location.search).has('novo')) abrirFormulario();
  } else {
    mostrarAcessoNegado(usuario.uid);
  }
});

async function estaAutorizado(uid) {
  try {
    const snap = await getDoc(doc(db, 'autorizados', uid));
    return snap.exists();
  } catch (erro) {
    // "permission-denied" aqui também significa "não autorizado".
    console.warn('Verificação de autorização falhou:', erro.code);
    return false;
  }
}

function mostrarAcessoNegado(uid) {
  $('avisoAcesso').hidden = false;
  $('uidUsuario').textContent = uid;
  $('btnNovoCelular').hidden = true;
  $('fabNovo').hidden = true;
  $('subtitleCount').textContent = 'Sem acesso';
  $('listaCelulares').innerHTML = '';
  $('btnCopiarUid').onclick = async () => {
    await navigator.clipboard.writeText(uid);
    showToast('UID copiado.');
  };
}

// ============================================================
//  2. LISTAGEM EM TEMPO REAL
// ============================================================
function iniciarListaEmTempoReal() {
  // onSnapshot fica "escutando" a coleção: toda vez que alguém grava,
  // a função roda de novo e a tela se atualiza sozinha (inclusive em outro celular).
  onSnapshot(collection(db, 'celulares'), (snap) => {
    celulares = snap.docs.map((d) => ({ id: d.id, ...d.data() }));
    // Ordena no navegador (mais recentes primeiro). Evita precisar criar índice no Firestore.
    celulares.sort((a, b) => (b.atualizadoEm?.toMillis?.() || 0) - (a.atualizadoEm?.toMillis?.() || 0));
    atualizarIndicadores();
    renderizarLista();
  }, (erro) => {
    console.error('Erro ao ouvir celulares:', erro);
    $('listaCelulares').innerHTML = `<div class="empty-state"><h3>Erro ao carregar dados</h3><p>${escapar(erro.message)}</p></div>`;
  });
}

function atualizarIndicadores() {
  const contar = (s) => celulares.filter((c) => c.status === s).length;
  $('kTotal').textContent = celulares.length;
  $('kEmUso').textContent = contar('em_uso');
  $('kEstoque').textContent = contar('estoque');
  $('kManutencao').textContent = contar('manutencao');
  $('subtitleCount').textContent = `${celulares.length} aparelho(s) cadastrado(s)`;
}

function renderizarLista() {
  const termo = $('campoBusca').value.trim().toLowerCase();
  const termoDigitos = somenteDigitos(termo);
  const status = $('filtroStatus').value;

  const filtrados = celulares.filter((c) => {
    if (status && c.status !== status) return false;
    if (!termo) return true;
    const texto = [c.modelo, c.numeroModelo, c.patrimonio, c.serie, c.linha].join(' ').toLowerCase();
    // Também busca só pelos números (ex.: digitar "9999" acha a linha e o IMEI).
    const numeros = [c.imei1, c.imei2, somenteDigitos(c.linha)].join(' ');
    return texto.includes(termo) || (termoDigitos.length >= 3 && numeros.includes(termoDigitos));
  });

  if (!filtrados.length) {
    $('listaCelulares').innerHTML = `
      <div class="empty-state">
        <i class="fa-solid fa-mobile-screen"></i>
        <h3>${celulares.length ? 'Nenhum aparelho encontrado' : 'Nenhum aparelho cadastrado'}</h3>
        <p>${celulares.length ? 'Ajuste a busca ou o filtro.' : 'Toque em "Novo aparelho" para começar.'}</p>
      </div>`;
    return;
  }

  // Monta um "cartão" por aparelho. Todo texto vindo do banco passa por escapar()
  // para ninguém conseguir injetar HTML/JavaScript pelo campo de observações, por exemplo.
  $('listaCelulares').innerHTML = filtrados.map((c) => {
    const st = STATUS[c.status] || { rotulo: c.status || '—', classe: 'badge-muted' };
    return `
      <button class="cartao-celular" data-id="${escapar(c.id)}">
        <div class="cartao-topo">
          <span class="cartao-modelo">${escapar(c.modelo || 'Sem modelo')}</span>
          <span class="badge ${st.classe}">${st.rotulo}</span>
        </div>
        <div class="cartao-sub">${escapar(c.numeroModelo || '')}</div>
        <dl class="cartao-dados">
          <div><dt>IMEI 1</dt><dd>${escapar(c.imei1)}</dd></div>
          <div><dt>Patrimônio</dt><dd>${escapar(c.patrimonio || '—')}</dd></div>
          <div><dt>Linha</dt><dd>${escapar(c.linha || '—')}</dd></div>
        </dl>
      </button>`;
  }).join('');
}

// Um único "ouvinte" de clique na lista inteira (delegação de eventos):
// mais simples do que colocar um onclick em cada cartão.
$('listaCelulares').addEventListener('click', (e) => {
  const cartao = e.target.closest('.cartao-celular');
  if (cartao) abrirFormulario(celulares.find((c) => c.id === cartao.dataset.id));
});
$('campoBusca').addEventListener('input', renderizarLista);
$('filtroStatus').addEventListener('change', renderizarLista);

// ============================================================
//  3. FORMULÁRIO
// ============================================================
const CAMPOS = ['fImei1', 'fImei2', 'fSerie', 'fModelo', 'fNumeroModelo', 'fPatrimonio', 'fLinha', 'fStatus', 'fObs'];

function abrirFormulario(dados = null) {
  editandoId = dados ? dados.id : null;
  tacAtual = null;
  modeloVeioDoTac = false;

  $('formCelular').reset();
  $('formTitulo').textContent = dados ? 'Editar aparelho' : 'Novo aparelho';
  $('errosForm').hidden = true;
  $('dicaTac').hidden = true;
  ['dicaImei1', 'dicaImei2'].forEach((id) => { $(id).textContent = ''; $(id).className = 'dica-campo'; });

  // O IMEI 1 é o "nome" do documento no banco, então não pode ser trocado na edição.
  // Se foi digitado errado, exclua e cadastre de novo.
  $('fImei1').readOnly = !!dados;
  document.querySelector('[data-ler="fImei1"]').hidden = !!dados;
  $('btnExcluir').hidden = !dados;

  if (dados) {
    $('fImei1').value = dados.imei1 || '';
    $('fImei2').value = dados.imei2 || '';
    $('fSerie').value = dados.serie || '';
    $('fModelo').value = dados.modelo || '';
    $('fNumeroModelo').value = dados.numeroModelo || '';
    $('fPatrimonio').value = dados.patrimonio || '';
    $('fLinha').value = dados.linha || '';
    $('fStatus').value = dados.status || 'estoque';
    $('fObs').value = dados.observacoes || '';
    tacAtual = { tac: dados.tac || extrairTAC(dados.imei1), dados: null };
  }

  $('formOverlay').classList.add('open');
}

function fecharFormulario() {
  $('formOverlay').classList.remove('open');
  // Remove o ?novo=1 da barra de endereço, para não reabrir ao recarregar.
  if (location.search) history.replaceState(null, '', location.pathname);
}

$('btnNovoCelular').addEventListener('click', () => abrirFormulario());
$('fabNovo').addEventListener('click', () => abrirFormulario());
$('btnFecharForm').addEventListener('click', fecharFormulario);
$('btnCancelarForm').addEventListener('click', fecharFormulario);

// ── Validação ao vivo dos IMEIs (enquanto digita) ────────────
function mostrarDicaImei(campoId, dicaId) {
  const valor = $(campoId).value;
  const dica = $(dicaId);
  if (!valor.trim()) { dica.textContent = ''; dica.className = 'dica-campo'; return null; }
  const r = validarIMEI(valor);
  dica.textContent = r.valido ? '✓ IMEI válido' : r.motivo;
  dica.className = `dica-campo ${r.valido ? 'ok' : 'erro'}`;
  return r;
}

$('fImei1').addEventListener('input', () => {
  const r = mostrarDicaImei('fImei1', 'dicaImei1');
  if (r?.valido) buscarModeloPorTAC(r.imei);
});
$('fImei2').addEventListener('input', () => mostrarDicaImei('fImei2', 'dicaImei2'));

// Máscara da linha: (37) 99999-8888
$('fLinha').addEventListener('input', (e) => { e.target.value = formatarLinha(e.target.value); });

// Se o usuário mexer no modelo, ele deixa de ser "automático".
['fModelo', 'fNumeroModelo'].forEach((id) => $(id).addEventListener('input', () => { modeloVeioDoTac = false; }));

// ============================================================
//  4. TABELA DE MODELOS POR TAC
// ============================================================
async function buscarModeloPorTAC(imei) {
  const tac = extrairTAC(imei);
  const dica = $('dicaTac');
  try {
    const snap = await getDoc(doc(db, 'modelos_tac', tac));
    tacAtual = { tac, dados: snap.exists() ? snap.data() : null };

    if (snap.exists()) {
      const m = snap.data();
      // Só preenche se os campos estiverem vazios (ou se nós mesmos preenchemos antes),
      // para não apagar algo que o usuário digitou.
      const vazios = !$('fModelo').value.trim() && !$('fNumeroModelo').value.trim();
      if (vazios || modeloVeioDoTac) {
        $('fModelo').value = m.modelo || '';
        $('fNumeroModelo').value = m.numeroModelo || '';
        modeloVeioDoTac = true;
      }
      dica.innerHTML = `<i class="fa-solid fa-wand-magic-sparkles"></i> Modelo reconhecido pelo TAC <b>${tac}</b>.`;
      dica.className = 'dica-tac ok';
    } else {
      dica.innerHTML = `<i class="fa-solid fa-circle-info"></i> Modelo novo (TAC <b>${tac}</b>). Digite o nome e o número do modelo — da próxima vez o sistema preenche sozinho.`;
      dica.className = 'dica-tac novo';
    }
    dica.hidden = false;
  } catch (erro) {
    console.error('Erro ao consultar TAC:', erro);
  }
}

/**
 * Grava/atualiza a tabela TAC depois que o aparelho foi salvo.
 * - TAC novo: cria o registro.
 * - TAC existente com nome diferente: pergunta antes de sobrescrever
 *   (pode ter sido erro de digitação na primeira vez).
 */
async function salvarModeloTAC(tac, modelo, numeroModelo) {
  if (!tac) return;
  const ref = doc(db, 'modelos_tac', tac);
  const snap = await getDoc(ref);
  const novo = { modelo, numeroModelo, atualizadoEm: serverTimestamp(), atualizadoPor: auth.currentUser.email };

  if (!snap.exists()) {
    await setDoc(ref, { ...novo, tac });
    return;
  }
  const atual = snap.data();
  if (atual.modelo !== modelo || atual.numeroModelo !== numeroModelo) {
    const trocar = confirm(
      `A tabela de modelos tem para o TAC ${tac}:\n"${atual.modelo} / ${atual.numeroModelo}"\n\n` +
      `Atualizar para "${modelo} / ${numeroModelo}"?`
    );
    if (trocar) await setDoc(ref, novo, { merge: true });
  }
}

// ============================================================
//  5. LEITOR DE CÓDIGO (botões de câmera ao lado dos campos)
// ============================================================
document.querySelectorAll('.btn-ler').forEach((botao) => {
  botao.addEventListener('click', async () => {
    const campo = $(botao.dataset.ler);
    const ehImei = botao.dataset.tipo === 'imei';

    // Para IMEI: só aceita o código se passar na validação; senão avisa e continua lendo.
    const validar = ehImei
      ? (texto) => {
          const r = validarIMEI(texto);
          return r.valido ? { ok: true, valor: r.imei } : { ok: false, aviso: `Não parece um IMEI. ${r.motivo}` };
        }
      : (texto) => ({ ok: true, valor: texto.trim() });

    const valor = await abrirLeitor({ titulo: botao.dataset.titulo, validar });
    if (valor) {
      campo.value = valor;
      // Dispara o evento "input" para rodar a mesma validação/TAC da digitação.
      campo.dispatchEvent(new Event('input'));
      showToast(`${botao.dataset.titulo.replace('Ler ', '')} lido.`);
    }
  });
});

// ============================================================
//  6. SALVAR
// ============================================================
function coletarDados() {
  return {
    imei1: validarIMEI($('fImei1').value).imei,
    imei2: $('fImei2').value.trim() ? validarIMEI($('fImei2').value).imei : '',
    serie: $('fSerie').value.trim().toUpperCase(),
    modelo: $('fModelo').value.trim(),
    numeroModelo: $('fNumeroModelo').value.trim().toUpperCase(),
    patrimonio: $('fPatrimonio').value.trim().toUpperCase(),
    linha: formatarLinha($('fLinha').value),
    status: $('fStatus').value,
    observacoes: $('fObs').value.trim()
  };
}

/** Regras que dá para conferir sem consultar o banco. Devolve a lista de erros. */
function validarCampos(d) {
  const erros = [];
  const r1 = validarIMEI(d.imei1);
  if (!r1.valido) erros.push(`IMEI 1: ${r1.motivo}`);
  if (d.imei2) {
    const r2 = validarIMEI(d.imei2);
    if (!r2.valido) erros.push(`IMEI 2: ${r2.motivo}`);
    else if (d.imei2 === d.imei1) erros.push('IMEI 2 está igual ao IMEI 1.');
  }
  if (!d.modelo) erros.push('Informe o modelo comercial.');
  if (!d.numeroModelo) erros.push('Informe o número do modelo.');
  const rl = validarLinha(d.linha);
  if (!rl.valido) erros.push(`Linha: ${rl.motivo}`);
  return erros;
}

/**
 * Confere duplicidades que dependem do banco:
 *  - o IMEI 1 não pode estar cadastrado como IMEI 2 de outro aparelho;
 *  - o IMEI 2 não pode existir como IMEI 1 ou IMEI 2 de outro aparelho;
 *  - o patrimônio não pode se repetir.
 * (IMEI 1 repetido como IMEI 1 é barrado na gravação, pela transação.)
 */
async function verificarDuplicidades(d) {
  const erros = [];
  const outro = (snap) => snap.docs.find((x) => x.id !== editandoId);

  const usadoComoImei2 = async (imei) => outro(await getDocs(query(collection(db, 'celulares'), where('imei2', '==', imei))));

  if (!editandoId && await usadoComoImei2(d.imei1)) {
    erros.push(`O IMEI ${d.imei1} já está cadastrado como IMEI 2 de outro aparelho.`);
  }
  if (d.imei2) {
    const comoImei1 = await getDoc(doc(db, 'celulares', d.imei2));
    if ((comoImei1.exists() && comoImei1.id !== editandoId) || await usadoComoImei2(d.imei2)) {
      erros.push(`O IMEI 2 (${d.imei2}) já pertence a outro aparelho cadastrado.`);
    }
  }
  if (d.patrimonio) {
    const p = outro(await getDocs(query(collection(db, 'celulares'), where('patrimonio', '==', d.patrimonio))));
    if (p) erros.push(`O patrimônio ${d.patrimonio} já está no aparelho de IMEI ${p.id}.`);
  }
  return erros;
}

function mostrarErros(erros) {
  const caixa = $('errosForm');
  caixa.innerHTML = `<strong>Corrija antes de salvar:</strong><ul>${erros.map((e) => `<li>${escapar(e)}</li>`).join('')}</ul>`;
  caixa.hidden = false;
  caixa.scrollIntoView({ behavior: 'smooth', block: 'center' });
}

$('formCelular').addEventListener('submit', async (e) => {
  e.preventDefault();
  const botao = $('btnSalvar');
  botao.disabled = true;
  $('errosForm').hidden = true;

  try {
    const d = coletarDados();
    const erros = validarCampos(d);
    if (erros.length) return mostrarErros(erros);

    const duplicados = await verificarDuplicidades(d);
    if (duplicados.length) return mostrarErros(duplicados);

    const usuario = auth.currentUser.email;
    const tac = extrairTAC(d.imei1);

    if (editandoId) {
      await updateDoc(doc(db, 'celulares', editandoId), {
        ...d, tac, atualizadoEm: serverTimestamp(), atualizadoPor: usuario
      });
    } else {
      // Transação = "ler e gravar de uma vez só". Se outra pessoa cadastrar o mesmo
      // IMEI no mesmo segundo, só uma das gravações vence; a outra recebe o erro abaixo.
      const ref = doc(db, 'celulares', d.imei1);
      await runTransaction(db, async (tx) => {
        const existente = await tx.get(ref);
        if (existente.exists()) throw new Error('IMEI_DUPLICADO');
        tx.set(ref, {
          ...d, tac,
          criadoEm: serverTimestamp(), criadoPor: usuario,
          atualizadoEm: serverTimestamp(), atualizadoPor: usuario
        });
      });
    }

    await salvarModeloTAC(tac, d.modelo, d.numeroModelo);
    showToast(editandoId ? 'Aparelho atualizado.' : 'Aparelho cadastrado.');
    fecharFormulario();
  } catch (erro) {
    console.error('Erro ao salvar:', erro);
    if (erro.message === 'IMEI_DUPLICADO') {
      mostrarErros([`Este IMEI 1 já está cadastrado. Use a busca para abrir o aparelho existente.`]);
    } else if (erro.code === 'permission-denied') {
      mostrarErros(['O banco recusou a gravação (sem permissão ou dados fora do padrão).']);
    } else {
      mostrarErros([`Erro inesperado: ${erro.message}`]);
    }
  } finally {
    botao.disabled = false;
  }
});

// ============================================================
//  7. EXCLUIR
// ============================================================
// Excluir serve para corrigir cadastro errado. Aparelho que saiu de uso
// deve ficar com status "Baixado", para não perder o histórico.
$('btnExcluir').addEventListener('click', () => {
  $('confirmTexto').textContent = `IMEI ${editandoId}. Use apenas para corrigir cadastro feito por engano; para aparelho fora de uso, prefira o status "Baixado".`;
  $('confirmOverlay').classList.add('open');
});
$('btnConfirmNao').addEventListener('click', () => $('confirmOverlay').classList.remove('open'));
$('btnConfirmSim').addEventListener('click', async () => {
  try {
    await deleteDoc(doc(db, 'celulares', editandoId));
    showToast('Aparelho excluído.', 'warning');
    $('confirmOverlay').classList.remove('open');
    fecharFormulario();
  } catch (erro) {
    console.error(erro);
    showToast('Não foi possível excluir.', 'error');
  }
});

// ── Utilitário ───────────────────────────────────────────────
/** Troca < > & " ' por códigos HTML, para texto do banco nunca virar código na tela. */
function escapar(texto) {
  return String(texto ?? '').replace(/[&<>"']/g, (c) => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c]));
}
