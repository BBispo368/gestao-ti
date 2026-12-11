// ============================================================
//  Testes das funções de imei.js
//  Rode no terminal, na pasta do projeto:   node tests/imei.test.mjs
//  "assert" é um módulo nativo do Node: se a condição for falsa,
//  ele para o script e mostra qual teste falhou.
// ============================================================
import assert from 'node:assert/strict';
import {
  somenteDigitos, calcularDigitoLuhn, validarIMEI,
  extrairTAC, formatarLinha, validarLinha
} from '../js/celulares/imei.js';

// IMEI de exemplo amplamente usado em documentação (dígito verificador = 8).
const IMEI_OK = '490154203237518';

assert.equal(somenteDigitos('IMEI: 49-015420-323751-8'), IMEI_OK);
assert.equal(calcularDigitoLuhn(IMEI_OK.slice(0, 14)), 8);

assert.equal(validarIMEI(IMEI_OK).valido, true);
assert.equal(validarIMEI('IMEI1 49 015420 323751 8').valido, true, 'aceita espaços e prefixo');
assert.equal(validarIMEI('490154203237519').valido, false, 'dígito verificador errado');
assert.match(validarIMEI('49015420323751').motivo, /490154203237518/, '14 dígitos sugere o completo');
assert.match(validarIMEI('4901542032375181').motivo, /IMEISV/);
assert.match(validarIMEI('7891234567895').motivo, /EAN/);
assert.equal(validarIMEI('').valido, false);

assert.equal(extrairTAC(IMEI_OK), '49015420');
assert.equal(extrairTAC('123'), null);

assert.equal(formatarLinha('37999998888'), '(37) 99999-8888');
assert.equal(formatarLinha('379'), '(37) 9');
assert.equal(validarLinha('').valido, true, 'linha vazia é permitida');
assert.equal(validarLinha('(37) 99999-8888').valido, true);
assert.equal(validarLinha('(37) 3333-4444').valido, false, 'fixo não é aceito');

console.log('✔ Todos os testes de imei.js passaram.');
