// ============================================================
//  documentos.js — Validação, formatação e máscara de CPF/CNPJ
// ------------------------------------------------------------
//  Funções puras (sem tela, sem banco), testáveis com:
//      node tests/documentos.test.mjs
// ============================================================

/** Deixa só dígitos. "123.456.789-09" → "12345678909" */
export function somenteDigitos(texto) {
  return String(texto ?? '').replace(/\D/g, '');
}

/**
 * Limpa um CNPJ. Desde julho/2026 a Receita emite CNPJ ALFANUMÉRICO
 * (ex.: "12.ABC.345/01DE-35"): as 12 primeiras posições podem ter letras
 * e os 2 dígitos verificadores continuam numéricos. Por isso aqui
 * mantemos letras e números (em maiúsculas), não só dígitos.
 */
export function limparCNPJ(texto) {
  return String(texto ?? '').toUpperCase().replace(/[^0-9A-Z]/g, '');
}

// ── CPF ──────────────────────────────────────────────────────
/**
 * Algoritmo do CPF (módulo 11):
 *  1º dígito verificador: multiplica os 9 primeiros dígitos por 10, 9, 8... 2,
 *     soma, faz (soma × 10) % 11. Se der 10, vira 0.
 *  2º dígito: mesma conta com os 10 primeiros, pesos 11, 10... 2.
 * CPFs com todos os dígitos iguais (111.111.111-11) passam na conta,
 * mas são inválidos — por isso a checagem extra.
 */
export function validarCPF(entrada) {
  const cpf = somenteDigitos(entrada);
  if (cpf.length !== 11) return { valido: false, motivo: `CPF deve ter 11 dígitos (tem ${cpf.length}).` };
  if (/^(\d)\1{10}$/.test(cpf)) return { valido: false, motivo: 'CPF com todos os dígitos iguais não é válido.' };

  const dv = (qtd) => {
    let soma = 0;
    for (let i = 0; i < qtd; i++) soma += Number(cpf[i]) * (qtd + 1 - i);
    const resto = (soma * 10) % 11;
    return resto === 10 ? 0 : resto;
  };
  if (dv(9) !== Number(cpf[9]) || dv(10) !== Number(cpf[10])) {
    return { valido: false, motivo: 'CPF inválido (dígitos verificadores não conferem).' };
  }
  return { valido: true, documento: cpf };
}

// ── CNPJ (numérico ou alfanumérico) ─────────────────────────
/**
 * Algoritmo do CNPJ (módulo 11), já no padrão alfanumérico:
 *  - cada caractere vale (código ASCII − 48): '0'..'9' = 0..9, 'A' = 17, 'B' = 18...
 *    (para CNPJ só com números, dá exatamente a conta antiga);
 *  - pesos do 1º DV: 5 4 3 2 9 8 7 6 5 4 3 2; do 2º DV: 6 5 4 3 2 9 8 7 6 5 4 3 2;
 *  - resto = soma % 11; DV = resto < 2 ? 0 : 11 − resto.
 */
export function validarCNPJ(entrada) {
  const cnpj = limparCNPJ(entrada);
  if (cnpj.length !== 14) return { valido: false, motivo: `CNPJ deve ter 14 caracteres (tem ${cnpj.length}).` };
  if (!/^[0-9A-Z]{12}[0-9]{2}$/.test(cnpj)) return { valido: false, motivo: 'Os 2 últimos caracteres do CNPJ devem ser números.' };
  if (/^(\d)\1{13}$/.test(cnpj)) return { valido: false, motivo: 'CNPJ com todos os dígitos iguais não é válido.' };

  const valor = (c) => c.charCodeAt(0) - 48;
  const dv = (qtd) => {
    const pesos = qtd === 12 ? [5, 4, 3, 2, 9, 8, 7, 6, 5, 4, 3, 2] : [6, 5, 4, 3, 2, 9, 8, 7, 6, 5, 4, 3, 2];
    let soma = 0;
    for (let i = 0; i < qtd; i++) soma += valor(cnpj[i]) * pesos[i];
    const resto = soma % 11;
    return resto < 2 ? 0 : 11 - resto;
  };
  if (dv(12) !== Number(cnpj[12]) || dv(13) !== Number(cnpj[13])) {
    return { valido: false, motivo: 'CNPJ inválido (dígitos verificadores não conferem).' };
  }
  return { valido: true, documento: cnpj };
}

/** Valida conforme o tipo de vínculo: CLT → CPF, PJ → CNPJ. */
export function validarDocumento(tipoVinculo, entrada) {
  return tipoVinculo === 'PJ' ? validarCNPJ(entrada) : validarCPF(entrada);
}

// ── Formatação ───────────────────────────────────────────────
/** "12345678909" → "123.456.789-09" (aceita digitação parcial, para usar como máscara). */
export function formatarCPF(texto) {
  const d = somenteDigitos(texto).slice(0, 11);
  if (d.length <= 3) return d;
  if (d.length <= 6) return `${d.slice(0, 3)}.${d.slice(3)}`;
  if (d.length <= 9) return `${d.slice(0, 3)}.${d.slice(3, 6)}.${d.slice(6)}`;
  return `${d.slice(0, 3)}.${d.slice(3, 6)}.${d.slice(6, 9)}-${d.slice(9)}`;
}

/** "12ABC34501DE35" → "12.ABC.345/01DE-35" (também parcial). */
export function formatarCNPJ(texto) {
  const c = limparCNPJ(texto).slice(0, 14);
  if (c.length <= 2) return c;
  if (c.length <= 5) return `${c.slice(0, 2)}.${c.slice(2)}`;
  if (c.length <= 8) return `${c.slice(0, 2)}.${c.slice(2, 5)}.${c.slice(5)}`;
  if (c.length <= 12) return `${c.slice(0, 2)}.${c.slice(2, 5)}.${c.slice(5, 8)}/${c.slice(8)}`;
  return `${c.slice(0, 2)}.${c.slice(2, 5)}.${c.slice(5, 8)}/${c.slice(8, 12)}-${c.slice(12)}`;
}

export function formatarDocumento(tipoVinculo, texto) {
  return tipoVinculo === 'PJ' ? formatarCNPJ(texto) : formatarCPF(texto);
}

// ── Máscara para listagens (LGPD) ────────────────────────────
/**
 * Esconde o começo e o fim do CPF: "12345678909" → "***.456.789-**".
 * O meio basta para conferir "é essa pessoa mesmo?" sem expor o número inteiro.
 */
export function mascararCPF(texto) {
  const d = somenteDigitos(texto);
  if (d.length !== 11) return '***.***.***-**';
  return `***.${d.slice(3, 6)}.${d.slice(6, 9)}-**`;
}

// CNPJ é dado de empresa e público na Receita, mas um MEI usa o próprio
// nome; por cautela mostramos só o começo: 12.345.678/0001-95 vira 12.345.(resto oculto).
// (Comentário com // de propósito: dentro de /* */ a sequência "asterisco + barra"
//  da máscara fecharia o comentário e quebraria o arquivo.)
export function mascararCNPJ(texto) {
  const c = limparCNPJ(texto);
  if (c.length !== 14) return '**.***.***/****-**';
  return `${c.slice(0, 2)}.${c.slice(2, 5)}.***/****-**`;
}

export function mascararDocumento(tipoVinculo, texto) {
  return tipoVinculo === 'PJ' ? mascararCNPJ(texto) : mascararCPF(texto);
}
