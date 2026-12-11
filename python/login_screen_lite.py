import tkinter as tk
from tkinter import messagebox
import requests
import socket
import json
import ctypes
import subprocess
import re
import time
from datetime import datetime, timezone
from getmac import get_mac_address
import os
import sys
import threading

# ============================================================
# CONFIGURAÇÕES E VERSÃO (LITE)
# ============================================================
VERSION_LITE = "1.0.1"

# Otimização: Define prioridade baixa para o processo (0x00004000 = BELOW_NORMAL_PRIORITY_CLASS)
try:
    ctypes.windll.kernel32.SetPriorityClass(ctypes.windll.kernel32.GetCurrentProcess(), 0x00004000)
except: pass

# --- CONFIGURAÇÃO ---
FIREBASE_API_KEY = None # Será carregada do config.json
BASE_URL = "https://firestore.googleapis.com/v1/projects/gestao-ti-bd/databases/(default)/documents"

# Sessão persistente para economia de recursos
http = requests.Session()

# ============================================================
# FUNÇÕES UTILITÁRIAS — MAC ROBUSTO E VERIFICAÇÃO DE REDE
# ============================================================

def _is_valid_mac(mac):
    """Verifica se o MAC não é nulo, zerado ou inválido."""
    if not mac:
        return False
    mac_clean = mac.upper().replace("-", ":").strip()
    return bool(re.match(r'^([0-9A-F]{2}:){5}[0-9A-F]{2}$', mac_clean)) \
           and mac_clean not in ("00:00:00:00:00:00", "FF:FF:FF:FF:FF:FF")

def _normalize_mac(mac):
    """Normaliza separadores para dois-pontos e uppercase."""
    return mac.upper().replace("-", ":")

def _get_mac_via_getmac():
    try:
        mac = get_mac_address()
        if mac and _is_valid_mac(mac):
            return _normalize_mac(mac)
    except:
        pass
    return None

def _get_mac_via_wmi():
    """Obtém MAC via WMI — funciona offline (inclui Windows 7)."""
    try:
        import wmi
        c = wmi.WMI()
        for nic in c.Win32_NetworkAdapterConfiguration(IPEnabled=True):
            if nic.MACAddress and _is_valid_mac(nic.MACAddress):
                return _normalize_mac(nic.MACAddress)
        for nic in c.Win32_NetworkAdapterConfiguration():
            if nic.MACAddress and _is_valid_mac(nic.MACAddress):
                return _normalize_mac(nic.MACAddress)
    except:
        pass
    return None

def _get_mac_via_getmac_cmd():
    """Obtém MAC via comando 'getmac /fo csv /nh'."""
    try:
        result = subprocess.check_output(
            ["getmac", "/fo", "csv", "/nh"],
            stderr=subprocess.DEVNULL, timeout=5
        ).decode(errors="ignore")
        for line in result.strip().splitlines():
            parts = line.replace('"', '').split(",")
            if len(parts) >= 1:
                mac_candidate = _normalize_mac(parts[0].strip())
                if _is_valid_mac(mac_candidate):
                    return mac_candidate
    except:
        pass
    return None

def _get_mac_via_ipconfig():
    """Obtém MAC via ipconfig /all — último recurso."""
    try:
        result = subprocess.check_output(
            ["ipconfig", "/all"],
            stderr=subprocess.DEVNULL, timeout=5
        ).decode(errors="ignore", encoding="cp850")
        matches = re.findall(
            r'[0-9A-Fa-f]{2}[\-][0-9A-Fa-f]{2}[\-][0-9A-Fa-f]{2}[\-][0-9A-Fa-f]{2}[\-][0-9A-Fa-f]{2}[\-][0-9A-Fa-f]{2}',
            result
        )
        for mac_candidate in matches:
            mac_candidate = _normalize_mac(mac_candidate)
            if _is_valid_mac(mac_candidate):
                return mac_candidate
    except:
        pass
def get_config_path(filename):
    if getattr(sys, 'frozen', False):
        dir_path = os.path.dirname(sys.executable)
    else:
        dir_path = os.path.dirname(os.path.abspath(__file__))
    return os.path.join(dir_path, filename)

def get_mac_robusto():
    """
    Obtém o MAC real usando múltiplos métodos.
    Funciona mesmo sem internet ativa (offline).
    Ordem: getmac lib → WMI → getmac cmd → ipconfig
    """
    for metodo in (_get_mac_via_getmac, _get_mac_via_wmi,
                   _get_mac_via_getmac_cmd, _get_mac_via_ipconfig):
        mac = metodo()
        if mac:
            return mac
    return "MAC-DESCONHECIDO"

def _load_saved_mac():
    """Tenta carregar último MAC salvo em device_config.json (se existir)."""
    try:
        cfg_path = get_config_path("device_config.json")
        if os.path.exists(cfg_path):
            with open(cfg_path, 'r') as f:
                data = json.load(f)
                mac = data.get('mac')
                if mac and _is_valid_mac(mac):
                    return _normalize_mac(mac)
    except:
        pass
    return None

def verificar_internet(timeout=5):
    """Verifica se há conexão estável (sem depender de HTTP)."""
    hosts = [("8.8.8.8", 53), ("1.1.1.1", 53), ("8.8.4.4", 53)]
    for host, port in hosts:
        try:
            sock = socket.create_connection((host, port), timeout=timeout)
            sock.close()
            return True
        except:
            continue
    return False

class LoginScreenLite(tk.Tk):
    def __init__(self):
        super().__init__()
        self.title("Inventário TI - Lite")

        # Modo Kiosk (Tela Cheia)
        self.attributes("-fullscreen", True)
        self.attributes("-topmost", True)
        # self.overrideredirect(True) # Comentado para garantir que a janela apareça no Win7

        self.configure(bg="#1e293b")

        # Captura MAC e hostname ANTES de qualquer checagem de rede
        # usando método robusto que funciona mesmo offline
        self.mac = get_mac_robusto()
        # Se o adaptador retornou um MAC inválido (ex.: 00:00:..), tentar usar último MAC salvo
        if not _is_valid_mac(self.mac):
            saved = _load_saved_mac()
            if saved:
                self.mac = saved
        self.hostname = socket.gethostname()
        self.equipamento_id = None
        self.logged_user = None
        self.logged_setor = None
        self._aguardando_internet = True

        # Rota de fuga secreta
        self.secret_clicks = 0

        # Contador de falhas de rede
        self.network_failures = 0

        # Exibe tela de espera de conexão
        self._setup_splash_aguardando()

        # Inicia verificação de internet e atualização em background
        threading.Thread(target=self.check_for_updates, daemon=True).start()
        threading.Thread(target=self._aguardar_internet_estavel, daemon=True).start()

    def _setup_splash_aguardando(self):
        """Exibe tela de verificação rápida de conexão."""
        self._splash = tk.Frame(self, bg="#1e293b")
        self._splash.place(relx=0.5, rely=0.5, anchor="center")

        card = tk.Frame(self._splash, bg="#ffffff", padx=2, pady=2)
        card.pack()

        header = tk.Frame(card, bg="#f59e0b", height=80, width=400)
        header.pack_propagate(False)
        header.pack(fill="x")
        tk.Label(header, text="ACESSO TI", font=("Arial", 14, "bold"),
                 fg="#1e293b", bg="#f59e0b").pack(pady=25)

        body = tk.Frame(card, bg="#ffffff", padx=40, pady=30)
        body.pack(fill="both")

        tk.Label(body, text="Verificando conexão...",
                 font=("Arial", 10), fg="#64748b", bg="#ffffff").pack(pady=(0, 10))

        tk.Label(body, text=f"PC: {self.hostname} | MAC: {self.mac}",
                 font=("Arial", 8), fg="#94a3b8", bg="#ffffff").pack(pady=(15, 0))

    def _aguardar_internet_estavel(self):
        """
        Faz uma verificação rápida de internet (máx. 5s).
        - Com internet: inicia normalmente (online).
        - Sem internet: inicia imediatamente em modo offline.
        """
        tem_internet = verificar_internet(timeout=5)

        if tem_internet and not _is_valid_mac(self.mac):
            self.mac = get_mac_robusto()
            
        self.after(0, lambda: self._iniciar_app_principal(online=tem_internet))

    def _iniciar_app_principal(self, online=True):
        """Remove splash e monta UI principal — online ou offline."""
        self._aguardando_internet = False
        if hasattr(self, '_splash'):
            self._splash.destroy()
        self.setup_ui()
        
        if online:
            threading.Thread(target=self.check_device_registration, daemon=True).start()
        else:
            self.btn_acessar.config(state="normal", text="LIBERAR (OFFLINE)", bg="#f59e0b")

    def setup_ui(self):
        # Centralizador
        self.main_container = tk.Frame(self, bg="#1e293b")
        self.main_container.place(relx=0.5, rely=0.5, anchor="center")

        # Card de Login
        card = tk.Frame(self.main_container, bg="#ffffff", padx=2, pady=2)
        card.pack()

        # Header (Área da Rota de Fuga)
        header = tk.Frame(card, bg="#1e293b", height=80, width=400)
        header.pack_propagate(False)
        header.pack(fill="x")
        
        lbl_logo = tk.Label(header, text="ACESSO TI", font=("Arial", 16, "bold"), fg="#ffffff", bg="#1e293b")
        lbl_logo.pack(pady=15)
        
        # Bind da rota de fuga (Botão Direito no Header)
        header.bind("<Button-3>", self.handle_secret_exit)
        lbl_logo.bind("<Button-3>", self.handle_secret_exit)

        # Body
        body = tk.Frame(card, bg="#ffffff", padx=40, pady=30)
        body.pack(fill="both")

        tk.Label(body, text="Identifique-se para liberar o uso", font=("Arial", 10), fg="#64748b", bg="#ffffff").pack(pady=(0, 20))

        # Nome
        tk.Label(body, text="Nome Completo", font=("Arial", 9, "bold"), fg="#475569", bg="#f8fafc").pack(anchor="w")
        self.entry_nome = tk.Entry(body, font=("Arial", 11), bd=1, relief="solid")
        self.entry_nome.pack(fill="x", pady=(5, 15), ipady=5)

        # Setor
        tk.Label(body, text="Setor / Departamento", font=("Arial", 9, "bold"), fg="#475569", bg="#f8fafc").pack(anchor="w")
        self.entry_setor = tk.Entry(body, font=("Arial", 11), bd=1, relief="solid")
        self.entry_setor.pack(fill="x", pady=(5, 20), ipady=5)

        # Botão
        self.btn_acessar = tk.Button(body, text="VERIFICANDO CONEXÃO...", font=("Arial", 10, "bold"), 
                                     bg="#6366f1", fg="white", bd=0, cursor="hand2", 
                                     command=self.handle_login, state="disabled")
        self.btn_acessar.pack(fill="x", ipady=10)

        # Footer info
        tk.Label(body, text=f"PC: {self.hostname} | MAC: {self.mac}", font=("Arial", 8), fg="#94a3b8", bg="#f8fafc").pack(side="bottom", pady=10)

    def check_device_registration(self):
        try:
            config_path = get_config_path("device_config.json")
            device_id = None
            
            # 1. Tentar ler do arquivo de configuracao local
            if os.path.exists(config_path):
                try:
                    with open(config_path, "r") as f:
                        cfg_data = json.load(f)
                        device_id = cfg_data.get("equipamento_id")
                except:
                    pass
            
            doc = None
            
            # 2. Se temos o ID local, buscar direto no Firestore
            if device_id:
                try:
                    url = f"{BASE_URL}/equipamentos/{device_id}?key={FIREBASE_API_KEY}"
                    response = http.get(url, timeout=5)
                    if response.status_code == 200:
                        doc = response.json()
                    elif response.status_code == 404:
                        device_id = None
                    else:
                        response.raise_for_status()
                except Exception as e:
                    if hasattr(e, 'response') and e.response is not None and e.response.status_code == 404:
                        device_id = None
                    else:
                        raise e
            
            # 3. Se nao encontrou pelo ID local, buscar por MAC
            if not doc:
                url_query = f"{BASE_URL}:runQuery?key={FIREBASE_API_KEY}"
                query = {
                    "structuredQuery": {
                        "from": [{"collectionId": "equipamentos"}],
                        "where": {
                            "fieldFilter": {
                                "field": {"fieldPath": "mac_address"},
                                "op": "EQUAL",
                                "value": {"stringValue": self.mac}
                            }
                        },
                        "limit": 1
                    }
                }
                response = http.post(url_query, json=query, timeout=5)
                if response.status_code == 200:
                    results = response.json()
                    if results and 'document' in results[0]:
                        doc = results[0]['document']
                else:
                    print(f"Erro ao buscar MAC no Firestore (HTTP {response.status_code}): {response.text}")
                    response.raise_for_status()
            
            # 4. Se nao encontrou por MAC, buscar por Hostname (nome_pc)
            if not doc:
                url_query = f"{BASE_URL}:runQuery?key={FIREBASE_API_KEY}"
                query = {
                    "structuredQuery": {
                        "from": [{"collectionId": "equipamentos"}],
                        "where": {
                            "fieldFilter": {
                                "field": {"fieldPath": "nome_pc"},
                                "op": "EQUAL",
                                "value": {"stringValue": self.hostname}
                            }
                        },
                        "limit": 1
                    }
                }
                response = http.post(url_query, json=query, timeout=5)
                if response.status_code == 200:
                    results = response.json()
                    if results and 'document' in results[0]:
                        doc = results[0]['document']
                        # Se achou por Hostname, vamos atualizar o mac_address no Firestore
                        temp_id = doc['name'].split('/')[-1]
                        try:
                            now = datetime.now(timezone.utc).isoformat().replace('+00:00', 'Z')
                            update_url = f"{BASE_URL}/equipamentos/{temp_id}?updateMask.fieldPaths=mac_address&updateMask.fieldPaths=data_atualizacao&key={FIREBASE_API_KEY}"
                            patch_resp = http.patch(update_url, json={"fields": {"mac_address": {"stringValue": self.mac}, "data_atualizacao": {"timestampValue": now}}}, timeout=5)
                            patch_resp.raise_for_status()
                        except Exception as patch_err:
                            print(f"Erro ao atualizar MAC por Hostname: {patch_err}")
                else:
                    print(f"Erro ao buscar Hostname no Firestore (HTTP {response.status_code}): {response.text}")
                    response.raise_for_status()
            
            # 5. Processar o documento encontrado
            if doc:
                self.equipamento_id = doc['name'].split('/')[-1]
                
                # Salvar localmente o ID correto
                try:
                    with open(config_path, "w") as f:
                        json.dump({"equipamento_id": self.equipamento_id, "mac": self.mac}, f)
                except:
                    pass
                
                self.after(0, lambda: self.btn_acessar.config(state="normal", text="LIBERAR COMPUTADOR"))
            else:
                # Nao encontrado em nenhum fallback -> Auto-cadastro
                self._auto_register()
                
        except Exception as e:
            self.after(0, lambda: self.btn_acessar.config(state="normal", text="LIBERAR (OFFLINE)", bg="#f59e0b"))

    def _auto_register(self):
        try:
            now = datetime.now(timezone.utc).isoformat().replace('+00:00', 'Z')
            url = f"{BASE_URL}/equipamentos?key={FIREBASE_API_KEY}"
            payload = {"fields": {
                "nome": {"stringValue": f"LITE: {self.hostname}"},
                "marca": {"stringValue": "AUTO-DETECT (LITE)"},
                "mac_address": {"stringValue": self.mac},
                "nome_pc": {"stringValue": self.hostname},
                "status": {"stringValue": "Em Estoque"},
                "data_cadastro": {"timestampValue": now}
            }}
            response = requests.post(url, json=payload, timeout=5)
            response.raise_for_status()
            res_data = response.json()
            if 'name' in res_data:
                self.equipamento_id = res_data['name'].split('/')[-1]
                
                # Salvar localmente o ID correto
                config_path = get_config_path("device_config.json")
                try:
                    with open(config_path, "w") as f:
                        json.dump({"equipamento_id": self.equipamento_id, "mac": self.mac}, f)
                except:
                    pass
                
                # Registra evento de Ativação no Histórico
                try:
                    mov_url = f"{BASE_URL}/movimentacoes?key={FIREBASE_API_KEY}"
                    requests.post(mov_url, json={"fields": {
                        "equipamento_id": {"stringValue": self.equipamento_id},
                        "nome_pc": {"stringValue": self.hostname},
                        "mac_address": {"stringValue": self.mac},
                        "usuario_nome": {"stringValue": "Sistema"},
                        "usuario_setor": {"stringValue": "Auto-Cadastro (Lite)"},
                        "acao": {"stringValue": "ativacao"},
                        "timestamp": {"timestampValue": now},
                        "origem": {"stringValue": "script_lite_win7"}
                    }}, timeout=5)
                except: pass

                self.after(0, lambda: self.btn_acessar.config(state="normal", text="LIBERAR COMPUTADOR"))
        except:
            self.after(0, lambda: self.btn_acessar.config(state="normal", text="LIBERAR (OFFLINE)", bg="#f59e0b"))

    def handle_secret_exit(self, event=None):
        self.secret_clicks += 1
        if self.secret_clicks >= 5:
            self.destroy()

    def handle_login(self):
        nome = self.entry_nome.get().strip()
        setor = self.entry_setor.get().strip()
        if not nome or not setor:
            messagebox.showwarning("Campos Obrigatórios", "Por favor, preencha nome e setor.")
            return

        if self.equipamento_id:
            try:
                now = datetime.now(timezone.utc).isoformat().replace('+00:00', 'Z')
                # Atualiza Equipamento
                update_url = f"{BASE_URL}/equipamentos/{self.equipamento_id}?updateMask.fieldPaths=status&updateMask.fieldPaths=usuario_atual&updateMask.fieldPaths=setor_atual&updateMask.fieldPaths=data_ultima_ativacao&key={FIREBASE_API_KEY}"
                patch_resp = http.patch(update_url, json={"fields": {
                    "status": {"stringValue": "Em Uso"},
                    "usuario_atual": {"stringValue": nome},
                    "setor_atual": {"stringValue": setor},
                    "data_ultima_ativacao": {"timestampValue": now}
                }}, timeout=5)
                patch_resp.raise_for_status()
                
                # Log
                mov_url = f"{BASE_URL}/movimentacoes?key={FIREBASE_API_KEY}"
                post_resp = requests.post(mov_url, json={"fields": {
                    "equipamento_id": {"stringValue": self.equipamento_id},
                    "nome_pc": {"stringValue": self.hostname},
                    "mac_address": {"stringValue": self.mac},
                    "usuario_nome": {"stringValue": nome},
                    "usuario_setor": {"stringValue": setor},
                    "acao": {"stringValue": "login"},
                    "timestamp": {"timestampValue": now},
                    "origem": {"stringValue": "script_lite_win7"}
                }}, timeout=5)
                post_resp.raise_for_status()
                
                messagebox.showinfo("Sucesso", "Acesso liberado! Bom trabalho.")
                
                # Em vez de fechar, esconde e monitora
                self.withdraw()
                self.after(30000, self.monitor_status)
                
            except:
                messagebox.showinfo("Offline", "Login registrado localmente. Bom trabalho!")
                self.withdraw()
                self.after(30000, self.monitor_status)
        else:
            self.destroy()

    def monitor_status(self):
        """Verifica se o status mudou para bloquear o PC novamente (Lite) - Com resiliência de rede"""
        if not self.equipamento_id: return
        try:
            url = f"{BASE_URL}/equipamentos/{self.equipamento_id}?key={FIREBASE_API_KEY}"
            # Timeout aumentado para 15s para conexões lentas
            response = http.get(url, timeout=15)
            
            if response.status_code == 200:
                data = response.json()
                self.network_failures = 0 # Reseta se conectar com sucesso
                
                if 'fields' in data:
                    status = data['fields'].get('status', {}).get('stringValue')
                    if status != "Em Uso":
                        self.after(0, self.deiconify)
                        self.after(0, self.focus_force)
                        self.after(0, lambda: self.attributes("-topmost", True))
                        self.after(0, lambda: self.btn_acessar.config(text="LIBERAR COMPUTADOR", state="normal"))
                        self.after(0, lambda: self.entry_nome.delete(0, tk.END))
                        self.after(0, lambda: self.entry_setor.delete(0, tk.END))
                        return
            else:
                self.network_failures += 1
                
        except Exception:
            self.network_failures += 1
            
        # Continua monitorando se estiver escondido (check a cada 30 segundos)
        self.after(30000, self.monitor_status)

    # ============================================================
    # LÓGICA DE AUTO-UPDATE (LITE)
    # ============================================================
    def check_for_updates(self):
        try:
            # Espera um documento em: configuracoes/versao_lite
            url = f"{BASE_URL}/configuracoes/versao_lite?key={FIREBASE_API_KEY}"
            response = requests.get(url, timeout=10)
            data = response.json()
            
            if 'fields' in data:
                latest_version = data['fields'].get('versao', {}).get('stringValue')
                download_url = data['fields'].get('url_download', {}).get('stringValue')
                
                if latest_version and latest_version != VERSION_LITE and download_url:
                    self.perform_update(download_url)
        except: pass

    def perform_update(self, url):
        try:
            current_exe = sys.executable
            temp_exe = current_exe + ".new"
            
            response = requests.get(url, stream=True, timeout=30)
            with open(temp_exe, 'wb') as f:
                for chunk in response.iter_content(chunk_size=8192):
                    if chunk: f.write(chunk)
            
            bat_content = f'''@echo off
timeout /t 3 /nobreak > nul
del "{current_exe}"
move "{temp_exe}" "{current_exe}"
start "" "{current_exe}"
del "%~f0"
'''
            bat_path = os.path.join(os.path.dirname(current_exe), "update_lite.bat")
            with open(bat_path, "w") as f:
                f.write(bat_content)
            
            subprocess.Popen([bat_path], shell=True)
            self.after(0, self.destroy)
        except: pass

if __name__ == "__main__":
    api_key = None
    # Tenta ler a key de um arquivo se existir
    if os.path.exists("config.json"):
        with open("config.json", "r") as f:
            cfg = json.load(f)
            api_key = cfg.get("api_key")
    
    if not api_key:
        messagebox.showerror("Erro de Configuração", "A chave de API do Firebase (api_key) não foi encontrada no arquivo config.json.")
    else:
        FIREBASE_API_KEY = api_key
        app = LoginScreenLite()
        app.mainloop()
