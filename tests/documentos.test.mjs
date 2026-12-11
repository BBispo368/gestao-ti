// Testes de documentos.js — rode com:  node tests/documentos.test.mjs
import assert from 'node:assert/strict';
import {
  validarCPF, validarCNPJ, validarDocumento,
  formatarCPF, formatarCNPJ, mascararCPF, mascararCNPJ
} from '../js/celulares/documentos.js';

// CPF de exemplo com dígitos válidos (gerado para teste, não pertence a ninguém conhecido).
assert.equal(validarCPF('529.982.247-25').valido, true);
assert.equal(validarCPF('52998224725').documento, '52998224725');
assert.equal(validarCPF('529.982.247-24').valido, false, 'DV errado');
assert.equal(validarCPF('111.111.111-11').valido, false, 'dígitos repetidos');
assert.equal(validarCPF('123').valido, false);

// CNPJ numérico (exemplo clássico de documentação) e alfanumérico (exemplo da Receita).
assert.equal(validarCNPJ('11.222.333/0001-81').valido, true);
assert.equal(validarCNPJ('11.222.333/0001-82').valido, false);
assert.equal(validarCNPJ('12.ABC.345/01DE-35').valido, true, 'CNPJ alfanumérico');
assert.equal(validarCNPJ('12abc34501de35').documento, '12ABC34501DE35', 'aceita minúsculas');
assert.equal(validarCNPJ('00.000.000/0000-00').valido, false);

assert.equal(validarDocumento('CLT', '529.982.247-25').valido, true);
assert.equal(validarDocumento('PJ', '529.982.247-25').valido, false, 'PJ exige CNPJ');

assert.equal(formatarCPF('52998224725'), '529.982.247-25');
assert.equal(formatarCPF('5299'), '529.9');
assert.equal(formatarCNPJ('11222333000181'), '11.222.333/0001-81');
assert.equal(formatarCNPJ('12abc34501de35'), '12.ABC.345/01DE-35');

assert.equal(mascararCPF('52998224725'), '***.982.247-**');
assert.equal(mascararCNPJ('11222333000181'), '11.222.***/****-**');

console.log('✔ Todos os testes de documentos.js passaram.');
