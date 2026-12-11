// ============================================================
//  termo.js — Gera o Termo de Responsabilidade (.docx) no navegador
// ------------------------------------------------------------
//  Como funciona:
//   1. Baixa o modelo (modelos/termo_clt.docx ou termo_pj.docx). Os modelos
//      são os seus termos originais, com o texto idêntico; só os dados
//      variáveis foram trocados por marcadores como {nome} e {imei1}.
//   2. PizZip abre o .docx (que, por dentro, é um arquivo .zip).
//   3. docxtemplater troca cada {marcador} pelo valor, mantendo a formatação.
//   4. O arquivo pronto é baixado direto no aparelho. Nada vai para servidor:
//      funciona no plano Spark sem Cloud Functions nem Storage.
//
//  Marcadores usados nos modelos:
//   {modelo} {numeroModelo} {serie} {imei1} {imei2} {patrimonio}
//   {nome} {setor} e {cpf} (CLT) ou {cnpj} (PJ)
// ============================================================
import { formatarCPF, formatarCNPJ } from './documentos.js';

// Versões fixas: assim uma atualização da biblioteca nunca muda o termo sem você saber.
const BIBLIOTECAS = [
  'https://cdn.jsdelivr.net/npm/pizzip@3.3.0/dist/pizzip.min.js',
  'https://cdn.jsdelivr.net/npm/docxtemplater@3.71.2/build/docxtemplater.min.js'
];

/**
 * Carrega as bibliotecas só quando alguém pede o termo pela primeira vez.
 * Quem só cadastra aparelhos no celular não baixa ~300 KB à toa.
 */
let carregando = null;
function carregarBibliotecas() {
  if (window.PizZip && window.docxtemplater) return Promise.resolve();
  carregando ??= Promise.all(BIBLIOTECAS.map((src) => new Promise((ok, falha) => {
    const s = document.createElement('script');
    s.src = src;
    s.onload = ok;
    s.onerror = () => falha(new Error('Não foi possível baixar a biblioteca do termo. Verifique a internet.'));
    document.head.appendChild(s);
  }))).catch((erro) => { carregando = null; throw erro; });   // permite tentar de novo
  return carregando;
}

/** Monta o objeto { marcador: valor } a partir do aparelho e do responsável. */
export function dadosDoTermo(celular, responsavel) {
  const pj = responsavel.tipoVinculo === 'PJ';
  return {
    modelo: celular.modelo || '',
    numeroModelo: celular.numeroModelo || '',
    serie: celular.serie || '',
    imei1: celular.imei1 || '',
    imei2: celular.imei2 || '',
    patrimonio: celular.patrimonio || '',
    // Nos seus termos o nome e o setor aparecem em maiúsculas: mantemos o padrão.
    nome: (responsavel.nome || '').toUpperCase(),
    setor: (responsavel.setor || '').toUpperCase(),
    cpf: pj ? '' : formatarCPF(responsavel.documento || ''),
    cnpj: pj ? formatarCNPJ(responsavel.documento || '') : ''
  };
}

/** Gera e baixa o termo. Escolhe o modelo CLT ou PJ pelo tipo de vínculo. */
export async function gerarTermo(celular, responsavel) {
  await carregarBibliotecas();

  const arquivoModelo = responsavel.tipoVinculo === 'PJ' ? 'modelos/termo_pj.docx' : 'modelos/termo_clt.docx';
  const resposta = await fetch(arquivoModelo, { cache: 'no-cache' });
  if (!resposta.ok) throw new Error(`Modelo do termo não encontrado (${arquivoModelo}).`);

  const zip = new window.PizZip(await resposta.arrayBuffer());
  const doc = new window.docxtemplater(zip, {
    paragraphLoop: true,
    linebreaks: true,
    nullGetter: () => ''   // campo vazio (ex.: aparelho sem IMEI 2) fica em branco, como no papel
  });
  doc.render(dadosDoTermo(celular, responsavel));

  const blob = doc.getZip().generate({
    type: 'blob',
    mimeType: 'application/vnd.openxmlformats-officedocument.wordprocessingml.document',
    compression: 'DEFLATE'
  });

  // Nome do arquivo: TERMO_CELULAR_NOME_DA_PESSOA_PATRIMONIO.docx (sem acentos/espaços)
  const limpar = (t) => t.normalize('NFD').replace(/[̀-ͯ]/g, '').replace(/[^A-Za-z0-9]+/g, '_').replace(/^_|_$/g, '');
  const nomeArquivo = `TERMO_CELULAR_${limpar(responsavel.nome || 'RESPONSAVEL').toUpperCase()}${celular.patrimonio ? '_' + limpar(celular.patrimonio) : ''}.docx`;

  // Truque padrão para baixar um arquivo gerado no navegador: link temporário + clique.
  const url = URL.createObjectURL(blob);
  const link = Object.assign(document.createElement('a'), { href: url, download: nomeArquivo });
  document.body.appendChild(link);
  link.click();
  link.remove();
  setTimeout(() => URL.revokeObjectURL(url), 10000);
  return nomeArquivo;
}
