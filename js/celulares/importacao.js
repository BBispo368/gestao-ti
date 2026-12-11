// ============================================================
//  importacao.js — Regras da importação por planilha (CSV/XLSX)
// ------------------------------------------------------------
//  Só "lógica pura": recebe as linhas já lidas da planilha e devolve,
//  para cada linha, os dados prontos para gravar + erros + avisos.
//  Não fala com o Firebase nem com a tela; por isso dá para testar no
//  Node (tests/importacao.test.mjs) sem navegador.
//
//  Erro  = a linha NÃO será gravada (ex.: IMEI inválido ou duplicado).
//  Aviso = a linha será gravada, mas vale conferir (ex.: patrimônio que
//          o Excel transformou em número e pode ter perdido o zero à esquerda).
// ============================================================
import { validarIMEI, extrairTAC, formatarLinha, validarLinha } from './imei.js';
import { validarDocumento, limparCNPJ } from './documentos.js';

// ── Cabeçalhos aceitos ───────────────────────────────────────
// A planilha pode usar nomes diferentes ("IMEI 1", "imei1", "IMEI SLOT 1"...).
// Comparamos tudo sem acentos, espaços e pontuação, em minúsculas.
// NFKD (e não NFD) também transforma o "º" de "Nº" em "o": "Nº de Série" → "nodeserie".
export function normalizarCabecalho(texto) {
  return String(texto ?? '').normalize('NFKD').replace(/[̀-ͯ]/g, '')
    .toLowerCase().replace(/[^a-z0-9]/g, '');
}

const COLUNAS_APARELHO = {
  imei1: ['imei1', 'imei', 'imeislot1', 'imeiprincipal'],
  imei2: ['imei2', 'imeislot2', 'imeisecundario'],
  serie: ['serie', 'numerodeserie', 'nserie', 'nodeserie', 'serial', 'sn'],
  modelo: ['modelo', 'modelocomercial', 'aparelho'],
  numeroModelo: ['numeromodelo', 'numerodomodelo', 'ndomodelo', 'nmodelo', 'nodomodelo', 'codigomodelo', 'modelnumber'],
  patrimonio: ['patrimonio', 'npatrimonio', 'numeropatrimonio', 'numerodepatrimonio', 'plaqueta'],
  linha: ['linha', 'telefone', 'numero', 'numerolinha', 'chip', 'celular'],
  status: ['status', 'situacao', 'estado'],
  observacoes: ['observacoes', 'observacao', 'obs']
};

const COLUNAS_RESPONSAVEL = {
  nome: ['nome', 'nomecompleto', 'responsavel', 'funcionario', 'colaborador', 'prestador'],
  tipoVinculo: ['tipo', 'tipovinculo', 'tipodevinculo', 'vinculo', 'contrato', 'regime'],
  documento: ['documento', 'cpf', 'cnpj', 'cpfcnpj', 'cpfoucnpj'],
  setor: ['setor', 'departamento', 'area', 'funcao', 'cargo'],
  ativo: ['ativo', 'situacao', 'status']
};

const COLUNAS_LINHA = {
  numero: ['numero', 'linha', 'telefone', 'celular', 'numerolinha', 'numerodalinha', 'fone'],
  usuarioAnotado: ['usuariocadastrado', 'usuario', 'nome', 'responsavel', 'quemusa'],
  email: ['gmail', 'email', 'emailgoogle', 'contagoogle'],
  slack: ['slack'],
  certtus: ['certtus'],
  touch: ['touch'],
  situacao: ['situacao', 'status'],
  observacoes: ['observacoes', 'observacao', 'obs']
};

/**
 * Descobre qual coluna da planilha corresponde a cada campo.
 * Devolve { mapa: {campo: 'Cabeçalho original'}, ignoradas: [cabeçalhos sem uso] }.
 */
export function mapearColunas(cabecalhos, tipo) {
  const tabela = { responsaveis: COLUNAS_RESPONSAVEL, linhas: COLUNAS_LINHA }[tipo] || COLUNAS_APARELHO;
  const mapa = {};
  const usadas = new Set();
  for (const [campo, apelidos] of Object.entries(tabela)) {
    const achado = cabecalhos.find((c) => !usadas.has(c) && apelidos.includes(normalizarCabecalho(c)));
    if (achado !== undefined) { mapa[campo] = achado; usadas.add(achado); }
  }
  return { mapa, ignoradas: cabecalhos.filter((c) => !usadas.has(c)) };
}

/**
 * Converte o valor de uma célula em texto.
 * O Excel guarda IMEI e CPF como NÚMERO: 490154203237518 viraria "4,90154E+14"
 * se lêssemos o texto formatado. Por isso lemos o valor cru e convertemos aqui.
 */
export function textoCelula(valor) {
  if (valor === null || valor === undefined) return '';
  if (typeof valor === 'number') return Number.isInteger(valor) ? String(valor) : String(valor).replace('.', ',');
  if (valor instanceof Date) return valor.toLocaleDateString('pt-BR');
  return String(valor).trim();
}

const STATUS_TEXTO = {
  emuso: 'em_uso', uso: 'em_uso', usando: 'em_uso', entregue: 'em_uso',
  estoque: 'estoque', emestoque: 'estoque', disponivel: 'estoque', '': 'estoque',
  manutencao: 'manutencao', emmanutencao: 'manutencao', conserto: 'manutencao', assistencia: 'manutencao',
  baixado: 'baixado', baixa: 'baixado', descartado: 'baixado', perdido: 'baixado', roubado: 'baixado'
};

// ============================================================
//  APARELHOS
// ============================================================
/**
 * @param linhas      objetos { 'Cabeçalho': valor } (como o SheetJS entrega)
 * @param mapa        resultado de mapearColunas(..., 'aparelhos').mapa
 * @param existentes  { ids:Set(IMEI1), imei2:Set, patrimonios:Set, tacs:Map(tac → {modelo, numeroModelo}) }
 * @param primeiraLinha número da linha da planilha onde começam os dados (2 = logo abaixo do cabeçalho)
 */
export function validarAparelhos(linhas, mapa, existentes, primeiraLinha = 2) {
  const vistosImei = new Map();        // IMEI → linha da planilha (duplicado dentro do arquivo)
  const vistosPatrimonio = new Map();
  const celula = (l, campo) => (mapa[campo] === undefined ? '' : textoCelula(l[mapa[campo]]));

  return linhas.map((l, i) => {
    const numero = primeiraLinha + i;
    const erros = [];
    const avisos = [];

    // IMEI 1 (obrigatório) e IMEI 2 (opcional): 15 dígitos + Luhn.
    const r1 = validarIMEI(celula(l, 'imei1'));
    if (!r1.valido) erros.push(`IMEI 1: ${r1.motivo}`);
    const imei2Texto = celula(l, 'imei2');
    const r2 = imei2Texto ? validarIMEI(imei2Texto) : { valido: true, imei: '' };
    if (!r2.valido) erros.push(`IMEI 2: ${r2.motivo}`);
    const imei1 = r1.valido ? r1.imei : '';
    const imei2 = r2.valido ? r2.imei : '';
    if (imei1 && imei1 === imei2) erros.push('IMEI 1 e IMEI 2 são iguais.');

    // Duplicados: no banco e dentro da própria planilha.
    for (const imei of [imei1, imei2].filter(Boolean)) {
      if (existentes.ids.has(imei) || existentes.imei2.has(imei)) erros.push(`IMEI ${imei} já está cadastrado no sistema.`);
      if (vistosImei.has(imei)) erros.push(`IMEI ${imei} repetido na planilha (linha ${vistosImei.get(imei)}).`);
      else vistosImei.set(imei, numero);
    }

    // Modelo: se a planilha não trouxer, tenta a tabela TAC (8 primeiros dígitos do IMEI).
    const tac = imei1 ? extrairTAC(imei1) : '';
    let modelo = celula(l, 'modelo');
    let numeroModelo = celula(l, 'numeroModelo').toUpperCase();
    const doTac = existentes.tacs?.get(tac);
    if (doTac && (!modelo || !numeroModelo)) {
      modelo ||= doTac.modelo;
      numeroModelo ||= doTac.numeroModelo;
      avisos.push('Modelo preenchido pela tabela TAC.');
    }
    if (!modelo) erros.push('Modelo comercial em branco.');
    if (!numeroModelo) erros.push('Número do modelo em branco.');
    if (modelo.length > 100) erros.push('Modelo com mais de 100 caracteres.');
    if (numeroModelo.length > 50) erros.push('Número do modelo com mais de 50 caracteres.');

    // Patrimônio: único. O Excel apaga zeros à esquerda de números (0947 → 947).
    const patrimonio = celula(l, 'patrimonio').toUpperCase();
    if (patrimonio) {
      if (existentes.patrimonios.has(patrimonio)) erros.push(`Patrimônio ${patrimonio} já está em outro aparelho.`);
      if (vistosPatrimonio.has(patrimonio)) erros.push(`Patrimônio ${patrimonio} repetido na planilha (linha ${vistosPatrimonio.get(patrimonio)}).`);
      else vistosPatrimonio.set(patrimonio, numero);
      if (mapa.patrimonio !== undefined && typeof l[mapa.patrimonio] === 'number') {
        avisos.push('Patrimônio veio como número: se era com zero à esquerda (ex.: 0947), formate a coluna como Texto.');
      }
    }

    // Linha telefônica (opcional).
    const linhaTexto = celula(l, 'linha');
    const rl = validarLinha(linhaTexto);
    if (!rl.valido) erros.push(`Linha: ${rl.motivo}`);

    // Status por texto ("Em uso", "Manutenção"...). Em branco = estoque.
    const statusTexto = celula(l, 'status');
    const status = STATUS_TEXTO[normalizarCabecalho(statusTexto)];
    if (!status) erros.push(`Status "${statusTexto}" não reconhecido (use: em uso, estoque, manutenção ou baixado).`);
    if (status === 'em_uso') avisos.push('Importado como "em uso" sem responsável: faça o vínculo pela ficha do aparelho.');

    const observacoes = celula(l, 'observacoes');
    if (observacoes.length > 1000) erros.push('Observações com mais de 1000 caracteres.');

    return {
      linha: numero, erros, avisos,
      dados: {
        imei1, imei2,
        serie: celula(l, 'serie').toUpperCase(),
        modelo, numeroModelo, patrimonio,
        linha: formatarLinha(linhaTexto),
        status: status || 'estoque',
        observacoes,
        tac
      }
    };
  });
}

// ============================================================
//  RESPONSÁVEIS
// ============================================================
/**
 * @param existentes { documentos: Set(documento limpo) }
 */
export function validarResponsaveis(linhas, mapa, existentes, primeiraLinha = 2) {
  const vistos = new Map();
  const celula = (l, campo) => (mapa[campo] === undefined ? '' : textoCelula(l[mapa[campo]]));

  return linhas.map((l, i) => {
    const numero = primeiraLinha + i;
    const erros = [];
    const avisos = [];

    const nome = celula(l, 'nome').replace(/\s+/g, ' ');
    if (nome.length < 3) erros.push('Nome em branco ou muito curto.');
    if (nome.length > 120) erros.push('Nome com mais de 120 caracteres.');

    // Documento: CPF (11 dígitos) ou CNPJ (14 caracteres, pode ter letras desde 2026).
    let documento = limparCNPJ(celula(l, 'documento'));
    const tipoTexto = normalizarCabecalho(celula(l, 'tipoVinculo'));
    let tipoVinculo = tipoTexto.includes('pj') || tipoTexto.includes('juridica') || tipoTexto.includes('prestador') ? 'PJ'
      : tipoTexto.includes('clt') || tipoTexto.includes('fisica') || tipoTexto.includes('funcionario') ? 'CLT'
      : '';
    // Sem a coluna "tipo": deduz pelo tamanho do documento.
    if (!tipoVinculo) {
      tipoVinculo = documento.length > 11 ? 'PJ' : 'CLT';
      if (documento) avisos.push(`Tipo de vínculo deduzido pelo documento: ${tipoVinculo}.`);
    }
    // O Excel apaga o zero inicial de CPF/CNPJ guardado como número (088... → 88...).
    if (mapa.documento !== undefined && typeof l[mapa.documento] === 'number') {
      const tamanho = tipoVinculo === 'PJ' ? 14 : 11;
      if (documento.length < tamanho) {
        documento = documento.padStart(tamanho, '0');
        avisos.push('Documento veio como número: zeros à esquerda foram recompostos. Confira.');
      }
    }
    const rd = validarDocumento(tipoVinculo, documento);
    if (!rd.valido) erros.push(`${tipoVinculo === 'PJ' ? 'CNPJ' : 'CPF'}: ${rd.motivo}`);
    const docLimpo = rd.valido ? rd.documento : '';
    if (docLimpo) {
      if (existentes.documentos.has(docLimpo)) erros.push('Documento já cadastrado em outro responsável.');
      if (vistos.has(docLimpo)) erros.push(`Documento repetido na planilha (linha ${vistos.get(docLimpo)}).`);
      else vistos.set(docLimpo, numero);
    }

    const setor = celula(l, 'setor');
    if (!setor) erros.push('Setor em branco.');
    if (setor.length > 80) erros.push('Setor com mais de 80 caracteres.');

    // Ativo: em branco = sim. "não", "inativo", "desligado"... = não.
    const ativoTexto = normalizarCabecalho(celula(l, 'ativo'));
    const ativo = !['nao', 'n', 'inativo', 'desligado', 'false', '0', 'nok'].includes(ativoTexto);

    return { linha: numero, erros, avisos, dados: { nome, tipoVinculo, documento: docLimpo, setor, ativo } };
  });
}

// ============================================================
//  LINHAS TELEFÔNICAS
// ============================================================
/** Marcação sim/não vinda da planilha: caixa marcada (true), "sim", "x", "1"... */
export function marcado(valor) {
  if (typeof valor === 'boolean') return valor;
  return ['sim', 's', 'x', '1', 'true', 'verdadeiro', 'ok', 'yes'].includes(normalizarCabecalho(textoCelula(valor)));
}

const SITUACAO_TEXTO = {
  '': 'ativa', ativa: 'ativa', ativo: 'ativa', emuso: 'ativa',
  semuso: 'sem_uso', livre: 'sem_uso', disponivel: 'sem_uso', estoque: 'sem_uso', reserva: 'sem_uso',
  cancelada: 'cancelada', cancelado: 'cancelada', desativada: 'cancelada', inativa: 'cancelada'
};

/**
 * @param existentes { numeros: Set(11 dígitos) }
 * @param ddd        DDD usado quando o número vem só com 8 ou 9 dígitos (padrão 37)
 */
export function validarLinhas(linhas, mapa, existentes, primeiraLinha = 2, ddd = '37') {
  const vistos = new Map();
  const celula = (l, campo) => (mapa[campo] === undefined ? '' : textoCelula(l[mapa[campo]]));

  return linhas.map((l, i) => {
    const numero = primeiraLinha + i;
    const erros = [];
    const avisos = [];

    // Número: a planilha costuma vir sem DDD ("99875-0576"). Completa com o DDD da empresa.
    let digitos = celula(l, 'numero').replace(/\D/g, '').replace(/^0+/, '');
    if (digitos.length === 9) { digitos = ddd + digitos; avisos.push(`DDD ${ddd} acrescentado.`); }
    if (digitos.length === 13 && digitos.startsWith('55')) digitos = digitos.slice(2);   // +55 na frente
    const rl = validarLinha(digitos);
    if (!digitos) erros.push('Número em branco.');
    else if (!rl.valido) erros.push(`Número: ${rl.motivo}`);
    const id = rl.valido && digitos ? digitos : '';
    if (id) {
      if (existentes.numeros.has(id)) erros.push('Linha já cadastrada no sistema.');
      if (vistos.has(id)) erros.push(`Número repetido na planilha (linha ${vistos.get(id)}).`);
      else vistos.set(id, numero);
    }

    // Usuário anotado: texto livre (pode ser só o primeiro nome). "?" = desconhecido.
    let usuarioAnotado = celula(l, 'usuarioAnotado').replace(/\s+/g, ' ');
    if (/^[?\-.]*$/.test(usuarioAnotado)) {
      if (usuarioAnotado) avisos.push('Usuário anotado como "?": ficou em branco.');
      usuarioAnotado = '';
    }
    if (usuarioAnotado.length > 120) erros.push('Usuário com mais de 120 caracteres.');

    // Coluna de e-mail com anotação ("sem wpp", "telefone e chip"): sem "@" não é e-mail,
    // então o texto vai para Observações em vez de recusar a linha inteira.
    let email = celula(l, 'email');
    let notaDoEmail = '';
    if (email && !email.includes('@')) { notaDoEmail = email; email = ''; avisos.push(`"${notaDoEmail}" (coluna de e-mail) foi para Observações.`); }
    email = email.toLowerCase();
    if (email && !/^[^\s@]+@[^\s@]+\.[^\s@]+$/.test(email)) erros.push(`E-mail "${email}" inválido.`);
    if (email.length > 254) erros.push('E-mail longo demais.');

    const situacaoTexto = celula(l, 'situacao');
    const situacao = SITUACAO_TEXTO[normalizarCabecalho(situacaoTexto)];
    if (!situacao) erros.push(`Situação "${situacaoTexto}" não reconhecida (use: ativa, sem uso ou cancelada).`);

    const observacoes = [celula(l, 'observacoes'), notaDoEmail].filter(Boolean).join(' · ');
    if (observacoes.length > 500) erros.push('Observações com mais de 500 caracteres.');

    return {
      linha: numero, erros, avisos, id,
      dados: {
        numero: id ? formatarLinha(id) : '',
        usuarioAnotado, email,
        slack: marcado(mapa.slack === undefined ? '' : l[mapa.slack]),
        certtus: marcado(mapa.certtus === undefined ? '' : l[mapa.certtus]),
        touch: marcado(mapa.touch === undefined ? '' : l[mapa.touch]),
        situacao: situacao || 'ativa',
        observacoes
      }
    };
  });
}

// ── Modelos de planilha para baixar (CSV com ";" — o Excel em português abre direto) ──
export const MODELO_CSV = {
  aparelhos: 'IMEI 1;IMEI 2;Número de série;Modelo;Número do modelo;Patrimônio;Linha;Status;Observações\n' +
    '490154203237518;;ZF1ABC123;MOTO G35 5G;XT2433-2;0947;(37) 99999-8888;estoque;\n',
  responsaveis: 'Nome;Tipo;CPF/CNPJ;Setor;Ativo\n' +
    'NOME DO FUNCIONÁRIO;CLT;000.000.000-00;COMERCIAL;sim\n',
  linhas: 'Número;Usuário;Gmail;Slack;Certtus;Touch;Situação;Observações\n' +
    '(37) 99999-8888;NOME;nome@gmail.com;sim;não;não;ativa;\n'
};
