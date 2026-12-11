import { esc, jsArg } from './utils.js';
import { db, auth } from './firebase-config.js';
import {
  collection,
  onSnapshot,
  doc,
  setDoc,
  getDoc,
  updateDoc,
  serverTimestamp
} from "https://www.gstatic.com/firebasejs/11.7.1/firebase-firestore.js";

const searchInput = document.getElementById('searchInput');
const filterRole = document.getElementById('filterRole');
const filterStatus = document.getElementById('filterStatus');
const usersTableBody = document.getElementById('usersTableBody');
const userCount = document.getElementById('userCount'); 

// Modal de criação
const modalOverlay = document.getElementById('modalOverlay');
const userForm = document.getElementById('userForm');
const btnNovoUsuario = document.getElementById('btnNovoUsuario');
const modalClose = document.getElementById('modalClose');
const btnCancelar = document.getElementById('btnCancelar');

let usersData = [];

// Mesmo critério de liberado() em firestore.rules (e-mail conferido no login, em auth.js):
// só conta como ativo com isActive E liberado_v2 explicitamente true.
function estaAtivo(user) {
  return user.isActive === true && user.liberado_v2 === true;
}

// Linha do próprio admin logado: compara o ID DO DOCUMENTO com o uid do Auth
// (o campo `uid` dentro do documento é só informativo e pode estar errado).
function ehProprio(user) {
  return !!auth.currentUser && user.id === auth.currentUser.uid;
}

function formatTimestamp(value) {
  if (!value) return '—';
  if (value.toDate) value = value.toDate();
  const dt = new Date(value);
  return dt.toLocaleDateString('pt-BR') + ' ' + dt.toLocaleTimeString('pt-BR', { hour: '2-digit', minute: '2-digit' });
}

function createRoleOptions(currentRole, isSelf) {
  const options = ['user', 'admin'];
  return options.map(role => {
    const selected = role === currentRole ? 'selected' : '';
    const disabled = (isSelf && role !== 'admin') ? 'disabled' : '';
    return `<option value="${role}" ${selected} ${disabled}>${role === 'admin' ? 'Administrador' : 'Usuário'}</option>`;
  }).join('');
}

function renderTable() {
  const term = searchInput.value.trim().toLowerCase();
  const roleFilter = filterRole.value;
  const statusFilter = filterStatus.value;

  const filtered = usersData.filter(user => {
    const matchesTerm = !term ||
      (user.displayName || '').toLowerCase().includes(term) ||
      (user.email || '').toLowerCase().includes(term);
    const matchesRole = !roleFilter || user.role === roleFilter;
    const matchesStatus = !statusFilter || (estaAtivo(user) ? 'active' : 'inactive') === statusFilter;
    return matchesTerm && matchesRole && matchesStatus;
  });

  userCount.textContent = filtered.length;

  if (!filtered.length) {
    usersTableBody.innerHTML = `
      <tr><td colspan="8">
        <div class="empty-state">
          <i class="fa-solid fa-user-slash"></i>
          <h3>Nenhum usuário encontrado</h3>
          <p>Ajuste os filtros ou espere o cadastro de novos usuários.</p>
        </div>
      </td></tr>`;
    return;
  }

  usersTableBody.innerHTML = filtered.map(user => {
    const isSelf = ehProprio(user);
    // Perfil antigo marcado isActive:true sem liberado_v2 (auto-cadastro das regras antigas):
    // aparece como INATIVO; ligar o switch grava liberado_v2:true (conferir antes: checklist).
    const pendenteV2 = user.isActive === true && user.liberado_v2 !== true;
    const semEmail = !user.emailLower;
    return `
      <tr>
        <td>${esc(user.displayName || '—')}</td>
        <td>${esc(user.email || '—')}${semEmail ? ' <span class="badge badge-danger" title="Sem emailLower: este perfil não consegue entrar. Confira a conta no console (Authentication).">sem e-mail</span>' : ''}${pendenteV2 ? ' <span class="badge badge-warning" title="Perfil antigo: isActive:true sem liberado_v2. Confira a conta antes de ativar.">conferir</span>' : ''}</td>
        <td>${user.role === 'admin' ? '<span class="badge badge-accent">Administrador</span>' : '<span class="badge badge-muted">Usuário</span>'}</td>
        <td>
          <label class="switch">
            <input type="checkbox" ${estaAtivo(user) ? 'checked' : ''} ${isSelf ? 'disabled' : ''} onchange="updateUserField(${jsArg(user.id)}, 'isActive', this.checked)">
            <span class="slider"></span>
          </label>
        </td>
        <td>
          <label class="switch">
            <input type="checkbox" ${user.canMove ? 'checked' : ''} onchange="updateUserField(${jsArg(user.id)}, 'canMove', this.checked)">
            <span class="slider"></span>
          </label>
        </td>
        <td>
          <label class="switch">
            <input type="checkbox" ${user.canEditAssets ? 'checked' : ''} onchange="updateUserField(${jsArg(user.id)}, 'canEditAssets', this.checked)">
            <span class="slider"></span>
          </label>
        </td>
        <td>${formatTimestamp(user.lastSignIn) || '—'}</td>
        <td>
          <select onchange="changeUserRole(${jsArg(user.id)}, this.value)" ${isSelf ? 'disabled' : ''}>
            ${createRoleOptions(user.role || 'user', isSelf)}
          </select>
        </td>
      </tr>`;
  }).join('');
}

async function updateUserField(userId, field, value) {
  try {
    const dados = { [field]: value === true, updatedAt: serverTimestamp() };
    // Ativar = liberar na v2 também (sem liberado_v2 as regras tratam como inativo)
    if (field === 'isActive' && value === true) dados.liberado_v2 = true;
    await updateDoc(doc(db, 'usuarios', userId), dados);
    showToast('Permissão atualizada.');
  } catch (error) {
    console.error('Erro ao atualizar usuário:', error);
    showToast('Erro ao salvar alteração.', 'error');
  }
}

async function changeUserRole(userId, newRole) {
  try {
    if (auth.currentUser && userId === auth.currentUser.uid && newRole !== 'admin') {
      showToast('Você não pode remover seu próprio acesso de administrador.', 'warning');
      renderTable();
      return;
    }

    await updateDoc(doc(db, 'usuarios', userId), {
      role: newRole === 'admin' ? 'admin' : 'user',
      updatedAt: serverTimestamp()
    });
    showToast('Função do usuário atualizada.');
  } catch (error) {
    console.error('Erro ao mudar função do usuário:', error);
    showToast('Erro ao alterar função.', 'error');
    renderTable();
  }
}

window.updateUserField = updateUserField;
window.changeUserRole = changeUserRole;

function bindFilters() {
  searchInput.addEventListener('input', renderTable);
  filterRole.addEventListener('change', renderTable);
  filterStatus.addEventListener('change', renderTable);
  btnNovoUsuario.addEventListener('click', openUserModal);
}

function initPage() {
  if (!window.isAdminUser) {
    alert('Apenas administradores podem acessar o painel de usuários.');
    window.location.href = 'index.html';
    return;
  }

  // Sem orderBy: orderBy('displayName') esconderia perfis SEM displayName (justamente
  // os suspeitos que a TI precisa ver para apagar/desativar). Ordena no cliente.
  onSnapshot(collection(db, 'usuarios'), (snap) => {
    usersData = snap.docs.map(doc => ({ ...doc.data(), id: doc.id }))
      .sort((a, b) => String(a.displayName || a.email || a.id).localeCompare(String(b.displayName || b.email || b.id)));
    renderTable();
  }, (err) => {
    console.error('Erro ao carregar usuários:', err);
    showToast('Erro ao carregar usuários.', 'error');
  });
}

function openUserModal() {
  userForm.reset();
  modalOverlay.classList.add('open');
}

function closeUserModal() {
  modalOverlay.classList.remove('open');
}

modalClose.addEventListener('click', closeUserModal);
btnCancelar.addEventListener('click', closeUserModal);
modalOverlay.addEventListener('click', (e) => {
  if (e.target === modalOverlay) closeUserModal();
});

userForm.addEventListener('submit', async (e) => {
  e.preventDefault();
  const btnSalvar = document.getElementById('btnSalvar');
  
  const uid = document.getElementById('fUID').value.trim();
  const email = document.getElementById('fEmail').value.trim();
  const displayName = document.getElementById('fNome').value.trim().slice(0, 120);
  const role = document.getElementById('fRole').value === 'admin' ? 'admin' : 'user';

  if (!uid || !email || !displayName) {
    showToast('Preencha os campos UID, E-mail e Nome.', 'warning');
    return;
  }
  // UID do Firebase Auth (o código que a tela "aguarda liberação" mostra). Sem '/', espaços etc.
  if (!/^[A-Za-z0-9_-]{1,128}$/.test(uid)) {
    showToast('UID inválido: copie exatamente o código mostrado ao usuário.', 'warning');
    return;
  }

  btnSalvar.disabled = true;
  btnSalvar.innerHTML = '<i class="fa-solid fa-spinner fa-spin"></i> Cadastrando...';

  try {
    const userRef = doc(db, 'usuarios', uid);
    const userDoc = await getDoc(userRef);

    if (userDoc.exists()) {
      throw new Error("Este usuário (UID) já está cadastrado no sistema.");
    }

    const newUserDoc = {
      uid: uid,
      email,
      emailLower: email.toLowerCase(),   // precisa ser o e-mail da conta: liberado() confere com o token
      displayName,
      role,
      isActive: true,    // explícito: as regras tratam isActive ausente como INATIVO
      liberado_v2: true, // cadastrado pelo admin na v2 (liberado() nas regras)
      canMove: true,
      canEditAssets: role === 'admin',
      createdAt: serverTimestamp(),
      updatedAt: serverTimestamp(),
      lastSignIn: null
    };

    await setDoc(userRef, newUserDoc);
    showToast('Usuário cadastrado no sistema com sucesso!');
    closeUserModal();

  } catch (error) {
    console.error("Erro ao cadastrar usuário:", error);
    showToast(`Erro: ${error.message}`, 'error');
  } finally {
    btnSalvar.disabled = false;
    btnSalvar.innerHTML = '<i class="fa-solid fa-user-plus"></i> Cadastrar Usuário';
  }
});

window.authReady.then(() => {
  bindFilters();
  initPage();
});
