// Testes da importação por planilha. Rodar: node tests/importacao.test.mjs
import assert from 'node:assert/strict';
import { mapearColunas, validarAparelhos, validarResponsaveis, textoCelula } from '../js/celulares/importacao.js';

// ── Cabeçalhos com nomes variados ──
const { mapa, ignoradas } = mapearColunas(['IMEI 1', 'IMEI (SLOT 2)', 'Nº de Série', 'Modelo', 'Nº do modelo', 'Patrimônio', 'Linha', 'Situação', 'Cor'], 'aparelhos');
assert.equal(mapa.imei1, 'IMEI 1');
assert.equal(mapa.imei2, 'IMEI (SLOT 2)');
assert.equal(mapa.serie, 'Nº de Série');
assert.equal(mapa.numeroModelo, 'Nº do modelo');
assert.equal(mapa.status, 'Situação');
assert.deepEqual(ignoradas, ['Cor']);

// ── IMEI que o Excel guardou como número não pode virar "4,9E+14" ──
assert.equal(textoCelula(490154203237518), '490154203237518');

const existentes = {
  ids: new Set(['356938035643809']), imei2: new Set(), patrimonios: new Set(['0001']),
  tacs: new Map([['49015420', { modelo: 'MOTO G35 5G', numeroModelo: 'XT2433-2' }]])
};
const linhas = [
  { 'IMEI 1': 490154203237518, 'Patrimônio': '0947', 'Situação': 'Em uso' },              // ok, modelo pelo TAC
  { 'IMEI 1': '490154203237519', 'Modelo': 'X', 'Nº do modelo': 'Y' },                      // Luhn errado
  { 'IMEI 1': '356938035643809', 'Modelo': 'X', 'Nº do modelo': 'Y' },                      // já cadastrado
  { 'IMEI 1': '490154203237518', 'Modelo': 'X', 'Nº do modelo': 'Y', 'Patrimônio': '0947' }, // repetido no arquivo
  { 'IMEI 1': '353918053123455', 'Modelo': 'X', 'Nº do modelo': 'Y', 'Situação': 'emprestado', 'Patrimônio': 1 } // status ruim + patrimônio número
];
const r = validarAparelhos(linhas, mapa, existentes);
assert.equal(r[0].erros.length, 0, r[0].erros.join());
assert.equal(r[0].dados.modelo, 'MOTO G35 5G');
assert.equal(r[0].dados.status, 'em_uso');
assert.equal(r[0].linha, 2);
assert.ok(r[1].erros.some((e) => e.includes('IMEI 1')));
assert.ok(r[2].erros.some((e) => e.includes('já está cadastrado')));
assert.ok(r[3].erros.some((e) => e.includes('repetido na planilha (linha 2)')));
assert.ok(r[3].erros.some((e) => e.includes('Patrimônio 0947 repetido')));
assert.ok(r[4].erros.some((e) => e.includes('não reconhecido')));
assert.ok(r[4].avisos.some((a) => a.includes('zero à esquerda')));

// ── Responsáveis ──
const m2 = mapearColunas(['Nome', 'CPF/CNPJ', 'Setor', 'Tipo'], 'responsaveis').mapa;
const resp = validarResponsaveis([
  { 'Nome': 'João  da Silva', 'CPF/CNPJ': '529.982.247-25', 'Setor': 'Comercial', 'Tipo': 'CLT' },
  { 'Nome': 'Fulano ME', 'CPF/CNPJ': '12.ABC.345/01DE-35', 'Setor': 'Vendas', 'Tipo': 'PJ' },
  { 'Nome': 'Zero', 'CPF/CNPJ': 8862086610, 'Setor': 'TI', 'Tipo': '' },     // Excel tirou o 0 do CPF
  { 'Nome': 'Repetido', 'CPF/CNPJ': '52998224725', 'Setor': 'X', 'Tipo': 'clt' },
  { 'Nome': 'Ruim', 'CPF/CNPJ': '111.111.111-11', 'Setor': '', 'Tipo': 'CLT' }
], m2, { documentos: new Set() });
assert.equal(resp[0].erros.length, 0, resp[0].erros.join());
assert.equal(resp[0].dados.nome, 'João da Silva');
assert.equal(resp[0].dados.documento, '52998224725');
assert.equal(resp[1].dados.tipoVinculo, 'PJ');
assert.equal(resp[1].erros.length, 0, resp[1].erros.join());
assert.equal(resp[2].dados.documento, '08862086610');
assert.equal(resp[2].erros.length, 0, resp[2].erros.join());
assert.ok(resp[3].erros.some((e) => e.includes('repetido')));
assert.ok(resp[4].erros.some((e) => e.includes('CPF')) && resp[4].erros.some((e) => e.includes('Setor')));

console.log('✔ Todos os testes de importacao.js passaram.');

// ── Linhas (planilha de controle da Vivo) ──
const { validarLinhas } = await import('../js/celulares/importacao.js');
const mL = mapearColunas(['USUARIO CADASTRADO', 'GMAIL', 'NUMERO', 'SLACK', 'CERTTUS', 'TOUCH', 'CONTAGEM SLACK'], 'linhas');
assert.equal(mL.mapa.numero, 'NUMERO');
assert.equal(mL.mapa.usuarioAnotado, 'USUARIO CADASTRADO');
assert.equal(mL.mapa.email, 'GMAIL');
assert.deepEqual(mL.ignoradas, ['CONTAGEM SLACK']);
const rL = validarLinhas([
  { 'USUARIO CADASTRADO': '?', 'GMAIL': '', 'NUMERO': '99875-0576', 'SLACK': false, 'CERTTUS': false, 'TOUCH': false },
  { 'USUARIO CADASTRADO': 'ADEMILTON', 'GMAIL': 'Fulano@Gmail.com', 'NUMERO': '99813-8428', 'SLACK': true, 'CERTTUS': true, 'TOUCH': 'x' },
  { 'USUARIO CADASTRADO': 'Dup', 'NUMERO': '(37) 99813-8428' },
  { 'USUARIO CADASTRADO': 'Já existe', 'NUMERO': '37999998888' },
  { 'USUARIO CADASTRADO': 'Fixo', 'NUMERO': '3522-4050' }
], mL.mapa, { numeros: new Set(['37999998888']) });
assert.equal(rL[0].erros.length, 0, rL[0].erros.join());
assert.equal(rL[0].id, '37998750576');
assert.equal(rL[0].dados.numero, '(37) 99875-0576');
assert.equal(rL[0].dados.usuarioAnotado, '');
assert.equal(rL[1].dados.email, 'fulano@gmail.com');
assert.deepEqual([rL[1].dados.slack, rL[1].dados.certtus, rL[1].dados.touch], [true, true, true]);
assert.ok(rL[2].erros.some((e) => e.includes('repetido')));
assert.ok(rL[3].erros.some((e) => e.includes('já cadastrada')));
assert.ok(rL[4].erros.length);
console.log('✔ Testes de linhas passaram.');
const rN = validarLinhas([{ 'NUMERO': '99812-5649', 'GMAIL': 'telefone e chip' }], mL.mapa, { numeros: new Set() });
assert.equal(rN[0].erros.length, 0, rN[0].erros.join());
assert.equal(rN[0].dados.email, '');
assert.equal(rN[0].dados.observacoes, 'telefone e chip');
console.log('✔ Anotação na coluna de e-mail vai para Observações.');
