/* eslint-disable no-undef */
'use strict';

// =====================================================================
//  Testes das regras do Firestore — arquitetura v2 (ARQUITETURA_V2.md)
//  Rodar com o emulador (ver README.md):
//    npx firebase emulators:exec --only firestore "npx mocha regras.test.js"
// =====================================================================

const fs = require('fs');
const path = require('path');
const {
  initializeTestEnvironment,
  assertSucceeds,
  assertFails,
} = require('@firebase/rules-unit-testing');
const {
  doc, getDoc, getDocs, setDoc, updateDoc, addDoc, deleteDoc,
  collection, query, where, orderBy, limit, writeBatch,
  serverTimestamp, deleteField, Timestamp,
} = require('firebase/firestore');

const PROJECT_ID = 'demo-inventario';
const ADMIN_EMAIL = 't.i@bombasdieselbomdespacho.com.br';
const MIN = 60 * 1000;

let testEnv;

// ---------------------------------------------------------------------
// Contextos (quem está chamando)
// ---------------------------------------------------------------------

// Conta do painel (e-mail/senha)
function painel(uid, email) {
  return testEnv.authenticatedContext(uid, {
    email: email || `${uid}@empresa.com.br`,
    email_verified: true,
    firebase: { sign_in_provider: 'password', identities: {} },
  }).firestore();
}

// Conta do painel com e-mail NÃO verificado (A3/A4 da auditoria)
function painelNaoVerificado(uid, email) {
  return testEnv.authenticatedContext(uid, {
    email: email || `${uid}@empresa.com.br`,
    email_verified: false,
    firebase: { sign_in_provider: 'password', identities: {} },
  }).firestore();
}

// Conta anônima (dispositivo). `extras` permite forjar claims (ex.: email).
function anonimo(uid, extras) {
  return testEnv.authenticatedContext(uid, Object.assign({
    firebase: { sign_in_provider: 'anonymous', identities: {} },
  }, extras || {})).firestore();
}

// Token com provedor 'custom' (padrão do emulador) — não é painel nem dispositivo
function custom(uid, extras) {
  return testEnv.authenticatedContext(uid, extras || {}).firestore();
}

// Cliente legado sem login (Python AcessoTI / app Kivy do tablet)
function semLogin() {
  return testEnv.unauthenticatedContext().firestore();
}

const futuro = (min) => Timestamp.fromMillis(Date.now() + min * MIN);
const passado = (min) => Timestamp.fromMillis(Date.now() - min * MIN);

// ---------------------------------------------------------------------
// Dados iniciais (gravados sem regras)
// ---------------------------------------------------------------------
async function semear({ modoLegado = false, semSeguranca = false } = {}) {
  await testEnv.withSecurityRulesDisabled(async (ctx) => {
    const db = ctx.firestore();
    const agora = Timestamp.now();
    const u = (id, extra) => setDoc(doc(db, 'usuarios', id), Object.assign({
      uid: id, email: `${id}@empresa.com.br`, emailLower: `${id}@empresa.com.br`,
      displayName: id, role: 'user', isActive: true, liberado_v2: true, canMove: false, canEditAssets: false,
    }, extra));

    await Promise.all([
      u('u-admin', { role: 'admin', canMove: true, canEditAssets: true }),
      u('u-admin-inativo', { role: 'admin', isActive: false, canMove: true, canEditAssets: true }),
      u('u-ativo', {}),
      u('u-mover', { canMove: true }),
      u('u-editor', { canEditAssets: true }),
      u('u-inativo', { isActive: false, canMove: true, canEditAssets: true }),
      // perfil antigo, sem o campo isActive (agora é INATIVO: ausente = false)
      setDoc(doc(db, 'usuarios', 'u-antigo'), {
        uid: 'u-antigo', email: 'u-antigo@empresa.com.br', emailLower: 'u-antigo@empresa.com.br',
        displayName: 'Antigo', role: 'user', canMove: true,
      }),
      // role admin, mas sem isActive (não é admin: isActive precisa ser true)
      setDoc(doc(db, 'usuarios', 'u-admin-sem-isactive'), {
        uid: 'u-admin-sem-isactive', email: 'u-admin-sem-isactive@empresa.com.br', role: 'admin',
        canMove: true, canEditAssets: true,
      }),
      // pré-cadastro com id diferente do uid real: o caminho "por e-mail" foi removido
      setDoc(doc(db, 'usuarios', 'pre-cadastro'), {
        uid: 'pre-cadastro', email: 'novo@empresa.com.br', emailLower: 'novo@empresa.com.br',
        displayName: 'Novo', role: 'user', isActive: true, liberado_v2: true, canMove: true, canEditAssets: false,
      }),

      setDoc(doc(db, 'dispositivos', 'd-pendente'), {
        status_aprovacao: 'pendente', tipo: 'desktop', hostname: 'PC-PEND', criado_em: agora,
      }),
      setDoc(doc(db, 'dispositivos', 'd-aprovado'), {
        status_aprovacao: 'aprovado', equipamento_id: 'eq-1', aprovado_por: 'TI', aprovado_em: agora,
        tipo: 'notebook', hostname: 'PC-01', criado_em: agora,
        ultimo_contato: Timestamp.fromMillis(Date.now() - 10 * MIN),   // heartbeat de 10 min atrás
      }),
      // último contato agora há pouco: um novo heartbeat antes de 60 s é negado
      setDoc(doc(db, 'dispositivos', 'd-recente'), {
        status_aprovacao: 'pendente', tipo: 'desktop', hostname: 'PC-REC', criado_em: agora, ultimo_contato: agora,
      }),
      setDoc(doc(db, 'dispositivos', 'd-aprovado2'), {
        status_aprovacao: 'aprovado', equipamento_id: 'eq-2', tipo: 'desktop', hostname: 'PC-02', criado_em: agora,
      }),
      setDoc(doc(db, 'dispositivos', 'd-revogado'), {
        status_aprovacao: 'revogado', equipamento_id: 'eq-3', tipo: 'desktop', hostname: 'PC-03', criado_em: agora,
      }),
      setDoc(doc(db, 'dispositivos/d-aprovado/localizacoes', 'atual'), {
        lat: -19.73, lon: -45.25, precisao_m: 30, fonte: 'windows', quando: agora,
      }),
      setDoc(doc(db, 'dispositivos/d-aprovado/localizacoes', 'h1'), {
        lat: -19.70, lon: -45.20, precisao_m: 50, fonte: 'gps', quando: agora,
      }),

      setDoc(doc(db, 'equipamentos', 'eq-1'), {
        nome: 'Notebook Financeiro', nome_pc: 'PC-01', mac_address: 'AA:AA', status: 'Em Estoque',
        usuario_atual: '', setor_atual: '', device_uid: 'd-aprovado', data_cadastro: agora,
      }),
      setDoc(doc(db, 'equipamentos', 'eq-2'), {
        nome: 'Desktop Comercial', nome_pc: 'PC-02', mac_address: 'BB:BB', status: 'Em Uso',
        usuario_atual: 'Maria', setor_atual: 'Comercial', device_uid: 'd-aprovado2', data_cadastro: agora,
      }),
      // revogado, mas o device_uid ficou para trás (testa a checagem de aprovado no update)
      setDoc(doc(db, 'equipamentos', 'eq-3'), {
        nome: 'Desktop Antigo', nome_pc: 'PC-03', mac_address: 'CC:CC', status: 'Em Estoque',
        device_uid: 'd-revogado', data_cadastro: agora,
      }),
      setDoc(doc(db, 'equipamentos', 'eq-livre'), {
        nome: 'Desktop Livre', nome_pc: 'PC-LIVRE', mac_address: 'DD:DD', status: 'Em Estoque', data_cadastro: agora,
      }),
      setDoc(doc(db, 'equipamentos', 'eq-dup'), {
        nome: 'Duplicado', nome_pc: 'PC-DUP', mac_address: 'EE:EE', status: 'Em Estoque', data_cadastro: agora,
      }),

      setDoc(doc(db, 'movimentacoes', 'mov-1'), {
        equipamento_id: 'eq-dup', acao: 'login', timestamp: agora, observacoes: 'antiga', origem: 'painel_web',
      }),
      setDoc(doc(db, 'manutencoes', 'man-1'), {
        equipamento_id: 'eq-dup', tipo: 'Preventiva', status_manutencao: 'Agendada', data_agendamento: '2026-12-01',
      }),
      setDoc(doc(db, 'perifericos', 'per-1'), {
        nome: 'Monitor', status: 'Em Estoque', equipamento_id: 'eq-dup', data_cadastro: agora,
      }),

      setDoc(doc(db, 'configuracoes', 'versao_desktop'), { versao: '1.0.0', url_download: 'https://x/a.exe', sha256: 'ab' }),
      setDoc(doc(db, 'configuracoes', 'versao_quiosque'), { versao: '2.0.0', url_download: 'https://x/q.exe', sha256: 'ab', assinatura: 'AA==' }),
      setDoc(doc(db, 'configuracoes', 'agente'), {
        processos_diagnostico: ['anydesk'], bloquear_remoto_em_diagnostico: true, intervalo_heartbeat_min: 10,
      }),
      setDoc(doc(db, 'configuracoes', 'secreta'), { x: 1 }),
    ]);

    if (!semSeguranca) {
      await setDoc(doc(db, 'configuracoes', 'seguranca'), { modo_legado: modoLegado });
    }
  });
}

// Movimentação válida de um dispositivo aprovado (como o quiosque v2 monta)
function movDispositivo(uid, equipamentoId, extra) {
  return Object.assign({
    equipamento_id: equipamentoId,
    nome_pc: 'PC-01',
    mac_address: 'AA:AA',
    usuario_nome: 'João da Silva',
    usuario_setor: 'Financeiro',
    acao: 'login',
    timestamp: Timestamp.now(),
    origem: 'quiosque_v2',
    dispositivo_uid: uid,
    registrado_em: serverTimestamp(),
  }, extra || {});
}

// Registro de dispositivo válido (como o agente/quiosque v2 monta).
// codigo (A2-05) = 6 primeiros caracteres do uid em maiúsculas; sem `uid`, vale para 'dNovo1xx'.
// Os uids dos testes de registro são alfanuméricos (o código precisa ser [A-Z0-9]{6}).
function registroDispositivo(extra, uid) {
  return Object.assign({
    codigo: (uid || 'dNovo1xx').slice(0, 6).toUpperCase(),
    tipo: 'notebook', hostname: 'NB-NOVO', mac_address: '11:22:33:44:55:66', sistema: 'Windows 10 Pro',
    versao_quiosque: '2.0.0', versao_agente: '2.0.0', ultimo_contato: serverTimestamp(), criado_em: serverTimestamp(),
    ip_local: '192.168.0.10', usuario_windows: 'joao', disco_livre_gb: 120.5, disco_total_gb: 240,
    ram_livre_mb: 2048, ram_total_mb: 8192, uptime_horas: 3.5, bateria_pct: 80, diagnostico_ativo: false,
    diagnostico_processos: [], rustdesk_id: '123456789', remoto_bloqueado: false, localizacao_disponivel: true,
    status_aprovacao: 'pendente',
  }, extra || {});
}

// Payloads do Python legado (login_screen.py / main.py)
const equipPython = () => ({
  nome: 'NOVO: PC-PY', marca: 'AUTO-DETECT', mac_address: '99:99', nome_pc: 'PC-PY',
  status: 'Em Estoque', data_cadastro: Timestamp.now(),
});
const usoPython = () => ({
  status: 'Em Uso', usuario_atual: 'Fulano', setor_atual: 'Oficina',
  data_ultima_ativacao: Timestamp.now(), mac_address: 'DD:DD', nome: 'NOVO: PC-LIVRE',
});
const movPython = (extra) => Object.assign({
  equipamento_id: 'eq-livre', nome_pc: 'PC-LIVRE', mac_address: 'DD:DD', usuario_nome: 'Fulano',
  usuario_setor: 'Oficina', acao: 'login', timestamp: Timestamp.now(), origem: 'script_desktop',
}, extra || {});

// =====================================================================
before(async function () {
  this.timeout(30000);
  const hostPorta = (process.env.FIRESTORE_EMULATOR_HOST || '127.0.0.1:8080').split(':');
  testEnv = await initializeTestEnvironment({
    projectId: PROJECT_ID,
    firestore: {
      rules: fs.readFileSync(path.resolve(__dirname, '../../firestore.rules'), 'utf8'),
      host: hostPorta[0],
      port: Number(hostPorta[1]),
    },
  });
});

after(async () => {
  if (testEnv) await testEnv.cleanup();
});

beforeEach(async () => {
  await testEnv.clearFirestore();
  await semear();
});

// =====================================================================
describe('1. Conta anônima / outros provedores nunca viram painel', () => {
  it('anônimo não lê o próprio usuarios/{uid}', async () => {
    await assertFails(getDoc(doc(anonimo('anon-1'), 'usuarios', 'anon-1')));
  });

  it('anônimo não cria perfil (nem com isActive:false)', async () => {
    await assertFails(setDoc(doc(anonimo('anon-1'), 'usuarios', 'anon-1'), {
      uid: 'anon-1', role: 'user', isActive: false, canMove: false, canEditAssets: false,
    }));
  });

  it('anônimo com uid igual ao de um admin não é admin (não lê movimentações)', async () => {
    await assertFails(getDocs(collection(anonimo('u-admin'), 'movimentacoes')));
  });

  it('anônimo com claim email = e-mail do admin não lista usuarios', async () => {
    await assertFails(getDocs(collection(anonimo('anon-x', { email: ADMIN_EMAIL }), 'usuarios')));
  });

  it('token custom com e-mail do admin não é admin', async () => {
    await assertFails(getDocs(collection(custom('c-1', { email: ADMIN_EMAIL }), 'usuarios')));
  });

  it('anônimo não lê manutenções nem periféricos', async () => {
    const db = anonimo('anon-1');
    await assertFails(getDoc(doc(db, 'manutencoes', 'man-1')));
    await assertFails(getDoc(doc(db, 'perifericos', 'per-1')));
  });

  it('anônimo não lê a lista de equipamentos', async () => {
    await assertFails(getDocs(collection(anonimo('anon-1'), 'equipamentos')));
  });
});

// =====================================================================
describe('2. Sem auto-cadastro; perfis só pelo admin', () => {
  const perfilNovo = (extra) => Object.assign({
    uid: 'u-novo', email: 'u-novo@empresa.com.br', emailLower: 'u-novo@empresa.com.br', displayName: 'Novo',
    role: 'user', isActive: false, canMove: false, canEditAssets: false,
    createdAt: serverTimestamp(), updatedAt: serverTimestamp(), lastSignIn: serverTimestamp(),
  }, extra || {});

  it('auto-cadastro (mesmo inativo, como o auth.js antigo fazia) é negado', async () => {
    await assertFails(setDoc(doc(painel('u-novo'), 'usuarios', 'u-novo'), perfilNovo()));
  });

  it('auto-cadastro ativo, admin ou com permissões é negado', async () => {
    const ref = doc(painel('u-novo'), 'usuarios', 'u-novo');
    await assertFails(setDoc(ref, perfilNovo({ isActive: true })));
    await assertFails(setDoc(ref, perfilNovo({ role: 'admin' })));
    await assertFails(setDoc(ref, perfilNovo({ canMove: true, canEditAssets: true })));
  });

  it('[A4] auto-cadastro com e-mail não verificado é negado', async () => {
    const db = painelNaoVerificado('fake', 'diretor@bombasdieselbomdespacho.com.br');
    await assertFails(setDoc(doc(db, 'usuarios', 'fake'), perfilNovo({
      uid: 'fake', email: 'diretor@bombasdieselbomdespacho.com.br',
      emailLower: 'diretor@bombasdieselbomdespacho.com.br', displayName: 'Diretor',
    })));
  });

  it('[A10] auto-cadastro com createdAt não-timestamp (string grande) é negado', async () => {
    await assertFails(setDoc(doc(painel('u-novo10'), 'usuarios', 'u-novo10'),
      perfilNovo({ uid: 'u-novo10', createdAt: 'x'.repeat(500000) })));
  });

  it('nega criar perfil com id de outra pessoa', async () => {
    await assertFails(setDoc(doc(painel('u-novo'), 'usuarios', 'outro-uid'), perfilNovo({ uid: 'outro-uid' })));
  });

  it('conta de painel sem perfil nenhum não lê equipamentos', async () => {
    await assertFails(getDocs(collection(painel('sem-perfil'), 'equipamentos')));
  });

  it('conta de painel sem perfil lê o próprio usuarios/{uid} inexistente (auth.js decide a mensagem)', async () => {
    await assertSucceeds(getDoc(doc(painel('sem-perfil'), 'usuarios', 'sem-perfil')));
  });

  it('usuário desativado (mesmo com permissões) não cria equipamento', async () => {
    await assertFails(addDoc(collection(painel('u-inativo'), 'equipamentos'), { nome: 'X', status: 'Em Estoque' }));
  });

  it('[A2] perfil sem isActive (ex.: auto-cadastro das regras antigas) NÃO é ativo', async () => {
    await testEnv.withSecurityRulesDisabled(async (ctx) => {
      await setDoc(doc(ctx.firestore(), 'usuarios', 'u-intruso-antigo'), {
        uid: 'u-intruso-antigo', email: 'x@gmail.com', emailLower: 'x@gmail.com', role: 'user',
      });
    });
    await assertFails(getDocs(collection(painel('u-intruso-antigo', 'x@gmail.com'), 'movimentacoes')));
    // perfil antigo legítimo sem isActive também perde acesso até a TI gravar isActive:true
    await assertFails(getDocs(collection(painel('u-antigo'), 'movimentacoes')));
  });

  it('[A2] role admin sem isActive não é admin', async () => {
    await assertFails(getDocs(collection(painel('u-admin-sem-isactive'), 'usuarios')));
    await assertFails(updateDoc(doc(painel('u-admin-sem-isactive'), 'usuarios', 'u-ativo'), { canMove: true }));
  });

  it('admin pelo e-mail (verificado) cria o próprio perfil admin no 1º login', async () => {
    await assertSucceeds(setDoc(doc(painel('uid-chefe', ADMIN_EMAIL), 'usuarios', 'uid-chefe'), {
      uid: 'uid-chefe', email: ADMIN_EMAIL, emailLower: ADMIN_EMAIL, displayName: 't.i', role: 'admin',
      isActive: true, liberado_v2: true, canMove: true, canEditAssets: true,
      createdAt: serverTimestamp(), updatedAt: serverTimestamp(), lastSignIn: serverTimestamp(),
    }));
  });

  it('[A3] e-mail do admin NÃO verificado não é admin', async () => {
    const db = painelNaoVerificado('atacante', ADMIN_EMAIL);
    await assertFails(getDocs(collection(db, 'usuarios')));
    await assertFails(setDoc(doc(db, 'configuracoes', 'seguranca'), { modo_legado: true }));
    await assertFails(setDoc(doc(db, 'usuarios', 'atacante'), {
      uid: 'atacante', email: ADMIN_EMAIL, emailLower: ADMIN_EMAIL, role: 'admin',
      isActive: true, canMove: true, canEditAssets: true,
    }));
  });

  it('admin cadastra usuário pelo usuarios.js (isActive explícito, lastSignIn null)', async () => {
    await assertSucceeds(setDoc(doc(painel('u-admin'), 'usuarios', 'uid-qualquer'), {
      uid: 'uid-qualquer', email: 'x@empresa.com.br', emailLower: 'x@empresa.com.br', displayName: 'X',
      role: 'user', isActive: true, liberado_v2: true, canMove: true, canEditAssets: false,
      createdAt: serverTimestamp(), updatedAt: serverTimestamp(), lastSignIn: null,
    }));
  });

  it('[A10] admin: createdAt texto, role desconhecido ou isActive texto são negados', async () => {
    const ref = doc(painel('u-admin'), 'usuarios', 'uid-tipos');
    const base = { uid: 'uid-tipos', email: 'y@empresa.com.br', emailLower: 'y@empresa.com.br', displayName: 'Y',
      role: 'user', isActive: true, canMove: false, canEditAssets: false };
    await assertFails(setDoc(ref, Object.assign({}, base, { createdAt: 'ontem' })));
    await assertFails(setDoc(ref, Object.assign({}, base, { role: 'root' })));
    await assertFails(setDoc(ref, Object.assign({}, base, { isActive: 'true' })));
  });
});

// =====================================================================
describe('3. Escalada de privilégio em usuarios', () => {
  it('desativado não se reativa', async () => {
    await assertFails(updateDoc(doc(painel('u-inativo'), 'usuarios', 'u-inativo'), { isActive: true }));
  });

  it('usuário não vira admin sozinho', async () => {
    await assertFails(updateDoc(doc(painel('u-ativo'), 'usuarios', 'u-ativo'), { role: 'admin' }));
  });

  it('usuário não liga o próprio canMove', async () => {
    await assertFails(updateDoc(doc(painel('u-ativo'), 'usuarios', 'u-ativo'), { canMove: true }));
  });

  it('usuário não liga o próprio canEditAssets (via setDoc merge)', async () => {
    await assertFails(setDoc(doc(painel('u-ativo'), 'usuarios', 'u-ativo'), { canEditAssets: true }, { merge: true }));
  });

  it('usuário atualiza dados de login (merge do auth.js: uid, displayName, lastSignIn, updatedAt)', async () => {
    await assertSucceeds(setDoc(doc(painel('u-ativo'), 'usuarios', 'u-ativo'), {
      uid: 'u-ativo', displayName: 'Ativo', lastSignIn: serverTimestamp(), updatedAt: serverTimestamp(),
    }, { merge: true }));
  });

  it('usuário não troca o próprio e-mail para o de outra pessoa', async () => {
    await assertFails(updateDoc(doc(painel('u-ativo'), 'usuarios', 'u-ativo'), {
      emailLower: ADMIN_EMAIL, email: ADMIN_EMAIL,
    }));
  });

  it('usuário não altera email/emailLower do próprio perfil (nem para o próprio e-mail novo)', async () => {
    await assertFails(updateDoc(doc(painel('u-ativo', 'outro@empresa.com.br'), 'usuarios', 'u-ativo'), {
      email: 'outro@empresa.com.br', emailLower: 'outro@empresa.com.br',
    }));
  });

  it('usuário não troca o campo uid para outro valor', async () => {
    await assertFails(updateDoc(doc(painel('u-ativo'), 'usuarios', 'u-ativo'), { uid: 'u-admin' }));
  });

  it('[A10] lastSignIn/updatedAt não-timestamp são negados; null é aceito', async () => {
    const ref = doc(painel('u-ativo'), 'usuarios', 'u-ativo');
    await assertFails(updateDoc(ref, { lastSignIn: 'x'.repeat(500000) }));
    await assertFails(updateDoc(ref, { updatedAt: 12345 }));
    await assertSucceeds(updateDoc(ref, { lastSignIn: null }));
  });

  it('usuário não altera perfil de outra pessoa', async () => {
    await assertFails(updateDoc(doc(painel('u-ativo'), 'usuarios', 'u-mover'), { displayName: 'hackeado' }));
  });

  it('usuário lê o próprio perfil', async () => {
    await assertSucceeds(getDoc(doc(painel('u-ativo'), 'usuarios', 'u-ativo')));
  });

  it('usuário lê o próprio perfil mesmo inativo (auth.js precisa ler para deslogar)', async () => {
    await assertSucceeds(getDoc(doc(painel('u-inativo'), 'usuarios', 'u-inativo')));
  });

  it('usuário comum não lê perfil de outra pessoa', async () => {
    await assertFails(getDoc(doc(painel('u-ativo'), 'usuarios', 'u-admin')));
  });

  it('usuário comum não lista todos os usuários', async () => {
    await assertFails(getDocs(collection(painel('u-ativo'), 'usuarios')));
  });

  it('consulta por emailLower == próprio e-mail agora é negada (caminho por e-mail removido)', async () => {
    const db = painel('u-novo-real', 'novo@empresa.com.br');
    await assertFails(getDocs(query(collection(db, 'usuarios'), where('emailLower', '==', 'novo@empresa.com.br'))));
  });

  it('consulta por e-mail de outra pessoa é negada', async () => {
    const db = painel('u-ativo');
    await assertFails(getDocs(query(collection(db, 'usuarios'), where('emailLower', '==', 'u-admin@empresa.com.br'))));
  });

  it('dono do e-mail não lê nem reescreve o doc pré-cadastrado com outro id', async () => {
    const db = painel('u-novo-real', 'novo@empresa.com.br');
    await assertFails(getDoc(doc(db, 'usuarios', 'pre-cadastro')));
    await assertFails(setDoc(doc(db, 'usuarios', 'pre-cadastro'), {
      uid: 'u-novo-real', lastSignIn: serverTimestamp(), updatedAt: serverTimestamp(),
    }, { merge: true }));
    await assertFails(updateDoc(doc(db, 'usuarios', 'pre-cadastro'), { canEditAssets: true }));
  });

  it('[A4] e-mail não verificado não lê nem reescreve o pré-cadastro achado por e-mail', async () => {
    const db = painelNaoVerificado('intruso', 'novo@empresa.com.br');
    await assertFails(getDoc(doc(db, 'usuarios', 'pre-cadastro')));
    await assertFails(setDoc(doc(db, 'usuarios', 'pre-cadastro'), { uid: 'intruso' }, { merge: true }));
  });

  it('admin lista usuários (usuarios.js sem orderBy; orderBy também funciona)', async () => {
    await assertSucceeds(getDocs(collection(painel('u-admin'), 'usuarios')));
    await assertSucceeds(getDocs(query(collection(painel('u-admin'), 'usuarios'), orderBy('displayName'))));
  });

  it('admin altera role com valor válido; valor desconhecido é negado', async () => {
    await assertSucceeds(updateDoc(doc(painel('u-admin'), 'usuarios', 'u-ativo'), { role: 'admin', updatedAt: serverTimestamp() }));
    await assertFails(updateDoc(doc(painel('u-admin'), 'usuarios', 'u-mover'), { role: 'root' }));
  });

  it('admin altera isActive de outro usuário', async () => {
    await assertSucceeds(updateDoc(doc(painel('u-admin'), 'usuarios', 'u-inativo'), {
      isActive: true, updatedAt: serverTimestamp(),
    }));
  });

  it('admin pelo e-mail (sem perfil) altera permissões', async () => {
    await assertSucceeds(updateDoc(doc(painel('uid-chefe', ADMIN_EMAIL), 'usuarios', 'u-ativo'), { canMove: true }));
  });

  it('admin desativado perde o poder de admin', async () => {
    await assertFails(updateDoc(doc(painel('u-admin-inativo'), 'usuarios', 'u-ativo'), { canMove: true }));
  });

  it('só admin apaga usuário', async () => {
    await assertFails(deleteDoc(doc(painel('u-editor'), 'usuarios', 'u-ativo')));
    await assertSucceeds(deleteDoc(doc(painel('u-admin'), 'usuarios', 'u-ativo')));
  });
});

// =====================================================================
describe('4. dispositivos/{uid} — registro e telemetria', () => {
  it('dispositivo novo se registra como pendente', async () => {
    await assertSucceeds(setDoc(doc(anonimo('dNovo1xx'), 'dispositivos', 'dNovo1xx'), registroDispositivo()));
  });

  it('registro já aprovado é negado', async () => {
    await assertFails(setDoc(doc(anonimo('dNovo1xx'), 'dispositivos', 'dNovo1xx'),
      registroDispositivo({ status_aprovacao: 'aprovado' })));
  });

  it('registro sem status_aprovacao é negado', async () => {
    const r = registroDispositivo(); delete r.status_aprovacao;
    await assertFails(setDoc(doc(anonimo('dNovo1xx'), 'dispositivos', 'dNovo1xx'), r));
  });

  it('registro com campo da TI (equipamento_id) é negado', async () => {
    await assertFails(setDoc(doc(anonimo('dNovo1xx'), 'dispositivos', 'dNovo1xx'),
      registroDispositivo({ equipamento_id: 'eq-1' })));
  });

  it('registro com aprovado_por/observacoes é negado', async () => {
    await assertFails(setDoc(doc(anonimo('dNovo1xx'), 'dispositivos', 'dNovo1xx'),
      registroDispositivo({ aprovado_por: 'eu', observacoes: 'oi' })));
  });

  it('registro com id diferente do uid é negado', async () => {
    await assertFails(setDoc(doc(anonimo('dNovo1xx'), 'dispositivos', 'd-outro'), registroDispositivo()));
  });

  it('registro com campo desconhecido é negado', async () => {
    await assertFails(setDoc(doc(anonimo('dNovo1xx'), 'dispositivos', 'dNovo1xx'), registroDispositivo({ admin: true })));
  });

  it('hostname acima de 80 caracteres é negado', async () => {
    await assertFails(setDoc(doc(anonimo('dNovo1xx'), 'dispositivos', 'dNovo1xx'),
      registroDispositivo({ hostname: 'H'.repeat(81) })));
  });

  it('tipo inválido é negado', async () => {
    await assertFails(setDoc(doc(anonimo('dNovo1xx'), 'dispositivos', 'dNovo1xx'), registroDispositivo({ tipo: 'servidor' })));
  });

  it('número como texto (disco_livre_gb: "100") é negado', async () => {
    await assertFails(setDoc(doc(anonimo('dNovo1xx'), 'dispositivos', 'dNovo1xx'),
      registroDispositivo({ disco_livre_gb: '100' })));
  });

  it('bateria fora da faixa é negada; -1 (sem bateria) é aceito', async () => {
    await assertFails(setDoc(doc(anonimo('dNovo1xx'), 'dispositivos', 'dNovo1xx'), registroDispositivo({ bateria_pct: 150 })));
    await assertSucceeds(setDoc(doc(anonimo('dNovo2xx'), 'dispositivos', 'dNovo2xx'), registroDispositivo({ bateria_pct: -1 }, 'dNovo2xx')));
  });

  it('diagnostico_processos: 10 itens ok, 11 negado, item > 60 negado, item não-texto negado', async () => {
    const dez = Array.from({ length: 10 }, (_, i) => `proc${i}`);
    await assertSucceeds(setDoc(doc(anonimo('dProcA1'), 'dispositivos', 'dProcA1'), registroDispositivo({ diagnostico_processos: dez }, 'dProcA1')));
    await assertFails(setDoc(doc(anonimo('dProcB1'), 'dispositivos', 'dProcB1'),
      registroDispositivo({ diagnostico_processos: dez.concat(['onze']) }, 'dProcB1')));
    await assertFails(setDoc(doc(anonimo('dProcC1'), 'dispositivos', 'dProcC1'),
      registroDispositivo({ diagnostico_processos: ['ok', 'x'.repeat(61)] }, 'dProcC1')));
    await assertFails(setDoc(doc(anonimo('dProcD1'), 'dispositivos', 'dProcD1'),
      registroDispositivo({ diagnostico_processos: ['ok', 42] }, 'dProcD1')));
  });

  it('conta de painel não registra dispositivo', async () => {
    await assertFails(setDoc(doc(painel('u-editor'), 'dispositivos', 'u-editor'), registroDispositivo()));
  });

  it('registro com criado_em ou ultimo_contato do relógio do cliente é negado', async () => {
    await assertFails(setDoc(doc(anonimo('dNovo1xx'), 'dispositivos', 'dNovo1xx'),
      registroDispositivo({ criado_em: Timestamp.now() })));
    await assertFails(setDoc(doc(anonimo('dNovo1xx'), 'dispositivos', 'dNovo1xx'),
      registroDispositivo({ ultimo_contato: Timestamp.now() })));
    const semCriado = registroDispositivo(); delete semCriado.criado_em;
    await assertFails(setDoc(doc(anonimo('dNovo1xx'), 'dispositivos', 'dNovo1xx'), semCriado));
  });

  it('heartbeat do próprio dispositivo (pendente, sem ultimo_contato anterior) é aceito', async () => {
    await assertSucceeds(updateDoc(doc(anonimo('d-pendente'), 'dispositivos', 'd-pendente'), {
      ultimo_contato: serverTimestamp(), disco_livre_gb: 50, ram_livre_mb: 1000, uptime_horas: 12,
      diagnostico_ativo: true, diagnostico_processos: ['anydesk'], remoto_bloqueado: true,
    }));
  });

  it('heartbeat com o anterior há mais de 60 s é aceito (aprovado, 10 min atrás)', async () => {
    await assertSucceeds(updateDoc(doc(anonimo('d-aprovado'), 'dispositivos', 'd-aprovado'), {
      ultimo_contato: serverTimestamp(), ram_livre_mb: 900,
    }));
  });

  it('[60 s] segundo heartbeat logo em seguida é negado', async () => {
    const ref = doc(anonimo('d-pendente'), 'dispositivos', 'd-pendente');
    await assertSucceeds(updateDoc(ref, { ultimo_contato: serverTimestamp(), ram_livre_mb: 1 }));
    await assertFails(updateDoc(ref, { ultimo_contato: serverTimestamp(), ram_livre_mb: 2 }));
  });

  it('[60 s] heartbeat com ultimo_contato < 60 s atrás é negado', async () => {
    await assertFails(updateDoc(doc(anonimo('d-recente'), 'dispositivos', 'd-recente'), {
      ultimo_contato: serverTimestamp(), ram_livre_mb: 5,
    }));
  });

  it('[60 s] update sem ultimo_contato ou com horário do cliente é negado', async () => {
    const ref = doc(anonimo('d-aprovado'), 'dispositivos', 'd-aprovado');
    await assertFails(updateDoc(ref, { ram_livre_mb: 5 }));
    await assertFails(updateDoc(ref, { ultimo_contato: Timestamp.now(), ram_livre_mb: 5 }));
    await assertFails(updateDoc(ref, { ultimo_contato: futuro(60), ram_livre_mb: 5 }));
  });

  it('dispositivo não se auto-aprova', async () => {
    await assertFails(updateDoc(doc(anonimo('d-pendente'), 'dispositivos', 'd-pendente'), { status_aprovacao: 'aprovado' }));
  });

  it('dispositivo não grava equipamento_id', async () => {
    await assertFails(updateDoc(doc(anonimo('d-aprovado'), 'dispositivos', 'd-aprovado'), { equipamento_id: 'eq-2' }));
  });

  it('dispositivo não grava aprovado_por / aprovado_em / observacoes', async () => {
    const ref = doc(anonimo('d-pendente'), 'dispositivos', 'd-pendente');
    await assertFails(updateDoc(ref, { aprovado_por: 'TI' }));
    await assertFails(updateDoc(ref, { aprovado_em: serverTimestamp() }));
    await assertFails(updateDoc(ref, { observacoes: 'ok' }));
  });

  it('dispositivo não altera criado_em depois do create', async () => {
    await assertFails(updateDoc(doc(anonimo('d-pendente'), 'dispositivos', 'd-pendente'), { criado_em: serverTimestamp() }));
  });

  it('dispositivo revogado não volta a pendente/aprovado', async () => {
    await assertFails(updateDoc(doc(anonimo('d-revogado'), 'dispositivos', 'd-revogado'), { status_aprovacao: 'pendente' }));
  });

  it('dispositivo não altera o documento de outro dispositivo', async () => {
    await assertFails(updateDoc(doc(anonimo('d-aprovado'), 'dispositivos', 'd-aprovado2'), { hostname: 'X' }));
  });

  it('dispositivo lê o próprio documento e não o de outro', async () => {
    await assertSucceeds(getDoc(doc(anonimo('d-aprovado'), 'dispositivos', 'd-aprovado')));
    await assertFails(getDoc(doc(anonimo('d-aprovado'), 'dispositivos', 'd-aprovado2')));
  });

  it('dispositivo não lista dispositivos', async () => {
    await assertFails(getDocs(collection(anonimo('d-aprovado'), 'dispositivos')));
  });

  it('[I2] lista/get de dispositivos: canMove, canEditAssets e admin sim; só ativo, inativo e antigo não', async () => {
    await assertSucceeds(getDocs(collection(painel('u-mover'), 'dispositivos')));
    await assertSucceeds(getDocs(collection(painel('u-editor'), 'dispositivos')));
    await assertSucceeds(getDocs(collection(painel('u-admin'), 'dispositivos')));
    await assertSucceeds(getDoc(doc(painel('u-mover'), 'dispositivos', 'd-aprovado')));
    await assertFails(getDocs(collection(painel('u-ativo'), 'dispositivos')));
    await assertFails(getDoc(doc(painel('u-ativo'), 'dispositivos', 'd-aprovado')));
    await assertFails(getDocs(collection(painel('u-inativo'), 'dispositivos')));
    await assertFails(getDocs(collection(painel('u-antigo'), 'dispositivos')));
  });

  it('consultas do dispositivos.js: pendentes (limit 50), aprovados/revogados e limpeza por criado_em', async () => {
    const db = painel('u-editor');
    await assertSucceeds(getDocs(query(collection(db, 'dispositivos'), where('status_aprovacao', '==', 'pendente'), limit(50))));
    await assertSucceeds(getDocs(query(collection(db, 'dispositivos'), where('status_aprovacao', 'in', ['aprovado', 'revogado']))));
    await assertSucceeds(getDocs(query(collection(painel('u-admin'), 'dispositivos'),
      where('criado_em', '<', passado(7 * 24 * 60)), orderBy('criado_em'), limit(450))));
  });

  it('TI (canEditAssets) aprova em batch: dispositivo + equipamento.device_uid', async () => {
    const db = painel('u-editor');
    const b = writeBatch(db);
    b.update(doc(db, 'dispositivos', 'd-pendente'), {
      status_aprovacao: 'aprovado', equipamento_id: 'eq-livre', aprovado_por: 'u-editor', aprovado_em: serverTimestamp(),
    });
    b.update(doc(db, 'equipamentos', 'eq-livre'), {
      device_uid: 'd-pendente', mac_address: 'DD:DD', nome_pc: 'PC-PEND',
    });
    await assertSucceeds(b.commit());
  });

  it('aprovar sem equipamento_id é negado', async () => {
    await assertFails(updateDoc(doc(painel('u-editor'), 'dispositivos', 'd-pendente'), { status_aprovacao: 'aprovado' }));
  });

  it('status_aprovacao inválido é negado', async () => {
    await assertFails(updateDoc(doc(painel('u-editor'), 'dispositivos', 'd-pendente'), { status_aprovacao: 'super' }));
  });

  it('usuário só com canMove não aprova', async () => {
    await assertFails(updateDoc(doc(painel('u-mover'), 'dispositivos', 'd-pendente'), {
      status_aprovacao: 'aprovado', equipamento_id: 'eq-livre',
    }));
  });

  it('TI não forja telemetria do dispositivo (hostname)', async () => {
    await assertFails(updateDoc(doc(painel('u-editor'), 'dispositivos', 'd-aprovado'), { hostname: 'FALSO' }));
  });

  it('TI revoga em batch (status revogado + deleteField(device_uid))', async () => {
    const db = painel('u-editor');
    const b = writeBatch(db);
    b.update(doc(db, 'dispositivos', 'd-aprovado'), { status_aprovacao: 'revogado' });
    b.update(doc(db, 'equipamentos', 'eq-1'), { device_uid: deleteField() });
    await assertSucceeds(b.commit());
  });

  it('só admin apaga dispositivo', async () => {
    await assertFails(deleteDoc(doc(painel('u-editor'), 'dispositivos', 'd-revogado')));
    await assertFails(deleteDoc(doc(anonimo('d-revogado'), 'dispositivos', 'd-revogado')));
    await assertSucceeds(deleteDoc(doc(painel('u-admin'), 'dispositivos', 'd-revogado')));
  });
});

// =====================================================================
describe('5. Localizações (LGPD)', () => {
  const ponto = (extra) => Object.assign({
    lat: -19.7356, lon: -45.2522, precisao_m: 25.5, fonte: 'windows', quando: Timestamp.now(),
  }, extra || {});
  const loc = (db, uid, id) => doc(db, `dispositivos/${uid}/localizacoes`, id);

  it('dispositivo aprovado grava ponto de histórico', async () => {
    await assertSucceeds(setDoc(loc(anonimo('d-aprovado'), 'd-aprovado', 'h2'), ponto()));
  });

  it('dispositivo aprovado sobrescreve "atual"', async () => {
    await assertSucceeds(setDoc(loc(anonimo('d-aprovado'), 'd-aprovado', 'atual'), ponto({ fonte: 'gps' })));
  });

  it('dispositivo pendente não grava localização', async () => {
    await assertFails(setDoc(loc(anonimo('d-pendente'), 'd-pendente', 'atual'), ponto()));
  });

  it('dispositivo revogado não grava localização', async () => {
    await assertFails(setDoc(loc(anonimo('d-revogado'), 'd-revogado', 'h9'), ponto()));
  });

  it('histórico não pode ser alterado pelo dispositivo', async () => {
    await assertFails(setDoc(loc(anonimo('d-aprovado'), 'd-aprovado', 'h1'), ponto({ lat: 0 })));
  });

  it('histórico e "atual" não podem ser apagados pelo dispositivo', async () => {
    await assertFails(deleteDoc(loc(anonimo('d-aprovado'), 'd-aprovado', 'h1')));
    await assertFails(deleteDoc(loc(anonimo('d-aprovado'), 'd-aprovado', 'atual')));
  });

  it('campo extra, faltando campo, lat/lon/precisão inválidas e fonte inválida são negados', async () => {
    const db = anonimo('d-aprovado');
    await assertFails(setDoc(loc(db, 'd-aprovado', 'x1'), ponto({ endereco: 'Rua X' })));
    const semFonte = ponto(); delete semFonte.fonte;
    await assertFails(setDoc(loc(db, 'd-aprovado', 'x2'), semFonte));
    await assertFails(setDoc(loc(db, 'd-aprovado', 'x3'), ponto({ lat: 91 })));
    await assertFails(setDoc(loc(db, 'd-aprovado', 'x4'), ponto({ lon: -181 })));
    await assertFails(setDoc(loc(db, 'd-aprovado', 'x5'), ponto({ precisao_m: -1 })));
    await assertFails(setDoc(loc(db, 'd-aprovado', 'x6'), ponto({ fonte: 'ip' })));
    await assertFails(setDoc(loc(db, 'd-aprovado', 'x7'), ponto({ quando: futuro(60) })));
  });

  it('id de histórico fora do padrão é negado', async () => {
    await assertFails(setDoc(loc(anonimo('d-aprovado'), 'd-aprovado', 'id com espaço'), ponto()));
  });

  it('dispositivo não grava localização de outro dispositivo', async () => {
    await assertFails(setDoc(loc(anonimo('d-aprovado'), 'd-aprovado2', 'atual'), ponto()));
  });

  it('dispositivo não lê a própria localização', async () => {
    await assertFails(getDoc(loc(anonimo('d-aprovado'), 'd-aprovado', 'atual')));
  });

  it('usuário comum ativo não lê localização', async () => {
    await assertFails(getDoc(loc(painel('u-ativo'), 'd-aprovado', 'atual')));
    await assertFails(getDocs(collection(painel('u-ativo'), 'dispositivos/d-aprovado/localizacoes')));
  });

  it('usuário com canMove (sem canEditAssets) não lê localização', async () => {
    await assertFails(getDoc(loc(painel('u-mover'), 'd-aprovado', 'atual')));
  });

  it('usuário desativado com canEditAssets não lê localização', async () => {
    await assertFails(getDoc(loc(painel('u-inativo'), 'd-aprovado', 'atual')));
  });

  it('canEditAssets lê atual e histórico (últimos 50)', async () => {
    const db = painel('u-editor');
    await assertSucceeds(getDoc(loc(db, 'd-aprovado', 'atual')));
    await assertSucceeds(getDocs(query(collection(db, 'dispositivos/d-aprovado/localizacoes'),
      orderBy('quando', 'desc'), limit(50))));
  });

  it('admin lê e pode apagar ponto (pedido LGPD)', async () => {
    const db = painel('u-admin');
    await assertSucceeds(getDoc(loc(db, 'd-aprovado', 'h1')));
    await assertSucceeds(deleteDoc(loc(db, 'd-aprovado', 'h1')));
  });

  it('sem login não lê localização nem com modo legado', async () => {
    await testEnv.withSecurityRulesDisabled((c) => setDoc(doc(c.firestore(), 'configuracoes', 'seguranca'), { modo_legado: true }));
    await assertFails(getDoc(loc(semLogin(), 'd-aprovado', 'atual')));
  });
});

// =====================================================================
describe('6. Equipamentos', () => {
  it('dispositivo lê o equipamento vinculado (monitor de 120 s)', async () => {
    await assertSucceeds(getDoc(doc(anonimo('d-aprovado'), 'equipamentos', 'eq-1')));
  });

  it('dispositivo não lê equipamento de outro', async () => {
    await assertFails(getDoc(doc(anonimo('d-aprovado'), 'equipamentos', 'eq-2')));
  });

  it('dispositivo pendente não lê equipamento nenhum', async () => {
    await assertFails(getDoc(doc(anonimo('d-pendente'), 'equipamentos', 'eq-livre')));
  });

  it('dispositivo não faz consulta por MAC (modo antigo)', async () => {
    await assertFails(getDocs(query(collection(anonimo('d-aprovado'), 'equipamentos'), where('mac_address', '==', 'BB:BB'))));
  });

  it('dispositivo atualiza campos de uso do próprio equipamento (login)', async () => {
    await assertSucceeds(updateDoc(doc(anonimo('d-aprovado'), 'equipamentos', 'eq-1'), {
      status: 'Em Uso', usuario_atual: 'João', setor_atual: 'Financeiro',
      data_ultima_ativacao: serverTimestamp(), mac_address: 'AA:AA', data_atualizacao: serverTimestamp(),
    }));
  });

  it('dispositivo NUNCA altera nome', async () => {
    await assertFails(updateDoc(doc(anonimo('d-aprovado'), 'equipamentos', 'eq-1'), {
      status: 'Em Uso', nome: 'NOVO: PC-01',
    }));
  });

  it('dispositivo não grava device_uid (nem no próprio)', async () => {
    await assertFails(updateDoc(doc(anonimo('d-aprovado'), 'equipamentos', 'eq-1'), { device_uid: 'd-aprovado2' }));
  });

  it('dispositivo não grava campos da TI (marca, observacoes)', async () => {
    await assertFails(updateDoc(doc(anonimo('d-aprovado'), 'equipamentos', 'eq-1'), { observacoes: 'x' }));
    await assertFails(updateDoc(doc(anonimo('d-aprovado'), 'equipamentos', 'eq-1'), { marca: 'x' }));
  });

  it('dispositivo não usa status fora de Em Uso/Em Estoque', async () => {
    await assertFails(updateDoc(doc(anonimo('d-aprovado'), 'equipamentos', 'eq-1'), { status: 'Em Manutenção' }));
  });

  it('dispositivo não altera equipamento de outro', async () => {
    await assertFails(updateDoc(doc(anonimo('d-aprovado'), 'equipamentos', 'eq-2'), { status: 'Em Estoque' }));
  });

  it('[A5] dispositivo aprovado não altera equipamento que não é o seu equipamento_id (device_uid esquecido)', async () => {
    await testEnv.withSecurityRulesDisabled(async (ctx) => {
      await setDoc(doc(ctx.firestore(), 'equipamentos', 'eq-velho'), {
        nome: 'Antigo vínculo', status: 'Em Uso', usuario_atual: 'Maria', device_uid: 'd-aprovado',
      }); // d-aprovado agora está vinculado a eq-1
    });
    await assertFails(updateDoc(doc(anonimo('d-aprovado'), 'equipamentos', 'eq-velho'), {
      status: 'Em Estoque', usuario_atual: '', data_atualizacao: serverTimestamp(),
    }));
    // o vínculo atual (eq-1) continua funcionando
    await assertSucceeds(updateDoc(doc(anonimo('d-aprovado'), 'equipamentos', 'eq-1'), {
      status: 'Em Estoque', usuario_atual: '', data_atualizacao: serverTimestamp(),
    }));
  });

  it('dispositivo revogado com device_uid esquecido não altera o equipamento', async () => {
    await assertFails(updateDoc(doc(anonimo('d-revogado'), 'equipamentos', 'eq-3'), { status: 'Em Uso' }));
  });

  it('dispositivo não cria equipamento', async () => {
    await assertFails(addDoc(collection(anonimo('d-pendente'), 'equipamentos'), equipPython()));
  });

  it('dispositivo não apaga equipamento', async () => {
    await assertFails(deleteDoc(doc(anonimo('d-aprovado'), 'equipamentos', 'eq-1')));
  });

  it('commit atômico do quiosque: update do equipamento + movimentação login', async () => {
    const db = anonimo('d-aprovado');
    const b = writeBatch(db);
    b.update(doc(db, 'equipamentos', 'eq-1'), {
      status: 'Em Uso', usuario_atual: 'João', setor_atual: 'Financeiro',
      data_ultima_ativacao: serverTimestamp(), data_atualizacao: serverTimestamp(),
    });
    b.set(doc(db, 'movimentacoes', 'a1b2c3d4e5f60718293a4b5c6d7e8f90'), movDispositivo('d-aprovado', 'eq-1'));
    await assertSucceeds(b.commit());
  });

  it('painel ativo lê/lista equipamentos (dashboard); perfil antigo sem isActive não', async () => {
    await assertSucceeds(getDocs(collection(painel('u-ativo'), 'equipamentos')));
    await assertSucceeds(getDocs(query(collection(painel('u-mover'), 'equipamentos'), orderBy('nome'))));
    await assertFails(getDocs(query(collection(painel('u-antigo'), 'equipamentos'), orderBy('nome'))));
  });

  it('editor: cadastrar, editar e excluir como equipamentos.js', async () => {
    const db = painel('u-editor');
    const ref = await assertSucceeds(addDoc(collection(db, 'equipamentos'), {
      nome: 'Notebook Dell', marca: 'Dell', status: 'Em Estoque', setor_atual: '', usuario_atual: '',
      mac_address: 'FF:FF', nome_pc: 'NB-DELL', observacoes: '',
      manutencao_preventiva: { intervalo_dias: 180, ultima_manutencao: null, proxima_manutencao: null },
      data_cadastro: serverTimestamp(), data_ultima_ativacao: null, matricula_atual: null,
    }));
    await assertSucceeds(updateDoc(ref, { nome: 'Notebook Dell 2', data_atualizacao: serverTimestamp() }));
    await assertSucceeds(deleteDoc(ref));
  });

  it('editor: manutencoes.js muda status para Em Manutenção', async () => {
    await assertSucceeds(updateDoc(doc(painel('u-editor'), 'equipamentos', 'eq-livre'), {
      status: 'Em Manutenção', data_atualizacao: serverTimestamp(),
      'manutencao_preventiva.ultima_manutencao': '2026-11-16',
    }));
  });

  it('canMove: finalizar uso e login manual (equipamentos.js)', async () => {
    const db = painel('u-mover');
    await assertSucceeds(updateDoc(doc(db, 'equipamentos', 'eq-2'), {
      status: 'Em Estoque', usuario_atual: '', setor_atual: '', data_atualizacao: serverTimestamp(),
    }));
    await assertSucceeds(updateDoc(doc(db, 'equipamentos', 'eq-2'), {
      status: 'Em Uso', usuario_atual: 'Ana', setor_atual: 'ADM',
      data_ultima_ativacao: serverTimestamp(), data_atualizacao: serverTimestamp(),
    }));
  });

  it('canMove não altera nome nem device_uid', async () => {
    await assertFails(updateDoc(doc(painel('u-mover'), 'equipamentos', 'eq-2'), { nome: 'X' }));
    await assertFails(updateDoc(doc(painel('u-mover'), 'equipamentos', 'eq-livre'), { device_uid: 'd-pendente' }));
  });

  it('usuário ativo sem permissão não altera status', async () => {
    await assertFails(updateDoc(doc(painel('u-ativo'), 'equipamentos', 'eq-2'), { status: 'Em Estoque' }));
  });

  it('canMove não exclui equipamento', async () => {
    await assertFails(deleteDoc(doc(painel('u-mover'), 'equipamentos', 'eq-livre')));
  });

  it('editor: mesclar equipamentos em batch (equipamentos.js)', async () => {
    const db = painel('u-editor');
    const b = writeBatch(db);
    b.update(doc(db, 'movimentacoes', 'mov-1'), { equipamento_id: 'eq-livre', observacoes: 'antiga (Migrado via mesclagem de PC-DUP)' });
    b.update(doc(db, 'manutencoes', 'man-1'), { equipamento_id: 'eq-livre' });
    b.update(doc(db, 'perifericos', 'per-1'), { equipamento_id: 'eq-livre' });
    b.update(doc(db, 'equipamentos', 'eq-livre'), { observacoes: '[Mesclado]', data_atualizacao: serverTimestamp() });
    b.delete(doc(db, 'equipamentos', 'eq-dup'));
    await assertSucceeds(b.commit());
  });
});

// =====================================================================
describe('7. Movimentações', () => {
  const movRef = (db, id) => doc(db, 'movimentacoes', id || 'f0e1d2c3b4a5968778695a4b3c2d1e0f');

  it('dispositivo aprovado registra login', async () => {
    await assertSucceeds(setDoc(movRef(anonimo('d-aprovado')), movDispositivo('d-aprovado', 'eq-1')));
  });

  it('todas as ações da lista são aceitas', async () => {
    const acoes = ['login', 'logoff', 'login_offline', 'bypass', 'auto_logoff'];
    for (let i = 0; i < acoes.length; i++) {
      await assertSucceeds(setDoc(movRef(anonimo('d-aprovado'), `acao${i}`),
        movDispositivo('d-aprovado', 'eq-1', { acao: acoes[i] })));
    }
  });

  it('item antigo da fila offline (timestamp de 2 dias atrás) é aceito', async () => {
    await assertSucceeds(setDoc(movRef(anonimo('d-aprovado')),
      movDispositivo('d-aprovado', 'eq-1', { acao: 'login_offline', timestamp: passado(2 * 24 * 60) })));
  });

  it('logoff automático do usuário anterior (origem auto_logoff_on_login)', async () => {
    await assertSucceeds(setDoc(movRef(anonimo('d-aprovado2')),
      movDispositivo('d-aprovado2', 'eq-2', { acao: 'logoff', origem: 'auto_logoff_on_login', usuario_nome: 'Maria' })));
  });

  it('[I3] origem do agente (agente_v2) é aceita', async () => {
    await assertSucceeds(setDoc(movRef(anonimo('d-aprovado'), 'origemAgente1'),
      movDispositivo('d-aprovado', 'eq-1', { acao: 'auto_logoff', origem: 'agente_v2' })));
  });

  it('[I3] origem fora da lista (painel_web, script_desktop, vazia ou ausente) é negada', async () => {
    const db = anonimo('d-aprovado');
    await assertFails(setDoc(movRef(db, 'origem1'), movDispositivo('d-aprovado', 'eq-1', { origem: 'painel_web' })));
    await assertFails(setDoc(movRef(db, 'origem2'), movDispositivo('d-aprovado', 'eq-1', { origem: 'script_desktop' })));
    await assertFails(setDoc(movRef(db, 'origem3'), movDispositivo('d-aprovado', 'eq-1', { origem: '' })));
    const semOrigem = movDispositivo('d-aprovado', 'eq-1'); delete semOrigem.origem;
    await assertFails(setDoc(movRef(db, 'origem4'), semOrigem));
  });

  it('equipamento_id de outro equipamento é negado', async () => {
    await assertFails(setDoc(movRef(anonimo('d-aprovado')), movDispositivo('d-aprovado', 'eq-2')));
  });

  it('equipamento_id vazio é negado', async () => {
    await assertFails(setDoc(movRef(anonimo('d-aprovado')), movDispositivo('d-aprovado', '')));
  });

  it('dispositivo_uid falso é negado', async () => {
    await assertFails(setDoc(movRef(anonimo('d-aprovado')), movDispositivo('d-aprovado2', 'eq-1')));
  });

  it('ação fora da lista é negada', async () => {
    await assertFails(setDoc(movRef(anonimo('d-aprovado')), movDispositivo('d-aprovado', 'eq-1', { acao: 'ativacao' })));
  });

  it('timestamp mais de 5 min no futuro é negado', async () => {
    await assertFails(setDoc(movRef(anonimo('d-aprovado')), movDispositivo('d-aprovado', 'eq-1', { timestamp: futuro(10) })));
  });

  it('timestamp até 5 min no futuro (relógio adiantado) é aceito', async () => {
    await assertSucceeds(setDoc(movRef(anonimo('d-aprovado')), movDispositivo('d-aprovado', 'eq-1', { timestamp: futuro(3) })));
  });

  it('registrado_em falso (horário do cliente) é negado', async () => {
    await assertFails(setDoc(movRef(anonimo('d-aprovado')),
      movDispositivo('d-aprovado', 'eq-1', { registrado_em: Timestamp.now() })));
  });

  it('sem registrado_em é negado', async () => {
    const m = movDispositivo('d-aprovado', 'eq-1'); delete m.registrado_em;
    await assertFails(setDoc(movRef(anonimo('d-aprovado')), m));
  });

  it('campo desconhecido é negado', async () => {
    await assertFails(setDoc(movRef(anonimo('d-aprovado')), movDispositivo('d-aprovado', 'eq-1', { admin: true })));
  });

  it('texto acima do limite (usuario_nome > 100) é negado', async () => {
    await assertFails(setDoc(movRef(anonimo('d-aprovado')),
      movDispositivo('d-aprovado', 'eq-1', { usuario_nome: 'n'.repeat(101) })));
  });

  it('timestamp que não é timestamp é negado', async () => {
    await assertFails(setDoc(movRef(anonimo('d-aprovado')),
      movDispositivo('d-aprovado', 'eq-1', { timestamp: '2026-11-16T10:00:00Z' })));
  });

  it('dispositivo pendente não registra movimentação', async () => {
    await assertFails(setDoc(movRef(anonimo('d-pendente')), movDispositivo('d-pendente', 'eq-1')));
  });

  it('dispositivo revogado não registra movimentação', async () => {
    await assertFails(setDoc(movRef(anonimo('d-revogado')), movDispositivo('d-revogado', 'eq-3')));
  });

  it('id fora do padrão é negado', async () => {
    await assertFails(setDoc(movRef(anonimo('d-aprovado'), 'id.com.ponto'), movDispositivo('d-aprovado', 'eq-1')));
  });

  it('reenvio do mesmo id (já existe) não sobrescreve', async () => {
    const id = '0123456789abcdef0123456789abcdef';
    await assertSucceeds(setDoc(movRef(anonimo('d-aprovado'), id), movDispositivo('d-aprovado', 'eq-1')));
    await assertFails(setDoc(movRef(anonimo('d-aprovado'), id), movDispositivo('d-aprovado', 'eq-1', { usuario_nome: 'Outro' })));
  });

  it('dispositivo não lê, altera nem apaga movimentações', async () => {
    const db = anonimo('d-aprovado');
    await assertFails(getDoc(movRef(db, 'mov-1')));
    await assertFails(updateDoc(movRef(db, 'mov-1'), { observacoes: 'x' }));
    await assertFails(deleteDoc(movRef(db, 'mov-1')));
  });

  it('painel canMove registra logoff como equipamentos.js (addDoc + serverTimestamp)', async () => {
    await assertSucceeds(addDoc(collection(painel('u-mover'), 'movimentacoes'), {
      equipamento_id: 'eq-2', nome_pc: 'PC-02', mac_address: 'BB:BB', usuario_nome: 'Maria',
      usuario_setor: 'Comercial', acao: 'logoff', timestamp: serverTimestamp(), origem: 'painel_web',
    }));
  });

  it('painel canEditAssets registra ativação (registrarMovimentacao)', async () => {
    await assertSucceeds(addDoc(collection(painel('u-editor'), 'movimentacoes'), {
      equipamento_id: 'eq-livre', equipamento_nome: 'Desktop Livre', usuario_nome: 'Sistema', usuario_setor: 'TI',
      acao: 'ativacao', nome_pc: 'PC-LIVRE', mac_address: 'DD:DD', origem: 'painel_web',
      observacoes: 'Equipamento cadastrado manualmente', timestamp: serverTimestamp(),
    }));
  });

  it('painel canMove registra início de uso de periférico (perifericos.js)', async () => {
    await assertSucceeds(addDoc(collection(painel('u-mover'), 'movimentacoes'), {
      equipamento_id: 'per-1', equipamento_nome: 'Monitor', usuario_nome: 'Sistema', usuario_setor: 'TI',
      acao: 'inicio_uso', origem: 'painel_web', observacoes: 'Iniciado uso do periférico Monitor', timestamp: serverTimestamp(),
    }));
  });

  it('usuário ativo sem permissão não cria movimentação', async () => {
    await assertFails(addDoc(collection(painel('u-ativo'), 'movimentacoes'), {
      equipamento_id: 'eq-2', acao: 'login', timestamp: serverTimestamp(), origem: 'painel_web',
    }));
  });

  it('painel não retrodata movimentação (timestamp do cliente)', async () => {
    await assertFails(addDoc(collection(painel('u-mover'), 'movimentacoes'), {
      equipamento_id: 'eq-2', acao: 'login', timestamp: passado(60), origem: 'painel_web',
    }));
  });

  it('painel não se passa por dispositivo (dispositivo_uid)', async () => {
    await assertFails(addDoc(collection(painel('u-mover'), 'movimentacoes'), {
      equipamento_id: 'eq-1', acao: 'login', timestamp: serverTimestamp(), dispositivo_uid: 'd-aprovado',
    }));
  });

  it('painel ativo lê movimentações (dashboard: orderBy timestamp desc, limit)', async () => {
    await assertSucceeds(getDocs(query(collection(painel('u-ativo'), 'movimentacoes'), orderBy('timestamp', 'desc'), limit(10))));
  });

  it('mescla só altera equipamento_id/observacoes; acao/timestamp não', async () => {
    await assertFails(updateDoc(movRef(painel('u-editor'), 'mov-1'), { acao: 'bypass' }));
    await assertFails(updateDoc(movRef(painel('u-editor'), 'mov-1'), { timestamp: Timestamp.now() }));
  });

  it('canMove não altera movimentação', async () => {
    await assertFails(updateDoc(movRef(painel('u-mover'), 'mov-1'), { equipamento_id: 'eq-livre' }));
  });

  it('ninguém apaga movimentação (nem admin)', async () => {
    await assertFails(deleteDoc(movRef(painel('u-admin'), 'mov-1')));
  });

  it('dispositivo confere (get) a movimentação que ele mesmo criou — reenvio idempotente', async () => {
    await assertSucceeds(setDoc(movRef(anonimo('d-aprovado'), 'reenvio1'), movDispositivo('d-aprovado', 'eq-1')));
    await assertSucceeds(getDoc(movRef(anonimo('d-aprovado'), 'reenvio1')));
  });

  it('reenviar o mesmo id é negado (vira update), e outro dispositivo não lê o log', async () => {
    await assertSucceeds(setDoc(movRef(anonimo('d-aprovado'), 'reenvio2'), movDispositivo('d-aprovado', 'eq-1')));
    await assertFails(setDoc(movRef(anonimo('d-aprovado'), 'reenvio2'), movDispositivo('d-aprovado', 'eq-1')));
    await assertFails(getDoc(movRef(anonimo('d-pendente'), 'reenvio2')));
  });

  it('dispositivo não lê movimentação do painel nem lista a coleção', async () => {
    await assertFails(getDoc(movRef(anonimo('d-aprovado'), 'mov-1')));
    await assertFails(getDocs(collection(anonimo('d-aprovado'), 'movimentacoes')));
  });
});

// =====================================================================
describe('8. Configurações', () => {
  it('sem login lê versao_desktop e versao_quiosque; seguranca não (A2-14)', async () => {
    const db = semLogin();
    await assertSucceeds(getDoc(doc(db, 'configuracoes', 'versao_desktop')));
    await assertSucceeds(getDoc(doc(db, 'configuracoes', 'versao_quiosque')));
    await assertFails(getDoc(doc(db, 'configuracoes', 'seguranca')));
  });

  it('agente: dispositivo e painel ativo leem; sem login e inativo não', async () => {
    await assertSucceeds(getDoc(doc(anonimo('d-pendente'), 'configuracoes', 'agente')));
    await assertSucceeds(getDoc(doc(painel('u-ativo'), 'configuracoes', 'agente')));
    await assertFails(getDoc(doc(semLogin(), 'configuracoes', 'agente')));
    await assertFails(getDoc(doc(painel('u-inativo'), 'configuracoes', 'agente')));
  });

  it('documento desconhecido e listagem da coleção são negados', async () => {
    await assertFails(getDoc(doc(painel('u-admin'), 'configuracoes', 'secreta')));
    await assertFails(getDocs(collection(painel('u-admin'), 'configuracoes')));
  });

  it('ninguém grava versao_* pelas regras (nem admin)', async () => {
    await assertFails(setDoc(doc(painel('u-admin'), 'configuracoes', 'versao_quiosque'), { versao: '9.9.9' }));
    await assertFails(setDoc(doc(semLogin(), 'configuracoes', 'versao_desktop'), { versao: '9.9.9' }));
  });

  it('admin liga/desliga modo_legado; valor não-bool e campo extra negados', async () => {
    const ref = doc(painel('u-admin'), 'configuracoes', 'seguranca');
    await assertSucceeds(setDoc(ref, { modo_legado: true, atualizado_em: serverTimestamp(), atualizado_por: 'u-admin' }));
    await assertFails(setDoc(ref, { modo_legado: 'sim' }));
    await assertFails(setDoc(ref, { modo_legado: false, outro: 1 }));
  });

  it('não-admin (editor, dispositivo, sem login) não grava seguranca', async () => {
    await assertFails(setDoc(doc(painel('u-editor'), 'configuracoes', 'seguranca'), { modo_legado: true }));
    await assertFails(setDoc(doc(anonimo('d-aprovado'), 'configuracoes', 'seguranca'), { modo_legado: true }));
    await assertFails(setDoc(doc(semLogin(), 'configuracoes', 'seguranca'), { modo_legado: true }));
  });

  it('ninguém apaga seguranca', async () => {
    await assertFails(deleteDoc(doc(painel('u-admin'), 'configuracoes', 'seguranca')));
  });

  it('admin grava agente válido; heartbeat < 5 min negado; dispositivo não grava', async () => {
    await assertSucceeds(setDoc(doc(painel('u-admin'), 'configuracoes', 'agente'), {
      processos_diagnostico: ['anydesk', 'teamviewer'], bloquear_remoto_em_diagnostico: true, intervalo_heartbeat_min: 10,
    }));
    await assertFails(updateDoc(doc(painel('u-admin'), 'configuracoes', 'agente'), { intervalo_heartbeat_min: 2 }));
    await assertFails(updateDoc(doc(anonimo('d-aprovado'), 'configuracoes', 'agente'), { intervalo_heartbeat_min: 60 }));
  });
});

// =====================================================================
describe('9. Modo legado (cliente Python / Kivy sem login)', () => {
  const ligarLegado = (valor) => testEnv.withSecurityRulesDisabled((c) =>
    setDoc(doc(c.firestore(), 'configuracoes', 'seguranca'), { modo_legado: valor }));

  describe('desligado (padrão)', () => {
    it('consulta por MAC (runQuery) falha', async () => {
      await assertFails(getDocs(query(collection(semLogin(), 'equipamentos'), where('mac_address', '==', 'DD:DD'))));
    });

    it('leitura do equipamento por id (monitor) falha', async () => {
      await assertFails(getDoc(doc(semLogin(), 'equipamentos', 'eq-livre')));
    });

    it('auto-cadastro de equipamento falha', async () => {
      await assertFails(addDoc(collection(semLogin(), 'equipamentos'), equipPython()));
    });

    it('PATCH de uso (com nome) falha', async () => {
      await assertFails(updateDoc(doc(semLogin(), 'equipamentos', 'eq-livre'), usoPython()));
    });

    it('movimentação sem login falha', async () => {
      await assertFails(addDoc(collection(semLogin(), 'movimentacoes'), movPython()));
    });

    it('sem o documento seguranca o legado fica desligado', async () => {
      await testEnv.clearFirestore();
      await semear({ semSeguranca: true });
      await assertFails(getDoc(doc(semLogin(), 'equipamentos', 'eq-livre')));
      await assertFails(addDoc(collection(semLogin(), 'movimentacoes'), movPython()));
    });

    it('versao_desktop continua legível (atualizador do Python)', async () => {
      await assertSucceeds(getDoc(doc(semLogin(), 'configuracoes', 'versao_desktop')));
    });
  });

  describe('ligado', () => {
    beforeEach(() => ligarLegado(true));

    it('login_screen.py: consulta por MAC e por nome_pc', async () => {
      const db = semLogin();
      await assertSucceeds(getDocs(query(collection(db, 'equipamentos'), where('mac_address', '==', 'DD:DD'), limit(1))));
      await assertSucceeds(getDocs(query(collection(db, 'equipamentos'), where('nome_pc', '==', 'PC-LIVRE'), limit(1))));
    });

    it('login_screen.py: auto-cadastro do equipamento', async () => {
      await assertSucceeds(addDoc(collection(semLogin(), 'equipamentos'), equipPython()));
    });

    it('login_screen.py: PATCH status/usuario/setor/ativacao/mac/nome', async () => {
      await assertSucceeds(updateDoc(doc(semLogin(), 'equipamentos', 'eq-livre'), usoPython()));
    });

    it('login_screen.py: PATCH só mac_address + data_atualizacao (achado por hostname)', async () => {
      await assertSucceeds(updateDoc(doc(semLogin(), 'equipamentos', 'eq-livre'), {
        mac_address: '12:34', data_atualizacao: Timestamp.now(),
      }));
    });

    it('login_screen.py: movimentações login, ativacao, login_offline e bypass', async () => {
      const db = semLogin();
      await assertSucceeds(addDoc(collection(db, 'movimentacoes'), movPython()));
      await assertSucceeds(addDoc(collection(db, 'movimentacoes'),
        movPython({ acao: 'ativacao', usuario_nome: 'Sistema' })));
      await assertSucceeds(addDoc(collection(db, 'movimentacoes'),
        movPython({ acao: 'login_offline', origem: 'script_offline', timestamp: passado(600) })));
      await assertSucceeds(addDoc(collection(db, 'movimentacoes'), movPython({
        acao: 'bypass', usuario_nome: 'Bypass', usuario_setor: 'TI',
        observacoes: 'Quiosque encerrado pelo bypass (10 cliques no logo) em modo offline',
      })));
      // movimentação com equipamento_id vazio (cliente ainda sem id) — como hoje
      await assertSucceeds(addDoc(collection(db, 'movimentacoes'), movPython({ equipamento_id: '' })));
    });

    it('main.py (tablet Kivy): consulta, auto-registro, PATCH de 4 campos e login_android', async () => {
      const db = semLogin();
      await assertSucceeds(getDocs(query(collection(db, 'equipamentos'), where('mac_address', '==', 'tablet-01'), limit(1))));
      const ref = await assertSucceeds(addDoc(collection(db, 'equipamentos'), {
        nome: 'TABLET: localhost', mac_address: 'tablet-01', nome_pc: 'localhost', status: 'Em Estoque', data_cadastro: Timestamp.now(),
      }));
      await assertSucceeds(updateDoc(ref, {
        status: 'Em Uso', usuario_atual: 'Pedro', setor_atual: 'Produção', data_ultima_ativacao: Timestamp.now(),
      }));
      await assertSucceeds(addDoc(collection(db, 'movimentacoes'), {
        equipamento_id: ref.id, mac_address: 'tablet-01', usuario_nome: 'Pedro', usuario_setor: 'Produção',
        acao: 'login_android', timestamp: Timestamp.now(), origem: 'android_app',
      }));
    });

    it('legado não grava device_uid (create nem update)', async () => {
      await assertFails(addDoc(collection(semLogin(), 'equipamentos'), Object.assign(equipPython(), { device_uid: 'x' })));
      await assertFails(updateDoc(doc(semLogin(), 'equipamentos', 'eq-livre'), { device_uid: 'x' }));
    });

    it('legado não grava campos da TI (observacoes) nem status de manutenção', async () => {
      await assertFails(updateDoc(doc(semLogin(), 'equipamentos', 'eq-livre'), { observacoes: 'x' }));
      await assertFails(updateDoc(doc(semLogin(), 'equipamentos', 'eq-livre'), { status: 'Em Manutenção' }));
    });

    it('legado não forja movimentação de dispositivo (dispositivo_uid/registrado_em)', async () => {
      await assertFails(addDoc(collection(semLogin(), 'movimentacoes'), movPython({ dispositivo_uid: 'd-aprovado' })));
      await assertFails(addDoc(collection(semLogin(), 'movimentacoes'), movPython({ registrado_em: Timestamp.now() })));
    });

    it('[A9] legado não grava campo fora da lista (lixo de 500 KB)', async () => {
      await assertFails(setDoc(doc(semLogin(), 'movimentacoes', 'legLixo1'),
        movPython({ usuario_matricula: 'x'.repeat(500000) })));
    });

    it('[A9] legado não fixa o topo do dashboard com timestamp no futuro; +3 min (relógio adiantado) passa', async () => {
      await assertFails(setDoc(doc(semLogin(), 'movimentacoes', 'legFuturo1'),
        movPython({ timestamp: Timestamp.fromDate(new Date('2999-01-01')) })));
      await assertFails(setDoc(doc(semLogin(), 'movimentacoes', 'legFuturo2'), movPython({ timestamp: futuro(10) })));
      await assertSucceeds(setDoc(doc(semLogin(), 'movimentacoes', 'legFuturo3'), movPython({ timestamp: futuro(3) })));
    });

    it('legado continua sem ler movimentações, manutenções, usuários e dispositivos', async () => {
      const db = semLogin();
      await assertFails(getDocs(collection(db, 'movimentacoes')));
      await assertFails(getDocs(collection(db, 'manutencoes')));
      await assertFails(getDocs(collection(db, 'usuarios')));
      await assertFails(getDoc(doc(db, 'dispositivos', 'd-aprovado')));
    });

    it('legado não apaga equipamento', async () => {
      await assertFails(deleteDoc(doc(semLogin(), 'equipamentos', 'eq-livre')));
    });

    it('caminhos autenticados seguem funcionando com legado ligado', async () => {
      await assertSucceeds(setDoc(doc(anonimo('d-aprovado'), 'movimentacoes', 'comlegado1'), movDispositivo('d-aprovado', 'eq-1')));
      await assertSucceeds(getDocs(collection(painel('u-ativo'), 'movimentacoes')));
    });

    it('admin desliga o modo legado no painel → Python para de funcionar', async () => {
      await assertSucceeds(getDoc(doc(semLogin(), 'equipamentos', 'eq-livre')));
      await assertSucceeds(setDoc(doc(painel('u-admin'), 'configuracoes', 'seguranca'), { modo_legado: false }));
      await assertFails(getDoc(doc(semLogin(), 'equipamentos', 'eq-livre')));
      await assertFails(addDoc(collection(semLogin(), 'movimentacoes'), movPython()));
    });
  });
});

// =====================================================================
describe('10. Manutenções, periféricos e coleções desconhecidas', () => {
  it('editor cria/edita/exclui manutenção (manutencoes.js)', async () => {
    const db = painel('u-editor');
    const ref = await assertSucceeds(addDoc(collection(db, 'manutencoes'), {
      equipamento_id: 'eq-livre', equipamento_nome: 'Desktop Livre', tipo: 'Corretiva', status_manutencao: 'Pendente',
      data_agendamento: '2026-12-01', data_execucao: null, descricao: 'Troca de fonte', observacoes: '',
      data_cadastro: serverTimestamp(),
    }));
    await assertSucceeds(updateDoc(ref, { status_manutencao: 'Concluída', data_execucao: '2026-12-02', data_atualizacao: serverTimestamp() }));
    await assertSucceeds(deleteDoc(ref));
  });

  it('usuário ativo lê manutenções mas não cria', async () => {
    const db = painel('u-ativo');
    await assertSucceeds(getDocs(query(collection(db, 'manutencoes'), orderBy('data_agendamento', 'desc'))));
    await assertFails(addDoc(collection(db, 'manutencoes'), { equipamento_id: 'eq-1', tipo: 'X' }));
  });

  it('canMove inicia/finaliza uso de periférico; não edita nome nem exclui', async () => {
    const db = painel('u-mover');
    await assertSucceeds(updateDoc(doc(db, 'perifericos', 'per-1'), {
      status: 'Em Uso', usuario_atual: 'Ana', setor_atual: 'ADM', seguir_status_equipamento: false,
      data_ultima_ativacao: serverTimestamp(), data_atualizacao: serverTimestamp(),
    }));
    await assertFails(updateDoc(doc(db, 'perifericos', 'per-1'), { nome: 'X' }));
    await assertFails(deleteDoc(doc(db, 'perifericos', 'per-1')));
    // finalizar uso (perifericos.js)
    await assertSucceeds(updateDoc(doc(db, 'perifericos', 'per-1'), {
      status: 'Em Estoque', usuario_atual: '', setor_atual: '', data_atualizacao: serverTimestamp(),
    }));
  });

  it('[A10] canMove em periférico: status fora da lista, texto > 100, data/flag com tipo errado são negados', async () => {
    const ref = doc(painel('u-mover'), 'perifericos', 'per-1');
    await assertFails(updateDoc(ref, { status: 'Roubado' }));
    await assertFails(updateDoc(ref, { usuario_atual: 'u'.repeat(101) }));
    await assertFails(updateDoc(ref, { setor_atual: 42 }));
    await assertFails(updateDoc(ref, { data_atualizacao: '2026-11-16' }));
    await assertFails(updateDoc(ref, { data_ultima_ativacao: 'x'.repeat(500000) }));
    await assertFails(updateDoc(ref, { seguir_status_equipamento: 'sim' }));
  });

  it('editor cadastra periférico', async () => {
    await assertSucceeds(addDoc(collection(painel('u-editor'), 'perifericos'), {
      nome: 'Teclado', patrimonio: '123', num_serie: 'S1', status: 'Em Estoque', equipamento_id: null,
      seguir_status_equipamento: false, observacoes: '', data_atualizacao: serverTimestamp(), data_cadastro: serverTimestamp(),
    }));
  });

  it('coleção desconhecida é negada para todos (inclusive admin)', async () => {
    await assertFails(setDoc(doc(painel('u-admin'), 'qualquer', 'x'), { a: 1 }));
    await assertFails(getDoc(doc(painel('u-admin'), 'qualquer', 'x')));
    await assertFails(setDoc(doc(anonimo('d-aprovado'), 'qualquer', 'x'), { a: 1 }));
  });
});

// =====================================================================
//  Auditoria 2 (16/11/2026) — rascunho /tmp/audit2r/novos-testes.test.js + complementos
// =====================================================================
describe('A2-01 perfis antigos de auto-cadastro (isActive:true)', () => {
  it('perfil com isActive:true mas sem liberado_v2 não é ativo', async () => {
    await testEnv.withSecurityRulesDisabled((c) => setDoc(doc(c.firestore(), 'usuarios', 'u-auto-antigo'), {
      uid: 'u-auto-antigo', email: 'x@gmail.com', emailLower: 'x@gmail.com', displayName: 'X',
      role: 'user', isActive: true, canMove: false, canEditAssets: false,   // exatamente o que o auth.js antigo gravava
    }));
    await assertFails(getDocs(collection(painel('u-auto-antigo', 'x@gmail.com'), 'movimentacoes')));
  });
  it('perfil liberado pelo admin, mas e-mail do token diferente do emailLower, não é ativo', async () => {
    await testEnv.withSecurityRulesDisabled((c) => setDoc(doc(c.firestore(), 'usuarios', 'u-troca'), {
      uid: 'u-troca', email: 'joao@empresa.com.br', emailLower: 'joao@empresa.com.br',
      role: 'user', isActive: true, liberado_v2: true, canMove: true,
    }));
    await assertFails(getDocs(collection(painel('u-troca', 'atacante@gmail.com'), 'equipamentos')));
    await assertSucceeds(getDocs(collection(painel('u-troca', 'joao@empresa.com.br'), 'equipamentos')));
  });
  it('usuário não grava liberado_v2 no próprio perfil', async () => {
    // Perfil ainda não liberado (sem liberado_v2): tentar se auto-liberar tem de falhar.
    await testEnv.withSecurityRulesDisabled((c) => setDoc(doc(c.firestore(), 'usuarios', 'u-sem-lib'), {
      uid: 'u-sem-lib', email: 'u-sem-lib@empresa.com.br', emailLower: 'u-sem-lib@empresa.com.br',
      role: 'user', isActive: true, canMove: false, canEditAssets: false,
    }));
    await assertFails(setDoc(doc(painel('u-sem-lib'), 'usuarios', 'u-sem-lib'), { liberado_v2: true }, { merge: true }));
    // Usuário já liberado também não mexe no campo (nem para false).
    await assertFails(updateDoc(doc(painel('u-ativo'), 'usuarios', 'u-ativo'), { liberado_v2: false }));
  });
});

describe('A2-03 cota: pendente/revogado não faz heartbeat a cada 60 s', () => {
  it('pendente: heartbeat com o anterior há 10 min é negado (mínimo 6 h)', async () => {
    await testEnv.withSecurityRulesDisabled((c) => updateDoc(doc(c.firestore(), 'dispositivos', 'd-pendente'),
      { ultimo_contato: passado(10) }));
    await assertFails(updateDoc(doc(anonimo('d-pendente'), 'dispositivos', 'd-pendente'),
      { ultimo_contato: serverTimestamp(), ram_livre_mb: 1 }));
  });
  it('revogado não atualiza telemetria', async () => {
    await assertFails(updateDoc(doc(anonimo('d-revogado'), 'dispositivos', 'd-revogado'),
      { ultimo_contato: serverTimestamp(), ram_livre_mb: 1 }));
  });
  it('aprovado continua com 60 s', async () => {
    await assertSucceeds(updateDoc(doc(anonimo('d-aprovado'), 'dispositivos', 'd-aprovado'),
      { ultimo_contato: serverTimestamp(), ram_livre_mb: 900 }));
  });
});

describe('A2-05 código do dispositivo gravado e conferido pela regra', () => {
  it('registro com codigo = 6 primeiros do uid em maiúsculas é aceito; outro código é negado', async () => {
    await assertSucceeds(setDoc(doc(anonimo('abC123xyz'), 'dispositivos', 'abC123xyz'),
      registroDispositivo({ codigo: 'ABC123' })));
    await assertFails(setDoc(doc(anonimo('zzZ999xyz'), 'dispositivos', 'zzZ999xyz'),
      registroDispositivo({ codigo: 'ABC123' })));
    await assertFails(setDoc(doc(anonimo('qqQ111xyz'), 'dispositivos', 'qqQ111xyz'),
      registroDispositivo({ codigo: '.*' })));                       // sem injeção de regex
  });
  it('TI busca pendente pelo código (duas igualdades, sem índice composto)', async () => {
    await assertSucceeds(getDocs(query(collection(painel('u-editor'), 'dispositivos'),
      where('status_aprovacao', '==', 'pendente'), where('codigo', '==', 'ABC123'), limit(10))));
  });
});

describe('A2-08 legado não se passa por dispositivo/painel nas movimentações', () => {
  beforeEach(() => testEnv.withSecurityRulesDisabled((c) =>
    setDoc(doc(c.firestore(), 'configuracoes', 'seguranca'), { modo_legado: true })));
  it('origem quiosque_v2 / agente_v2 sem login é negada', async () => {
    await assertFails(addDoc(collection(semLogin(), 'movimentacoes'), movPython({ origem: 'quiosque_v2' })));
  });
  it('acao dispositivo_aprovado sem login é negada', async () => {
    await assertFails(addDoc(collection(semLogin(), 'movimentacoes'), movPython({ acao: 'dispositivo_aprovado' })));
  });
  it('payload real do Python continua aceito (inclusive origem auto_logoff_on_login do login_screen.py)', async () => {
    await assertSucceeds(addDoc(collection(semLogin(), 'movimentacoes'), movPython()));
    await assertSucceeds(addDoc(collection(semLogin(), 'movimentacoes'),
      movPython({ acao: 'logoff', origem: 'auto_logoff_on_login' })));
    await assertSucceeds(addDoc(collection(semLogin(), 'movimentacoes'),
      movPython({ origem: 'script_lite_win7' })));
  });
  it('origem agente_v2 / painel_web e acao dispositivo_revogado sem login são negadas', async () => {
    await assertFails(addDoc(collection(semLogin(), 'movimentacoes'), movPython({ origem: 'agente_v2' })));
    await assertFails(addDoc(collection(semLogin(), 'movimentacoes'), movPython({ origem: 'painel_web' })));
    await assertFails(addDoc(collection(semLogin(), 'movimentacoes'), movPython({ acao: 'dispositivo_revogado' })));
  });
});

describe('A2-13 aprovação exige vínculo consistente (getAfter)', () => {
  it('aprovar apontando para equipamento sem device_uid deste dispositivo é negado', async () => {
    await assertFails(updateDoc(doc(painel('u-editor'), 'dispositivos', 'd-pendente'), {
      status_aprovacao: 'aprovado', equipamento_id: 'eq-livre',
    }));
  });
  it('aprovar no mesmo batch que grava device_uid continua aceito', async () => {
    const db = painel('u-editor');
    const b = writeBatch(db);
    b.update(doc(db, 'dispositivos', 'd-pendente'), { status_aprovacao: 'aprovado', equipamento_id: 'eq-livre' });
    b.update(doc(db, 'equipamentos', 'eq-livre'), { device_uid: 'd-pendente' });
    await assertSucceeds(b.commit());
  });
  it('TI não volta aprovado/revogado para pendente', async () => {
    await assertFails(updateDoc(doc(painel('u-editor'), 'dispositivos', 'd-revogado'), { status_aprovacao: 'pendente' }));
  });
});

describe('A2-14 seguranca não é pública', () => {
  it('sem login / anônimo não leem configuracoes/seguranca; admin lê; legado() segue funcionando', async () => {
    await assertFails(getDoc(doc(semLogin(), 'configuracoes', 'seguranca')));
    await assertFails(getDoc(doc(anonimo('d-aprovado'), 'configuracoes', 'seguranca')));
    await assertSucceeds(getDoc(doc(painel('u-admin'), 'configuracoes', 'seguranca')));
    await testEnv.withSecurityRulesDisabled((c) =>
      setDoc(doc(c.firestore(), 'configuracoes', 'seguranca'), { modo_legado: true }));
    await assertSucceeds(addDoc(collection(semLogin(), 'movimentacoes'), movPython()));
  });
});

// Regressões que DEVEM continuar passando (documentam comportamento atual)
describe('A2 regressão', () => {
  it('fila offline: GET de movimentação inexistente pelo dispositivo é negado (403) — o cliente trata como "não gravado"', async () => {
    await assertFails(getDoc(doc(anonimo('d-aprovado'), 'movimentacoes', 'nao-existe')));
  });
  it('mescla: canEditAssets reaponta movimentação de dispositivo (observacoes ≤ 2000)', async () => {
    await testEnv.withSecurityRulesDisabled((c) => setDoc(doc(c.firestore(), 'movimentacoes', 'mov-disp'),
      { equipamento_id: 'eq-1', acao: 'login', timestamp: Timestamp.now(), dispositivo_uid: 'd-aprovado' }));
    await assertSucceeds(updateDoc(doc(painel('u-editor'), 'movimentacoes', 'mov-disp'),
      { equipamento_id: 'eq-2', observacoes: 'x' }));
  });
});

// ---------------------------------------------------------------------
// Casos adicionais da auditoria 2 (além do rascunho)
// ---------------------------------------------------------------------
describe('A2-01/A2-06 liberado(): complementos', () => {
  it('role admin com isActive:true mas sem liberado_v2 não é admin', async () => {
    await testEnv.withSecurityRulesDisabled((c) => setDoc(doc(c.firestore(), 'usuarios', 'u-adm-antigo'), {
      uid: 'u-adm-antigo', email: 'u-adm-antigo@empresa.com.br', emailLower: 'u-adm-antigo@empresa.com.br',
      role: 'admin', isActive: true, canMove: true, canEditAssets: true,
    }));
    await assertFails(getDocs(collection(painel('u-adm-antigo'), 'usuarios')));
    await assertFails(getDocs(collection(painel('u-adm-antigo'), 'equipamentos')));
  });
  it('liberado_v2:true com isActive:false não é ativo', async () => {
    await assertFails(getDocs(collection(painel('u-inativo'), 'equipamentos')));
  });
  it('perfil sem emailLower não é ativo (mesmo com isActive e liberado_v2)', async () => {
    await testEnv.withSecurityRulesDisabled((c) => setDoc(doc(c.firestore(), 'usuarios', 'u-sem-email'), {
      uid: 'u-sem-email', role: 'user', isActive: true, liberado_v2: true, canMove: true,
    }));
    await assertFails(getDocs(collection(painel('u-sem-email'), 'equipamentos')));
  });
  it('e-mail do token em maiúsculas confere com emailLower', async () => {
    await assertSucceeds(getDocs(collection(painel('u-mover', 'U-MOVER@Empresa.com.br'), 'equipamentos')));
  });
  it('admin ativa perfil antigo pelo toggle (isActive + liberado_v2) e ele passa a ser ativo', async () => {
    await testEnv.withSecurityRulesDisabled((c) => setDoc(doc(c.firestore(), 'usuarios', 'u-conferido'), {
      uid: 'u-conferido', email: 'u-conferido@empresa.com.br', emailLower: 'u-conferido@empresa.com.br',
      role: 'user', isActive: true, canMove: false, canEditAssets: false,
    }));
    await assertFails(getDocs(collection(painel('u-conferido'), 'equipamentos')));
    await assertSucceeds(updateDoc(doc(painel('u-admin'), 'usuarios', 'u-conferido'), {
      isActive: true, liberado_v2: true, updatedAt: serverTimestamp(),
    }));
    await assertSucceeds(getDocs(collection(painel('u-conferido'), 'equipamentos')));
  });
  it('admin: liberado_v2 não-booleano é negado (create e update)', async () => {
    await assertFails(setDoc(doc(painel('u-admin'), 'usuarios', 'uid-lib'), {
      uid: 'uid-lib', email: 'l@empresa.com.br', emailLower: 'l@empresa.com.br', role: 'user',
      isActive: true, liberado_v2: 'sim',
    }));
    await assertFails(updateDoc(doc(painel('u-admin'), 'usuarios', 'u-ativo'), { liberado_v2: 1 }));
  });
  it('admin principal (e-mail verificado) sem perfil continua admin', async () => {
    await assertSucceeds(getDocs(collection(painel('uid-chefe2', ADMIN_EMAIL), 'usuarios')));
  });
  it('admin principal grava liberado_v2/emailLower no próprio perfil antigo (auth.js)', async () => {
    await testEnv.withSecurityRulesDisabled((c) => setDoc(doc(c.firestore(), 'usuarios', 'uid-chefe3'), {
      uid: 'uid-chefe3', email: ADMIN_EMAIL, role: 'admin', isActive: true,
    }));
    await assertSucceeds(setDoc(doc(painel('uid-chefe3', ADMIN_EMAIL), 'usuarios', 'uid-chefe3'), {
      uid: 'uid-chefe3', lastSignIn: serverTimestamp(), updatedAt: serverTimestamp(),
      role: 'admin', isActive: true, liberado_v2: true, email: ADMIN_EMAIL, emailLower: ADMIN_EMAIL,
    }, { merge: true }));
  });
  it('usuário inativo/antigo não grava liberado_v2 nem isActive no próprio perfil', async () => {
    await assertFails(updateDoc(doc(painel('u-antigo'), 'usuarios', 'u-antigo'), { liberado_v2: true, isActive: true }));
    // u-inativo já tem liberado_v2:true na massa de dados; o que ele tentaria é se reativar
    await assertFails(updateDoc(doc(painel('u-inativo'), 'usuarios', 'u-inativo'), { isActive: true }));
  });
});

describe('A2-03 heartbeat por status: complementos', () => {
  it('pendente: heartbeat com o anterior há mais de 6 h é aceito', async () => {
    await testEnv.withSecurityRulesDisabled((c) => updateDoc(doc(c.firestore(), 'dispositivos', 'd-pendente'),
      { ultimo_contato: passado(6 * 60 + 5) }));
    await assertSucceeds(updateDoc(doc(anonimo('d-pendente'), 'dispositivos', 'd-pendente'),
      { ultimo_contato: serverTimestamp(), ram_livre_mb: 1 }));
  });
  it('revogado não escreve nem com ultimo_contato antigo', async () => {
    await testEnv.withSecurityRulesDisabled((c) => updateDoc(doc(c.firestore(), 'dispositivos', 'd-revogado'),
      { ultimo_contato: passado(7 * 24 * 60) }));
    await assertFails(updateDoc(doc(anonimo('d-revogado'), 'dispositivos', 'd-revogado'),
      { ultimo_contato: serverTimestamp(), versao_quiosque: '2.0.1' }));
  });
  it('aprovado: segundo heartbeat em menos de 60 s é negado', async () => {
    const ref = doc(anonimo('d-aprovado'), 'dispositivos', 'd-aprovado');
    await assertSucceeds(updateDoc(ref, { ultimo_contato: serverTimestamp(), ram_livre_mb: 1 }));
    await assertFails(updateDoc(ref, { ultimo_contato: serverTimestamp(), ram_livre_mb: 2 }));
  });
});

describe('A2-05 código do dispositivo: complementos', () => {
  it('registro sem codigo, com codigo minúsculo ou com tamanho errado é negado', async () => {
    const sem = registroDispositivo(); delete sem.codigo;
    await assertFails(setDoc(doc(anonimo('dNovo1xx'), 'dispositivos', 'dNovo1xx'), sem));
    await assertFails(setDoc(doc(anonimo('dNovo1xx'), 'dispositivos', 'dNovo1xx'), registroDispositivo({ codigo: 'dnovo1' })));
    await assertFails(setDoc(doc(anonimo('dNovo1xx'), 'dispositivos', 'dNovo1xx'), registroDispositivo({ codigo: 'DNOVO' })));
    await assertFails(setDoc(doc(anonimo('dNovo1xx'), 'dispositivos', 'dNovo1xx'), registroDispositivo({ codigo: 'DNOVO1X' })));
    await assertFails(setDoc(doc(anonimo('dNovo1xx'), 'dispositivos', 'dNovo1xx'), registroDispositivo({ codigo: 123456 })));
  });
  it('dispositivo não altera codigo depois do registro; TI também não', async () => {
    await assertSucceeds(setDoc(doc(anonimo('abC123xyz'), 'dispositivos', 'abC123xyz'),
      registroDispositivo({ codigo: 'ABC123' })));
    await testEnv.withSecurityRulesDisabled((c) => updateDoc(doc(c.firestore(), 'dispositivos', 'abC123xyz'),
      { ultimo_contato: passado(7 * 60) }));
    await assertFails(updateDoc(doc(anonimo('abC123xyz'), 'dispositivos', 'abC123xyz'),
      { ultimo_contato: serverTimestamp(), codigo: 'ABC124' }));
    await assertFails(updateDoc(doc(painel('u-editor'), 'dispositivos', 'abC123xyz'), { codigo: 'ZZZ999' }));
  });
  it('busca pelo código acha o pendente certo', async () => {
    await assertSucceeds(setDoc(doc(anonimo('abC123xyz'), 'dispositivos', 'abC123xyz'),
      registroDispositivo({ codigo: 'ABC123' })));
    const snap = await assertSucceeds(getDocs(query(collection(painel('u-editor'), 'dispositivos'),
      where('status_aprovacao', '==', 'pendente'), where('codigo', '==', 'ABC123'), limit(10))));
    if (snap.size !== 1 || snap.docs[0].id !== 'abC123xyz') throw new Error('busca pelo código não achou o pendente');
  });
  it('usuário só ativo (sem canMove/canEditAssets) não faz a busca', async () => {
    await assertFails(getDocs(query(collection(painel('u-ativo'), 'dispositivos'),
      where('status_aprovacao', '==', 'pendente'), where('codigo', '==', 'ABC123'), limit(10))));
  });
});

describe('A2-13 aprovação: complementos', () => {
  it('aprovar criando o equipamento no mesmo batch (dispositivos.js "+ Criar novo") é aceito', async () => {
    const db = painel('u-editor');
    const b = writeBatch(db);
    const novo = doc(collection(db, 'equipamentos'));
    b.set(novo, { nome: 'PC-PEND', status: 'Em Estoque', device_uid: 'd-pendente', data_cadastro: serverTimestamp() });
    b.update(doc(db, 'dispositivos', 'd-pendente'), {
      status_aprovacao: 'aprovado', equipamento_id: novo.id, aprovado_por: 'u-editor', aprovado_em: serverTimestamp(),
    });
    await assertSucceeds(b.commit());
  });
  it('aprovar apontando para equipamento vinculado a OUTRO dispositivo é negado', async () => {
    await assertFails(updateDoc(doc(painel('u-editor'), 'dispositivos', 'd-pendente'), {
      status_aprovacao: 'aprovado', equipamento_id: 'eq-1',
    }));
  });
  it('aprovar com equipamento inexistente ou id com barra é negado', async () => {
    const ref = doc(painel('u-editor'), 'dispositivos', 'd-pendente');
    await assertFails(updateDoc(ref, { status_aprovacao: 'aprovado', equipamento_id: 'nao-existe' }));
    await assertFails(updateDoc(ref, { status_aprovacao: 'aprovado', equipamento_id: 'eq-1/x/y' }));
  });
  it('reaprovar revogado cujo equipamento aponta para ele é aceito', async () => {
    const db = painel('u-editor');
    const b = writeBatch(db);
    b.update(doc(db, 'equipamentos', 'eq-3'), { device_uid: 'd-revogado' });
    b.update(doc(db, 'dispositivos', 'd-revogado'), { status_aprovacao: 'aprovado', equipamento_id: 'eq-3' });
    await assertSucceeds(b.commit());
  });
  it('aprovado não volta para pendente; observação em aprovado consistente é aceita', async () => {
    await assertFails(updateDoc(doc(painel('u-editor'), 'dispositivos', 'd-aprovado'), { status_aprovacao: 'pendente' }));
    await assertSucceeds(updateDoc(doc(painel('u-editor'), 'dispositivos', 'd-aprovado'), { observacoes: 'ok' }));
  });
});

describe('A2-14 seguranca: complementos', () => {
  it('editor (não admin) e usuário ativo não leem seguranca; admin principal lê', async () => {
    await assertFails(getDoc(doc(painel('u-editor'), 'configuracoes', 'seguranca')));
    await assertFails(getDoc(doc(painel('u-ativo'), 'configuracoes', 'seguranca')));
    await assertSucceeds(getDoc(doc(painel('uid-chefe', ADMIN_EMAIL), 'configuracoes', 'seguranca')));
  });
});

describe('A2-12 painel: equipamento + movimentação em batch', () => {
  it('canMove: login manual (update de uso + movimentação) no mesmo batch', async () => {
    const db = painel('u-mover');
    const b = writeBatch(db);
    b.update(doc(db, 'equipamentos', 'eq-livre'), {
      status: 'Em Uso', usuario_atual: 'Ana', setor_atual: 'ADM',
      data_ultima_ativacao: serverTimestamp(), data_atualizacao: serverTimestamp(),
    });
    b.set(doc(collection(db, 'movimentacoes')), {
      equipamento_id: 'eq-livre', equipamento_nome: 'Desktop Livre', usuario_nome: 'Ana', usuario_setor: 'ADM',
      acao: 'login', origem: 'painel_web', nome_pc: 'PC-LIVRE', mac_address: 'DD:DD', timestamp: serverTimestamp(),
    });
    await assertSucceeds(b.commit());
  });
  it('batch com movimentação acima do limite falha inteiro (equipamento não muda)', async () => {
    const db = painel('u-mover');
    const b = writeBatch(db);
    b.update(doc(db, 'equipamentos', 'eq-livre'), { status: 'Em Uso', usuario_atual: 'Ana', data_atualizacao: serverTimestamp() });
    b.set(doc(collection(db, 'movimentacoes')), {
      equipamento_id: 'eq-livre', usuario_nome: 'A'.repeat(101), acao: 'login', origem: 'painel_web', timestamp: serverTimestamp(),
    });
    await assertFails(b.commit());
    let status;
    await testEnv.withSecurityRulesDisabled(async (c) => {
      status = (await getDoc(doc(c.firestore(), 'equipamentos', 'eq-livre'))).data().status;
    });
    if (status !== 'Em Estoque') throw new Error('o update do equipamento foi aplicado sem a movimentação');
  });
  it('editor: cadastro de equipamento + ativacao no mesmo batch', async () => {
    const db = painel('u-editor');
    const b = writeBatch(db);
    const ref = doc(collection(db, 'equipamentos'));
    b.set(ref, { nome: 'Novo', status: 'Em Estoque', data_cadastro: serverTimestamp(), data_ultima_ativacao: null, matricula_atual: null });
    b.set(doc(collection(db, 'movimentacoes')), {
      equipamento_id: ref.id, equipamento_nome: 'Novo', usuario_nome: 'Sistema', usuario_setor: 'TI', acao: 'ativacao',
      nome_pc: '', mac_address: '', origem: 'painel_web', observacoes: 'Equipamento cadastrado manualmente', timestamp: serverTimestamp(),
    });
    await assertSucceeds(b.commit());
  });
});
