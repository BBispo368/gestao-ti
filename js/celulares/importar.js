// ============================================================
//  importar.js — Tela de importação por planilha
// ------------------------------------------------------------
//  Passo a passo:
//   1. Lê o arquivo NO NAVEGADOR com a biblioteca SheetJS (nada é enviado
//      a servidor; o arquivo nem sai do computador).
//   2. Descobre as colunas pelos nomes do cabeçalho (importacao.js).
//   3. Valida cada linha contra o que já existe no banco e mostra a prévia.
//   4. Só ao clicar em "Importar" grava as linhas SEM erro.
// ============================================================
import { db, auth } from '../firebase-config.js';
import {
  collection, doc, getDocs, addDoc, setDoc, runTransaction, serverTimestamp
} from 'https://www.gstatic.com/firebasejs/11.7.1/firebase-firestore.js';
import { aguardarAutorizacao, escapar } from './comum.js';
import { mapearColunas, validarAparelhos, validarResponsaveis, validarLinhas, MODELO_CSV } from './importacao.js';
import { mascararDocumento } from './documentos.js';

const $ = (id) => document.getElementById(id);
// Versão completa (Apache-2.0, fixa): lê .xlsx, .xls antigo e CSV. Só é baixada nesta tela.
const SHEETJS = 'https://cdn.sheetjs.com/xlsx-0.20.3/package/dist/xlsx.full.min.js';
// Plano Spark: 20 mil gravações por dia. 1000 linhas por vez deixa folga para o uso normal.
const MAXIMO_LINHAS = 1000;

const STATUS_ROTULO = { em_uso: 'Em uso', estoque: 'Estoque', manutencao: 'Manutenção', baixado: 'Baixado' };
const DICA_COLUNAS = {
  aparelhos: 'Colunas: IMEI 1 (obrigatório), IMEI 2, Número de série, Modelo, Número do modelo, Patrimônio, Linha, Status, Observações. Modelo em branco é buscado pela tabela TAC.',
  responsaveis: 'Colunas: Nome, Tipo (CLT ou PJ), CPF/CNPJ, Setor, Ativo (sim/não). Sem a coluna Tipo, ele é deduzido pelo documento.',
  linhas: 'Colunas: Número (obrigatório; sem DDD, usa 37), Usuário, Gmail, Slack, Certtus, Touch (marcado/sim/x), Situação (ativa, sem uso, cancelada), Observações.'
};
const TIPOS = ['aparelhos', 'responsaveis', 'linhas'];

let tipo = TIPOS.includes(new URLSearchParams(location.search).get('tipo')) ? new URLSearchParams(location.search).get('tipo') : 'aparelhos';
let linhasLidas = [];      // linhas cruas da planilha
let mapaColunas = {};
let resultado = [];        // [{linha, dados, erros, avisos}]

aguardarAutorizacao(() => {
  document.querySelector(`input[name="tipoImportacao"][value="${tipo}"]`).checked = true;
  $('dicaColunas').textContent = DICA_COLUNAS[tipo];
}, ['#blocoImportacao', '#blocoPrevia']);

// ── Tipo de importação ───────────────────────────────────────
document.querySelectorAll('input[name="tipoImportacao"]').forEach((r) => r.addEventListener('change', () => {
  tipo = r.value;
  $('dicaColunas').textContent = DICA_COLUNAS[tipo];
  // Trocar o tipo com um arquivo já lido: valida de novo com as regras do outro tipo.
  $('erroArquivo').hidden = true;
  if (linhasLidas.length) analisar().catch(mostrarErroArquivo);
}));

$('btnBaixarModelo').addEventListener('click', () => {
  // "﻿" (BOM) avisa o Excel que o arquivo é UTF-8: sem ele, "Patrimônio" vira "PatrimÃ´nio".
  const blob = new Blob(['﻿' + MODELO_CSV[tipo]], { type: 'text/csv;charset=utf-8' });
  const url = URL.createObjectURL(blob);
  Object.assign(document.createElement('a'), { href: url, download: `modelo_importacao_${tipo}.csv` }).click();
  setTimeout(() => URL.revokeObjectURL(url), 10000);
});

// ── 1. Leitura do arquivo ────────────────────────────────────
let carregandoSheetJS = null;
function carregarSheetJS() {
  if (window.XLSX) return Promise.resolve();
  carregandoSheetJS ??= new Promise((ok, falha) => {
    const s = Object.assign(document.createElement('script'), { src: SHEETJS, onload: ok });
    s.onerror = () => { carregandoSheetJS = null; falha(new Error('Não foi possível baixar o leitor de planilhas. Verifique a internet.')); };
    document.head.appendChild(s);
  });
  return carregandoSheetJS;
}

/**
 * CSV salvo pelo Excel em português costuma vir em "Windows-1252", não UTF-8.
 * Tentamos UTF-8 primeiro; se houver caractere inválido, usamos Windows-1252.
 */
function decodificarTexto(bytes) {
  try { return new TextDecoder('utf-8', { fatal: true }).decode(bytes).replace(/^﻿/, ''); }
  catch { return new TextDecoder('windows-1252').decode(bytes); }
}

$('arquivo').addEventListener('change', async (e) => {
  const arquivo = e.target.files[0];
  $('erroArquivo').hidden = true;
  $('blocoPrevia').hidden = true;
  if (!arquivo) return;
  try {
    await carregarSheetJS();
    const bytes = new Uint8Array(await arquivo.arrayBuffer());
    const ehCSV = /\.csv$/i.test(arquivo.name) || arquivo.type === 'text/csv';
    // CSV: raw:true mantém tudo como texto (senão "0947" vira o número 947).
    // XLSX: lemos o valor guardado na célula; importacao.js trata números e zeros.
    const pasta = ehCSV
      ? window.XLSX.read(decodificarTexto(bytes), { type: 'string', raw: true })
      : window.XLSX.read(bytes, { type: 'array', cellDates: true });
    const aba = pasta.Sheets[pasta.SheetNames[0]];   // usa a primeira aba
    linhasLidas = window.XLSX.utils.sheet_to_json(aba, { defval: '', raw: true });
    if (!linhasLidas.length) throw new Error('A planilha não tem linhas de dados abaixo do cabeçalho.');
    if (linhasLidas.length > MAXIMO_LINHAS) {
      throw new Error(`A planilha tem ${linhasLidas.length} linhas. Importe no máximo ${MAXIMO_LINHAS} por vez (limite diário do plano gratuito).`);
    }
    await analisar();
  } catch (erro) {
    linhasLidas = [];
    mostrarErroArquivo(erro);
  }
});

function mostrarErroArquivo(erro) {
  console.error(erro);
  $('blocoPrevia').hidden = true;
  $('erroArquivo').textContent = erro.message;
  $('erroArquivo').hidden = false;
}

// ── 2 e 3. Colunas, validação e prévia ───────────────────────
/** Lê o que já existe no banco, para apontar duplicados antes de gravar. */
async function carregarExistentes() {
  if (tipo === 'linhas') {
    const snap = await getDocs(collection(db, 'linhas'));
    return { numeros: new Set(snap.docs.map((d) => d.id)) };
  }
  if (tipo === 'responsaveis') {
    const snap = await getDocs(collection(db, 'responsaveis'));
    return { documentos: new Set(snap.docs.map((d) => d.data().documento).filter(Boolean)) };
  }
  const [cels, tacs] = await Promise.all([getDocs(collection(db, 'celulares')), getDocs(collection(db, 'modelos_tac'))]);
  const lista = cels.docs.map((d) => d.data());
  return {
    ids: new Set(cels.docs.map((d) => d.id)),
    imei2: new Set(lista.map((c) => c.imei2).filter(Boolean)),
    patrimonios: new Set(lista.map((c) => (c.patrimonio || '').toUpperCase()).filter(Boolean)),
    tacs: new Map(tacs.docs.map((d) => [d.id, d.data()]))
  };
}

async function analisar() {
  const cabecalhos = Object.keys(linhasLidas[0]);
  const { mapa, ignoradas } = mapearColunas(cabecalhos, tipo);
  mapaColunas = mapa;
  const obrigatoria = { responsaveis: ['nome', 'documento', 'setor'], linhas: ['numero'] }[tipo] || ['imei1'];
  const faltando = obrigatoria.filter((c) => !mapa[c]);
  if (faltando.length) {
    throw new Error(`Não achei a(s) coluna(s) obrigatória(s): ${faltando.join(', ')}. Cabeçalhos lidos: ${cabecalhos.join(' | ')}. Use a planilha modelo.`);
  }

  const existentes = await carregarExistentes();
  const validar = { responsaveis: validarResponsaveis, linhas: validarLinhas }[tipo] || validarAparelhos;
  resultado = validar(linhasLidas, mapa, existentes);

  $('resumoColunas').innerHTML = `Colunas reconhecidas: <b>${Object.entries(mapa).map(([c, h]) => `${escapar(h)} → ${c}`).join(', ')}</b>` +
    (ignoradas.length ? `<br>Ignoradas: ${ignoradas.map(escapar).join(', ')}` : '');
  desenharPrevia();
  $('blocoPrevia').hidden = false;
  $('progressoImportacao').textContent = '';
}

function desenharPrevia() {
  const ok = resultado.filter((r) => !r.erros.length);
  const comAviso = ok.filter((r) => r.avisos.length).length;
  const comErro = resultado.length - ok.length;
  $('resumoLinhas').innerHTML = `
    <div><strong>${resultado.length}</strong><span>linhas</span></div>
    <div class="ok"><strong>${ok.length}</strong><span>serão gravadas</span></div>
    <div class="aviso"><strong>${comAviso}</strong><span>com aviso</span></div>
    <div class="erro"><strong>${comErro}</strong><span>com erro (ignoradas)</span></div>`;

  const colunas = {
    responsaveis: ['Nome', 'Tipo', 'Documento', 'Setor', 'Ativo'],
    linhas: ['Número', 'Usuário', 'Gmail', 'Apps', 'Situação']
  }[tipo] || ['IMEI 1', 'IMEI 2', 'Modelo', 'Nº modelo', 'Patrimônio', 'Linha', 'Status'];
  const SITUACAO_ROTULO = { ativa: 'Ativa', sem_uso: 'Sem uso', cancelada: 'Cancelada' };
  $('cabecalhoPrevia').innerHTML = `<tr><th>Linha</th><th>Situação</th>${colunas.map((c) => `<th>${c}</th>`).join('')}</tr>`;

  const soProblemas = $('soProblemas').checked;
  $('corpoPrevia').innerHTML = resultado
    .filter((r) => !soProblemas || r.erros.length || r.avisos.length)
    .map((r) => {
      const d = r.dados;
      const celulas = tipo === 'responsaveis'
        // LGPD: até na prévia o documento aparece mascarado.
        ? [d.nome, d.tipoVinculo, d.documento ? mascararDocumento(d.tipoVinculo, d.documento) : '—', d.setor, d.ativo ? 'Sim' : 'Não']
        : tipo === 'linhas'
          ? [d.numero || '—', d.usuarioAnotado || '—', d.email, ['slack', 'certtus', 'touch'].filter((a) => d[a]).join(', '), SITUACAO_ROTULO[d.situacao]]
          : [d.imei1 || '—', d.imei2, d.modelo, d.numeroModelo, d.patrimonio, d.linha, STATUS_ROTULO[d.status]];
      const classe = r.erros.length ? 'linha-erro' : r.avisos.length ? 'linha-aviso' : 'linha-ok';
      const mensagens = [...r.erros.map((m) => `<li class="erro">${escapar(m)}</li>`), ...r.avisos.map((m) => `<li class="aviso">${escapar(m)}</li>`)];
      return `<tr class="${classe}">
        <td>${r.linha}</td>
        <td>${r.erros.length ? '✖ Erro' : r.avisos.length ? '⚠ Aviso' : '✔ OK'}${mensagens.length ? `<ul class="msgs">${mensagens.join('')}</ul>` : ''}</td>
        ${celulas.map((c) => `<td>${escapar(c || '')}</td>`).join('')}
      </tr>`;
    }).join('');

  $('btnImportar').disabled = !ok.length;
  $('btnImportar').innerHTML = `<i class="fa-solid fa-file-import"></i> Importar ${ok.length} linha(s)`;
}
$('soProblemas').addEventListener('change', desenharPrevia);

// ── 4. Gravação ──────────────────────────────────────────────
$('btnImportar').addEventListener('click', async () => {
  const validas = resultado.filter((r) => !r.erros.length);
  if (!validas.length) return;
  const nomeTipo = { responsaveis: 'responsável(is)', linhas: 'linha(s)' }[tipo] || 'aparelho(s)';
  if (!confirm(`Gravar ${validas.length} ${nomeTipo}? As linhas com erro serão ignoradas.`)) return;

  const botao = $('btnImportar');
  botao.disabled = true;
  $('arquivo').disabled = true;
  const usuario = auth.currentUser.email;
  const carimbo = () => ({ criadoEm: serverTimestamp(), criadoPor: usuario, atualizadoEm: serverTimestamp(), atualizadoPor: usuario });
  let gravados = 0;
  const falhas = [];

  for (const [i, r] of validas.entries()) {
    $('progressoImportacao').textContent = `Gravando ${i + 1} de ${validas.length}...`;
    try {
      if (tipo === 'responsaveis') {
        await addDoc(collection(db, 'responsaveis'), { ...r.dados, ...carimbo() });
      } else if (tipo === 'linhas') {
        // ID = número com DDD (11 dígitos). Transação: nunca sobrescreve uma linha existente.
        const ref = doc(db, 'linhas', r.id);
        await runTransaction(db, async (tx) => {
          if ((await tx.get(ref)).exists()) throw new Error('Linha já cadastrada (gravada por outra pessoa agora há pouco).');
          tx.set(ref, { ...r.dados, ...carimbo() });
        });
      } else {
        // Transação por aparelho: se alguém cadastrou o mesmo IMEI enquanto você
        // conferia a prévia, a linha falha em vez de sobrescrever o aparelho existente.
        const ref = doc(db, 'celulares', r.dados.imei1);
        await runTransaction(db, async (tx) => {
          if ((await tx.get(ref)).exists()) throw new Error('IMEI já cadastrado (gravado por outra pessoa agora há pouco).');
          tx.set(ref, { ...r.dados, ...carimbo() });
        });
      }
      gravados++;
    } catch (erro) {
      console.error(`Linha ${r.linha}:`, erro);
      falhas.push(`Linha ${r.linha}: ${erro.code === 'permission-denied' ? 'o banco recusou (dados fora do padrão ou sem permissão)' : erro.message}`);
    }
  }

  // Ensina à tabela TAC os modelos novos que vieram na planilha (só TACs que ainda não existem).
  if (tipo === 'aparelhos') {
    const conhecidos = (await carregarExistentes()).tacs;
    const novos = new Map();
    validas.forEach((r) => { if (r.dados.tac && !conhecidos.has(r.dados.tac)) novos.set(r.dados.tac, r.dados); });
    for (const [tac, d] of novos) {
      try { await setDoc(doc(db, 'modelos_tac', tac), { modelo: d.modelo, numeroModelo: d.numeroModelo, criadoEm: serverTimestamp(), criadoPor: usuario }); }
      catch (erro) { console.warn('TAC não gravado:', tac, erro); }
    }
  }

  $('progressoImportacao').textContent = `Concluído: ${gravados} gravado(s)${falhas.length ? `, ${falhas.length} falha(s)` : ''}.`;
  showToast(`${gravados} registro(s) importado(s).`, falhas.length ? 'warning' : 'success');
  if (falhas.length) {
    $('erroArquivo').innerHTML = `<ul>${falhas.map((f) => `<li>${escapar(f)}</li>`).join('')}</ul>`;
    $('erroArquivo').hidden = false;
  }
  $('arquivo').disabled = false;
  // Valida de novo: o que acabou de ser gravado agora aparece como "já cadastrado",
  // então clicar em Importar outra vez não duplica nada.
  await analisar();
});
