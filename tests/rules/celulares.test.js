/* eslint-disable no-undef */
'use strict';

// =====================================================================
//  Testes das regras do MÓDULO DE CELULARES (fases 1 e 2)
//  Mesmo emulador e mesmo firestore.rules da suíte principal. Rodar:
//    npx firebase emulators:exec --only firestore "npx mocha celulares.test.js"
//  Cada "it" é uma situação: assertSucceeds = a regra deve PERMITIR,
//  assertFails = a regra deve BLOQUEAR.
// =====================================================================

const fs = require('fs');
const path = require('path');
const { initializeTestEnvironment, assertSucceeds, assertFails } = require('@firebase/rules-unit-testing');
const {
  doc, getDoc, getDocs, setDoc, updateDoc, deleteDoc, collection, writeBatch, Timestamp,
} = require('firebase/firestore');

const IMEI = '490154203237518';
const IMEI2 = '356938035643809';
let testEnv;

// Conta do painel (e-mail/senha). Só "breno" está em autorizados/.
const painel = (uid) => testEnv.authenticatedContext(uid, {
  email: `${uid}@empresa.com.br`, email_verified: true,
  firebase: { sign_in_provider: 'password', identities: {} },
}).firestore();
// Conta anônima (quiosque) — nunca pode acessar, mesmo com o UID na lista.
const anonimo = (uid) => testEnv.authenticatedContext(uid, {
  firebase: { sign_in_provider: 'anonymous', identities: {} },
}).firestore();

const celular = (extra = {}) => Object.assign({
  imei1: IMEI, imei2: '', serie: 'ZF1', modelo: 'MOTO G35 5G 256GB', numeroModelo: 'XT2433-2',
  patrimonio: '001', linha: '(37) 99999-8888', status: 'estoque', observacoes: '', tac: '49015420',
}, extra);
const responsavel = (extra = {}) => Object.assign({
  nome: 'Fulano de Tal', tipoVinculo: 'CLT', documento: '52998224725', setor: 'Comercial', ativo: true,
}, extra);
const vinculo = (extra = {}) => Object.assign({
  celularId: IMEI, celularModelo: 'MOTO G35', patrimonio: '001',
  responsavelId: 'r1', responsavelNome: 'Fulano de Tal', tipoVinculo: 'CLT', setor: 'Comercial',
  linha: '(37) 99999-8888', inicio: Timestamp.fromDate(new Date('2026-12-01T12:00:00')),
  fim: null, ativo: true, observacoes: '',
}, extra);

before(async function () {
  this.timeout(30000);
  const [host, port] = (process.env.FIRESTORE_EMULATOR_HOST || '127.0.0.1:8080').split(':');
  testEnv = await initializeTestEnvironment({
    projectId: 'demo-inventario',
    firestore: { rules: fs.readFileSync(path.resolve(__dirname, '../../firestore.rules'), 'utf8'), host, port: Number(port) },
  });
});
after(async () => { if (testEnv) await testEnv.cleanup(); });

beforeEach(async () => {
  await testEnv.clearFirestore();
  await testEnv.withSecurityRulesDisabled(async (ctx) => {
    const db = ctx.firestore();
    await setDoc(doc(db, 'autorizados', 'breno'), { nome: 'Breno' });
    await setDoc(doc(db, 'autorizados', 'quiosque1'), { nome: 'conta anônima indevida' });
    await setDoc(doc(db, 'celulares', IMEI), celular());
    await setDoc(doc(db, 'responsaveis', 'r1'), responsavel());
  });
});

// Simula a transação de vincular (vinculos.js): cria o vínculo e atualiza o celular juntos.
function lotevincular(db, vincId = 'v1', extraVinc = {}) {
  const b = writeBatch(db);
  b.set(doc(db, 'vinculos', vincId), vinculo(extraVinc));
  b.update(doc(db, 'celulares', IMEI), {
    status: 'em_uso', vinculoAtualId: vincId,
    responsavelAtual: { id: 'r1', nome: 'Fulano de Tal', setor: 'Comercial', tipoVinculo: 'CLT' },
  });
  return b.commit();
}
async function semearVinculado() {
  await testEnv.withSecurityRulesDisabled((ctx) => lotevincular(ctx.firestore()));
}

describe('Celulares — acesso (LGPD)', () => {
  it('autorizado lê celulares', () => assertSucceeds(getDoc(doc(painel('breno'), 'celulares', IMEI))));
  it('painel NÃO autorizado não lê', () => assertFails(getDoc(doc(painel('outro'), 'celulares', IMEI))));
  it('conta anônima não lê, mesmo com UID em autorizados', () =>
    assertFails(getDoc(doc(anonimo('quiosque1'), 'celulares', IMEI))));
  it('usuário confere o próprio autorizados/{uid}', () => assertSucceeds(getDoc(doc(painel('breno'), 'autorizados', 'breno'))));
  it('ninguém lista autorizados', () => assertFails(getDocs(collection(painel('breno'), 'autorizados'))));
  it('ninguém se autoriza pelo site', () => assertFails(setDoc(doc(painel('outro'), 'autorizados', 'outro'), { nome: 'x' })));
});

describe('Celulares — cadastro', () => {
  it('cria com ID = IMEI 1', () =>
    assertSucceeds(setDoc(doc(painel('breno'), 'celulares', IMEI2), celular({ imei1: IMEI2 }))));
  it('bloqueia ID diferente do IMEI 1', () =>
    assertFails(setDoc(doc(painel('breno'), 'celulares', IMEI2), celular())));
  it('bloqueia IMEI com 14 dígitos', () =>
    assertFails(setDoc(doc(painel('breno'), 'celulares', '49015420323751'), celular({ imei1: '49015420323751' }))));
  it('bloqueia status inventado', () =>
    assertFails(updateDoc(doc(painel('breno'), 'celulares', IMEI), { status: 'emprestado' })));
  it('bloqueia troca do IMEI 1 na edição', () =>
    assertFails(updateDoc(doc(painel('breno'), 'celulares', IMEI), { imei1: IMEI2 })));
});

describe('Responsáveis', () => {
  it('cria CLT com CPF', () => assertSucceeds(setDoc(doc(painel('breno'), 'responsaveis', 'r2'), responsavel())));
  it('cria PJ com CNPJ alfanumérico', () =>
    assertSucceeds(setDoc(doc(painel('breno'), 'responsaveis', 'r2'), responsavel({ tipoVinculo: 'PJ', documento: '12ABC34501DE35' }))));
  it('bloqueia CLT com documento de 14 caracteres', () =>
    assertFails(setDoc(doc(painel('breno'), 'responsaveis', 'r2'), responsavel({ documento: '11222333000181' }))));
  it('bloqueia CPF com pontuação (deve ser gravado só com números)', () =>
    assertFails(setDoc(doc(painel('breno'), 'responsaveis', 'r2'), responsavel({ documento: '529.982.247-25' }))));
  it('não autorizado não lê CPF', () => assertFails(getDoc(doc(painel('outro'), 'responsaveis', 'r1'))));
});

describe('Vínculos — entrega', () => {
  it('vincula (vínculo + celular na mesma transação)', () => assertSucceeds(lotevincular(painel('breno'))));
  it('bloqueia vínculo "solto" (sem atualizar o celular)', () =>
    assertFails(setDoc(doc(painel('breno'), 'vinculos', 'v1'), vinculo())));
  it('bloqueia vínculo já nascendo encerrado', () =>
    assertFails(lotevincular(painel('breno'), 'v1', { ativo: false })));
  it('não autorizado não vincula', () => assertFails(lotevincular(painel('outro'))));
});

describe('Vínculos — com aparelho em uso', () => {
  beforeEach(semearVinculado);

  it('bloqueia mudar o status para estoque sem devolução', () =>
    assertFails(updateDoc(doc(painel('breno'), 'celulares', IMEI), { status: 'estoque' })));
  it('permite editar outros dados mantendo "em uso"', () =>
    assertSucceeds(updateDoc(doc(painel('breno'), 'celulares', IMEI), { observacoes: 'película nova' })));

  it('registra a devolução (vínculo + celular juntos)', () => {
    const db = painel('breno');
    const b = writeBatch(db);
    b.update(doc(db, 'vinculos', 'v1'), {
      ativo: false, fim: Timestamp.fromDate(new Date('2026-12-10T12:00:00')), observacoesDevolucao: 'ok',
      encerradoPor: 'breno@empresa.com.br',
    });
    b.update(doc(db, 'celulares', IMEI), { status: 'estoque', vinculoAtualId: null, responsavelAtual: null });
    return assertSucceeds(b.commit());
  });
  it('bloqueia devolução com data antes da entrega', () =>
    assertFails(updateDoc(doc(painel('breno'), 'vinculos', 'v1'), {
      ativo: false, fim: Timestamp.fromDate(new Date('2026-11-01T12:00:00')),
    })));
  it('bloqueia alterar o responsável de um vínculo (histórico não muda)', () =>
    assertFails(updateDoc(doc(painel('breno'), 'vinculos', 'v1'), { responsavelNome: 'Outra Pessoa' })));
  it('bloqueia apagar histórico', () => assertFails(deleteDoc(doc(painel('breno'), 'vinculos', 'v1'))));
});

describe('Linhas', () => {
  const linha = (extra = {}) => Object.assign({
    numero: '(37) 99875-0576', usuarioAnotado: 'LEANDRO', email: 'leandro@gmail.com',
    slack: true, certtus: false, touch: false, situacao: 'ativa', observacoes: '',
  }, extra);
  it('autorizado cria linha com ID = 11 dígitos', () =>
    assertSucceeds(setDoc(doc(painel('breno'), 'linhas', '37998750576'), linha())));
  it('bloqueia ID sem DDD', () => assertFails(setDoc(doc(painel('breno'), 'linhas', '998750576'), linha())));
  it('bloqueia situação inventada', () =>
    assertFails(setDoc(doc(painel('breno'), 'linhas', '37998750576'), linha({ situacao: 'perdida' }))));
  it('bloqueia app que não é verdadeiro/falso', () =>
    assertFails(setDoc(doc(painel('breno'), 'linhas', '37998750576'), linha({ slack: 'sim' }))));
  it('não autorizado não lê', () => assertFails(getDoc(doc(painel('outro'), 'linhas', '37998750576'))));
});
