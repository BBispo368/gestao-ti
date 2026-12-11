// ============================================================
//  imei.js — Regras de validação de IMEI, TAC e linha telefônica
// ------------------------------------------------------------
//  Este arquivo tem só "funções puras": recebem um valor e
//  devolvem um resultado, sem mexer na tela nem no banco.
//  Vantagem: dá para testar tudo no terminal com
//      node tests/imei.test.mjs
//  sem abrir o navegador.
// ============================================================

/**
 * Deixa só os dígitos de um texto.
 * Ex.: "IMEI: 35-209900-176148-1" → "352099001761481"
 * Útil porque etiquetas e leitores às vezes trazem prefixos,
 * espaços ou traços junto com o número.
 */
export function somenteDigitos(texto) {
  return String(texto ?? '').replace(/\D/g, '');
}

/**
 * Calcula o dígito verificador de Luhn para os 14 primeiros dígitos.
 *
 * Como funciona o algoritmo de Luhn (o mesmo de cartão de crédito):
 *  1. Percorre os dígitos da esquerda para a direita.
 *  2. Os dígitos nas posições pares (2º, 4º, 6º...) são dobrados.
 *     Se o dobro passar de 9, soma os dois algarismos (ex.: 14 → 1+4 = 5),
 *     que é o mesmo que subtrair 9.
 *  3. Soma tudo. O dígito verificador é o que falta para a soma
 *     chegar ao próximo múltiplo de 10.
 */
export function calcularDigitoLuhn(primeiros14) {
  let soma = 0;
  for (let i = 0; i < 14; i++) {
    let d = Number(primeiros14[i]);
    if (i % 2 === 1) {          // posição par na contagem humana (2º, 4º...)
      d = d * 2;
      if (d > 9) d = d - 9;
    }
    soma += d;
  }
  return (10 - (soma % 10)) % 10;
}

/**
 * Valida um IMEI e explica o motivo quando ele não é válido.
 *
 * Retorna um objeto, em vez de só true/false, para a tela poder
 * mostrar uma mensagem útil ao usuário:
 *   { valido: true,  imei: "352099001761481" }
 *   { valido: false, imei: "...", motivo: "Tem 13 dígitos..." }
 */
export function validarIMEI(entrada) {
  // Remove rótulos como "IMEI1:", "IMEI 2" antes de pegar os dígitos.
  // Sem isso, o "1" de "IMEI1" viraria parte do número (16 dígitos).
  const semRotulo = String(entrada ?? '').replace(/IMEI\s*[12]?/gi, '');
  const imei = somenteDigitos(semRotulo);

  if (imei.length === 0) {
    return { valido: false, imei, motivo: 'Nenhum número encontrado.' };
  }

  if (imei.length === 14) {
    // Algumas etiquetas antigas mostram só 14 dígitos (sem o verificador).
    const dv = calcularDigitoLuhn(imei);
    return {
      valido: false, imei,
      motivo: `Tem 14 dígitos. Parece um IMEI sem o dígito verificador — o completo seria ${imei}${dv}.`
    };
  }

  if (imei.length === 16) {
    // IMEISV = IMEI + versão de software. Não é o que vai no termo.
    return {
      valido: false, imei,
      motivo: 'Tem 16 dígitos. Parece um IMEISV (IMEI + versão de software), não o IMEI.'
    };
  }

  if (imei.length !== 15) {
    // Ex.: 13 dígitos costuma ser o código de barras do produto (EAN-13).
    const dica = imei.length === 13 ? ' Parece o código do produto (EAN), não o IMEI.' : '';
    return { valido: false, imei, motivo: `Tem ${imei.length} dígitos; um IMEI tem 15.${dica}` };
  }

  const esperado = calcularDigitoLuhn(imei.slice(0, 14));
  if (Number(imei[14]) !== esperado) {
    return {
      valido: false, imei,
      motivo: `Dígito verificador não confere (termina em ${imei[14]}, deveria ser ${esperado}). Confira se há algum número trocado.`
    };
  }

  return { valido: true, imei };
}

/**
 * TAC (Type Allocation Code) = os 8 primeiros dígitos do IMEI.
 * Todos os aparelhos do mesmo modelo compartilham o mesmo TAC,
 * por isso usamos ele como "chave" da tabela de modelos.
 */
export function extrairTAC(imei) {
  const d = somenteDigitos(imei);
  return d.length >= 8 ? d.slice(0, 8) : null;
}

/**
 * Formata a linha enquanto o usuário digita: "37999998888" → "(37) 99999-8888".
 * Aceita digitação parcial, então funciona como máscara de campo.
 */
export function formatarLinha(texto) {
  const d = somenteDigitos(texto).slice(0, 11);
  if (d.length === 0) return '';
  if (d.length <= 2) return `(${d}`;
  if (d.length <= 7) return `(${d.slice(0, 2)}) ${d.slice(2)}`;
  return `(${d.slice(0, 2)}) ${d.slice(2, 7)}-${d.slice(7)}`;
}

/**
 * Linha de celular brasileira: DDD (2 dígitos) + 9 + 8 dígitos = 11 dígitos.
 * Campo opcional: vazio é aceito (aparelho em estoque pode não ter chip).
 */
export function validarLinha(texto) {
  const d = somenteDigitos(texto);
  if (d.length === 0) return { valido: true };
  if (d.length !== 11) return { valido: false, motivo: 'A linha deve ter DDD + 9 dígitos, ex.: (37) 99999-8888.' };
  if (d[2] !== '9') return { valido: false, motivo: 'Número de celular deve começar com 9 depois do DDD.' };
  return { valido: true };
}
