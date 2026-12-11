import { auth, db } from './firebase-config.js';
import { 
  signInWithEmailAndPassword, 
  onAuthStateChanged, 
  signOut,
  updateProfile 
} from "https://www.gstatic.com/firebasejs/11.7.1/firebase-auth.js";
import {
  doc,
  getDoc,
  setDoc,
  serverTimestamp
} from "https://www.gstatic.com/firebasejs/11.7.1/firebase-firestore.js";

// ============================================================
//  Auth Module
// ============================================================

const ADMIN_EMAIL = 't.i@bombasdieselbomdespacho.com.br';
const loginForm = document.getElementById('loginForm');
const btnLogin = document.getElementById('btnLogin');
const errorMessage = document.getElementById('errorMessage');

let currentUserProfile = null;
window.currentUserProfile = null;
window.isAdminUser = false;
window.isActiveUser = false;
let authReadyResolver;
window.authReady = new Promise(resolve => { authReadyResolver = resolve; });

function normalizeDisplayName(user) {
  return user.displayName || (user.email || '').split('@')[0] || 'Usuário';
}

function normalizeEmail(email) {
  return (email || '').trim().toLowerCase();
}

// Mensagem para quem ainda não tem perfil ativo: o admin cadastra pelo UID (usuarios.html)
function msgAguardando(uid) {
  return `Seu acesso aguarda liberação da TI. Informe este código ao administrador: ${uid}`;
}

// Mesmo critério de liberado() em firestore.rules
function perfilLiberado(profile, email) {
  return !!email &&
    profile?.isActive === true &&
    profile?.liberado_v2 === true &&
    profile?.emailLower === email;
}

// Erro "esperado" (sem perfil / perfil inativo): bloqueia com a mensagem, sem tentar gravar nada
class AcessoPendente extends Error {
  constructor(uid) { super(msgAguardando(uid)); this.name = 'AcessoPendente'; }
}

// Perfil = SEMPRE usuarios/{uid}. Não há auto-cadastro nem busca por e-mail (as regras
// negam as duas coisas). Só o admin principal (e-mail verificado) cria o próprio perfil.
async function createOrUpdateUserDoc(user) {
  const email = normalizeEmail(user.email);
  const displayName = normalizeDisplayName(user);
  // Mesmo critério de emailAdmin() nas regras: e-mail do admin E verificado
  const isAdminEmail = email === ADMIN_EMAIL && user.emailVerified === true;
  const userRef = doc(db, 'usuarios', user.uid);
  const userDoc = await getDoc(userRef);
  let profile;

  if (!userDoc.exists()) {
    if (!isAdminEmail) throw new AcessoPendente(user.uid);
    profile = {
      uid: user.uid,
      email,
      emailLower: email,
      displayName,
      role: 'admin',
      isActive: true,
      liberado_v2: true,
      canMove: true,
      canEditAssets: true,
      createdAt: serverTimestamp(),
      updatedAt: serverTimestamp(),
      lastSignIn: serverTimestamp()
    };
    await setDoc(userRef, profile);
    profile = { ...profile, id: user.uid };
  } else {
    profile = { ...userDoc.data(), id: userDoc.id };
    // Mesmo critério de liberado() nas regras (A2-01/A2-06): isActive E liberado_v2
    // explicitamente true E emailLower do perfil == e-mail desta conta. Perfis antigos de
    // auto-cadastro (isActive:true sem liberado_v2) ou de outra conta ficam aguardando a TI.
    if (!isAdminEmail && !perfilLiberado(profile, email)) throw new AcessoPendente(user.uid);

    // Só dados de login (as regras não deixam o próprio usuário tocar em
    // role/isActive/canMove/canEditAssets/email/emailLower)
    // displayName só se a conta tiver um (não sobrescreve o nome que o admin cadastrou)
    const login = { uid: user.uid, lastSignIn: serverTimestamp(), updatedAt: serverTimestamp() };
    if (user.displayName) login.displayName = String(user.displayName).slice(0, 120);
    // Admin principal: garante role admin / ativo / liberado / e-mail no próprio perfil
    // (permitido por emailAdmin())
    if (isAdminEmail && (profile.role !== 'admin' || !perfilLiberado(profile, email))) {
      Object.assign(login, { role: 'admin', isActive: true, liberado_v2: true, email, emailLower: email });
    }
    await setDoc(userRef, login, { merge: true });
  }

  return {
    ...profile,
    id: user.uid,
    uid: user.uid,
    displayName: (user.displayName ? String(user.displayName).slice(0, 120) : '') || profile.displayName || displayName,
    role: isAdminEmail ? 'admin' : (profile.role || 'user'),
    // Admin principal nunca fica trancado para fora; demais: só perfil liberado (regras)
    isActive: isAdminEmail || perfilLiberado(profile, email),
    // Mesmo critério das regras do Firestore: só vale se estiver explicitamente true
    canMove: profile.canMove === true,
    canEditAssets: profile.canEditAssets === true
  };
}

function applyUserPermissions(profile) {
  const userNameEl = document.querySelector('.user-name');
  const userRoleEl = document.querySelector('.user-role');
  const displayName = profile.displayName || normalizeDisplayName(auth.currentUser || {});

  if (userNameEl) {
    userNameEl.textContent = displayName;
  }
  if (userRoleEl) {
    userRoleEl.textContent = profile.role === 'admin' ? 'Administrador' : 'Usuário';
  }

  // Mostra elementos de admin se o usuário for admin
  document.querySelectorAll('.admin-only').forEach(el => {
    if (window.isAdminUser) {
      // As páginas escondem .admin-only com uma regra CSS; display='' não vence a classe.
      // Por isso o valor é explícito: 'list-item' no menu lateral, 'block' no resto.
      el.style.display = el.tagName === 'LI' ? 'list-item' : 'block';
    }
  });

  // Algumas páginas escondem estas classes com uma regra CSS no <head>; display='' não vence
  // a regra. Removendo a classe, o elemento volta ao display natural (ex.: botão inline-flex).
  document.querySelectorAll('.permission-can-move').forEach(el => {
    if (window.hasPermission('canMove')) { el.classList.remove('permission-can-move'); el.style.display = ''; }
  });

  document.querySelectorAll('.permission-can-edit').forEach(el => {
    if (window.hasPermission('canEditAssets')) { el.classList.remove('permission-can-edit'); el.style.display = ''; }
  });

  if (!window.isActiveUser) {
    bloquearAcesso(msgAguardando(auth.currentUser?.uid || profile.uid || ''));
  }
}

// Desloga e volta ao login com uma mensagem (exibida também na tela de login)
let bloqueando = false;
function bloquearAcesso(mensagem) {
  if (bloqueando) return;
  bloqueando = true;
  document.querySelectorAll('.main-content').forEach(el => { el.style.visibility = 'hidden'; });
  try { sessionStorage.setItem('loginAviso', mensagem); } catch (_) { /* modo privado */ }
  if (!window.location.pathname.includes('login.html')) alert(mensagem);
  signOut(auth).catch(() => {}).finally(() => {
    if (!window.location.pathname.includes('login.html')) window.location.href = 'login.html';
  });
}

window.hasPermission = (perm) => {
  if (!window.isActiveUser) return false;
  if (window.isAdminUser) return true;
  return !!currentUserProfile?.[perm];
};

window.checkPermission = (perm, actionLabel = 'utilizar esta função') => {
  if (window.hasPermission(perm)) return true;
  if (window.showToast) {
    window.showToast(`Você não tem permissão para ${actionLabel}.`, 'warning');
  } else {
    console.warn(`Permissão negada: ${perm}`);
  }
  return false;
};

// 1. Handle Login
if (loginForm && errorMessage) {
  let aviso = null;
  try { aviso = sessionStorage.getItem('loginAviso'); sessionStorage.removeItem('loginAviso'); } catch (_) { /* ignore */ }
  if (aviso) {
    errorMessage.textContent = aviso;
    errorMessage.style.display = 'block';
  }
}

if (loginForm) {
  loginForm.addEventListener('submit', async (e) => {
    e.preventDefault();
    
    const email = document.getElementById('email').value;
    const password = document.getElementById('password').value;

    // Reset UI
    errorMessage.style.display = 'none';
    btnLogin.classList.add('loading');
    btnLogin.disabled = true;

    try {
      await signInWithEmailAndPassword(auth, email, password);
      // Sucesso: volta para a página pedida antes do login (ou o Dashboard)
      window.location.href = destinoAposLogin();
    } catch (error) {
      console.error("Erro no login:", error);
      errorMessage.textContent = 'E-mail ou senha incorretos. Tente novamente.';
      errorMessage.style.display = 'block';
      btnLogin.classList.remove('loading');
      btnLogin.disabled = false;
    }
  });
}

// Volta para a página que a pessoa tentou abrir antes do login (ex.: QR da etiqueta
// do celular → celulares.html?id=...). Só aceita uma página .html deste site
// (nada de endereço externo), para ninguém usar o login como "trampolim" para outro site.
function guardarDestino() {
  const pagina = window.location.pathname.split('/').pop() + window.location.search;
  if (/^[a-z_]+\.html(\?[A-Za-z0-9=&_-]*)?$/.test(pagina)) sessionStorage.setItem('voltarPara', pagina);
}

function destinoAposLogin() {
  const destino = sessionStorage.getItem('voltarPara');
  sessionStorage.removeItem('voltarPara');
  return destino && /^[a-z_]+\.html(\?[A-Za-z0-9=&_-]*)?$/.test(destino) && !destino.startsWith('login.html')
    ? destino : 'index.html';
}

// 2. Global Auth Check
export function checkAuth() {
  onAuthStateChanged(auth, async (user) => {
    const isLoginPage = window.location.pathname.includes('login.html');
    
    if (user) {
      // Contas anônimas pertencem aos dispositivos (quiosque/agente), nunca ao painel
      if (user.isAnonymous || !user.email) {
        bloquearAcesso('Esta conta não tem acesso ao painel.');
        if (authReadyResolver) { authReadyResolver(); authReadyResolver = null; }
        return;
      }
      if (isLoginPage) {
        window.location.href = destinoAposLogin();
      }

      try {
        const profile = await createOrUpdateUserDoc(user);
        currentUserProfile = profile;
        window.currentUserProfile = profile;
        window.isAdminUser = profile.role === 'admin';
        window.isActiveUser = profile.isActive === true;
        applyUserPermissions(profile);
        // Páginas que desenham botões conforme permissão redesenham ao receber o perfil
        // (os dados do Firestore podem chegar antes do perfil e os botões saíam "sem permissão").
        window.dispatchEvent(new Event('perfil-carregado'));
      } catch (error) {
        if (error instanceof AcessoPendente) {
          bloquearAcesso(error.message);
        } else {
          // Falha fechada: sem perfil confirmado, não mostra o painel
          console.error('Erro ao carregar perfil do usuário:', error);
          bloquearAcesso('Não foi possível confirmar seu acesso ao painel. Tente novamente ou fale com a TI.');
        }
        if (authReadyResolver) { authReadyResolver(); authReadyResolver = null; }
        return;
      }

      updateUserInfo(user);
    } else {
      if (!isLoginPage) {
        guardarDestino();
        window.location.href = 'login.html';
      }
    }

    if (authReadyResolver) {
      authReadyResolver();
      authReadyResolver = null;
    }
  });
}

// 3. Handle Logout
export async function logout() {
  try {
    await signOut(auth);
    window.location.href = 'login.html';
  } catch (error) {
    console.error("Erro ao sair:", error);
  }
}

// 4. Update UI with user info
function updateUserInfo(user) {
  const userNameEl = document.querySelector('.user-name');
  const userAvatarEl = document.querySelector('.user-avatar');
  const displayName = normalizeDisplayName(user);

  if (userNameEl) {
    userNameEl.textContent = displayName;
  }
  if (userAvatarEl) {
    userAvatarEl.textContent = displayName.charAt(0).toUpperCase();
  }
}

// 5. Profile Update Logic
export async function handleProfileUpdate(newName) {
  const user = auth.currentUser;
  if (!user) return;

  try {
    await updateProfile(user, { displayName: newName });
    if (window.currentUserProfile) {
      await setDoc(doc(db, 'usuarios', user.uid), {
        displayName: newName,
        updatedAt: serverTimestamp()
      }, { merge: true });
      window.currentUserProfile.displayName = newName;
      applyUserPermissions(window.currentUserProfile);
    }
    updateUserInfo({ ...user, displayName: newName });
    if (window.showToast) window.showToast("Perfil atualizado com sucesso!", "success");
    closeProfileModal();
  } catch (error) {
    console.error("Erro ao atualizar perfil:", error);
    if (window.showToast) window.showToast("Erro ao atualizar perfil.", "error");
  }
}

function openProfileModal() {
  const modal = document.getElementById('profileModal');
  const input = document.getElementById('profileNameInput');
  if (modal && auth.currentUser) {
    input.value = auth.currentUser.displayName || "";
    modal.classList.add('open');
  }
}

function closeProfileModal() {
  const modal = document.getElementById('profileModal');
  if (modal) modal.classList.remove('open');
}

// Global Exports
window.logout = logout;
window.openProfileModal = openProfileModal;
window.closeProfileModal = closeProfileModal;
window.handleProfileUpdate = () => {
  const newName = document.getElementById('profileNameInput').value;
  handleProfileUpdate(newName);
};

// Auto-run check on module load
if (!window.location.pathname.includes('login.html')) {
  checkAuth();
}
