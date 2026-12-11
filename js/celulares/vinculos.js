// ============================================================
//  vinculos.js — Vincular aparelho a um responsável e devolver
// ------------------------------------------------------------
//  Coleção: vinculos/{id automático} — UM documento por "posse":
//   { celularId, celularModelo, patrimonio,
//     responsavelId, responsavelNome, tipoVinculo, setor,   ← cópia do momento
//     linha, inicio, fim (null enquanto ativo), ativo,
//     observacoes, criadoPor, encerradoPor, observacoesDevolucao }
//
//  Por que copiar nome/setor para o vínculo?
//  Se a pessoa mudar de setor no ano que vem, o histórico continua
//  mostrando o setor da época. O CPF NÃO é copiado (LGPD: o número
//  fica só em responsaveis/, num lugar só).
//
//  O celular também guarda um "resumo" do vínculo atual
//  (vinculoAtualId + responsavelAtual) para a lista mostrar quem está
//  com cada aparelho sem precisar consultar outra coleção.
// ============================================================
import { db, auth } from '../firebase-config.js';
import {
  collection, doc, getDocs, query, where, limit, runTransaction, serverTimestamp, Timestamp
} from 'https://www.gstatic.com/firebasejs/11.7.1/firebase-firestore.js';

/**
 * Cria o vínculo e marca o aparelho como "em uso", numa TRANSAÇÃO:
 * as duas gravações acontecem juntas ou nenhuma acontece. Assim nunca
 * fica um vínculo "solto" sem o aparelho atualizado (ou o contrário).
 */
export async function vincular({ celularId, responsavel, linha, inicio, observacoes }) {
  const celRef = doc(db, 'celulares', celularId);
  const vincRef = doc(collection(db, 'vinculos'));   // gera o ID antes de gravar
  const usuario = auth.currentUser.email;

  await runTransaction(db, async (tx) => {
    const cel = await tx.get(celRef);
    if (!cel.exists()) throw new Error('CELULAR_NAO_EXISTE');
    const c = cel.data();
    // Se outra pessoa vinculou este aparelho um segundo antes, paramos aqui.
    if (c.vinculoAtualId) throw new Error('JA_VINCULADO');
    if (c.status === 'baixado') throw new Error('BAIXADO');

    tx.set(vincRef, {
      celularId,
      celularModelo: c.modelo || '',
      patrimonio: c.patrimonio || '',
      responsavelId: responsavel.id,
      responsavelNome: responsavel.nome,
      tipoVinculo: responsavel.tipoVinculo,
      setor: responsavel.setor || '',
      linha: linha || '',
      inicio: Timestamp.fromDate(inicio),
      fim: null,
      ativo: true,
      observacoes: observacoes || '',
      criadoEm: serverTimestamp(),
      criadoPor: usuario
    });

    tx.update(celRef, {
      status: 'em_uso',
      linha: linha || '',
      vinculoAtualId: vincRef.id,
      responsavelAtual: {
        id: responsavel.id,
        nome: responsavel.nome,
        setor: responsavel.setor || '',
        tipoVinculo: responsavel.tipoVinculo,
        desde: Timestamp.fromDate(inicio)
      },
      atualizadoEm: serverTimestamp(),
      atualizadoPor: usuario
    });
  });
  return vincRef.id;
}

/**
 * Devolução: fecha o vínculo (grava a data de fim) e devolve o aparelho
 * ao estoque (ou manutenção/baixado, se ele voltou com defeito).
 * Também é uma transação.
 */
export async function devolver({ celularId, fim, novoStatus = 'estoque', observacoesDevolucao = '' }) {
  const celRef = doc(db, 'celulares', celularId);
  const usuario = auth.currentUser.email;

  await runTransaction(db, async (tx) => {
    const cel = await tx.get(celRef);
    const vincId = cel.data()?.vinculoAtualId;
    if (!vincId) throw new Error('SEM_VINCULO');
    const vincRef = doc(db, 'vinculos', vincId);
    const vinc = await tx.get(vincRef);
    if (!vinc.exists() || vinc.data().ativo !== true) throw new Error('SEM_VINCULO');
    // A devolução não pode ser antes da entrega.
    if (vinc.data().inicio && fim < vinc.data().inicio.toDate()) throw new Error('DATA_ANTES_DO_INICIO');

    tx.update(vincRef, {
      ativo: false,
      fim: Timestamp.fromDate(fim),
      observacoesDevolucao,
      encerradoEm: serverTimestamp(),
      encerradoPor: usuario
    });
    tx.update(celRef, {
      status: novoStatus,
      vinculoAtualId: null,
      responsavelAtual: null,
      atualizadoEm: serverTimestamp(),
      atualizadoPor: usuario
    });
  });
}

/** Todos os vínculos de um aparelho, do mais recente para o mais antigo. */
export async function historicoDoCelular(celularId) {
  const snap = await getDocs(query(collection(db, 'vinculos'), where('celularId', '==', celularId)));
  // Ordenamos no navegador: "where + orderBy" em campos diferentes exigiria criar um índice.
  return snap.docs.map((d) => ({ id: d.id, ...d.data() }))
    .sort((a, b) => (b.inicio?.toMillis?.() || 0) - (a.inicio?.toMillis?.() || 0));
}

/** true se o aparelho já teve algum vínculo (usado para bloquear a exclusão). */
export async function celularTemHistorico(celularId) {
  const snap = await getDocs(query(collection(db, 'vinculos'), where('celularId', '==', celularId), limit(1)));
  return !snap.empty;
}

/** Mensagens amigáveis para os erros lançados acima. */
export function mensagemErroVinculo(erro) {
  const mapa = {
    JA_VINCULADO: 'Este aparelho já está vinculado a alguém. Registre a devolução primeiro.',
    BAIXADO: 'Aparelho baixado não pode ser vinculado. Mude o status antes.',
    SEM_VINCULO: 'Este aparelho não tem vínculo ativo.',
    CELULAR_NAO_EXISTE: 'Aparelho não encontrado.',
    DATA_ANTES_DO_INICIO: 'A data de devolução é anterior à data de entrega.'
  };
  if (mapa[erro.message]) return mapa[erro.message];
  if (erro.code === 'permission-denied') return 'O banco recusou a gravação (sem permissão ou dados fora do padrão).';
  return `Erro inesperado: ${erro.message}`;
}
