import tkinter as tk
import customtkinter as ctk
import requests
import json
import socket
import threading
import os
import ctypes
import subprocess
import re
import time
import hashlib
from getmac import get_mac_address
from datetime import datetime, timezone

# Otimização: Define prioridade baixa para o processo (0x00004000 = BELOW_NORMAL_PRIORITY_CLASS)
try:
    ctypes.windll.kernel32.SetPriorityClass(ctypes.windll.kernel32.GetCurrentProcess(), 0x00004000)
except: pass

import sys

# ============================================================
# CONFIGURAÇÕES E VERSÃO
# ============================================================
VERSION = "1.0.1" # Incremente isso a cada nova versão
FIREBASE_PROJECT_ID = "gestao-ti-bd"
FIREBASE_API_KEY    = "AIzaSyBgscAf7JfiiEwLNC2QC5HMLiWo_lKvMvI"
BASE_URL = f"https://firestore.googleapis.com/v1/projects/{FIREBASE_PROJECT_ID}/databases/(default)/documents"
OFFLINE_FILE = "offline_log.json"
FILA_OFFLINE = "fila_offline.json"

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
    """Tentativa padrão usando a lib getmac."""
    try:
        mac = get_mac_address()
        if mac and _is_valid_mac(mac):
            return _normalize_mac(mac)
    except:
        pass
    return None

def _get_mac_via_wmi():
    """Obtém MAC via WMI (funciona mesmo sem internet ativa)."""
    try:
        import wmi
        c = wmi.WMI()
        for nic in c.Win32_NetworkAdapterConfiguration(IPEnabled=True):
            if nic.MACAddress and _is_valid_mac(nic.MACAddress):
                return _normalize_mac(nic.MACAddress)
        # Segunda tentativa: qualquer NIC com MAC válido
        for nic in c.Win32_NetworkAdapterConfiguration():
            if nic.MACAddress and _is_valid_mac(nic.MACAddress):
                return _normalize_mac(nic.MACAddress)
    except:
        pass
    return None

def _get_mac_via_getmac_cmd():
    """Obtém MAC via comando 'getmac /fo csv /nh' do Windows."""
    try:
        result = subprocess.check_output(
            ["getmac", "/fo", "csv", "/nh"],
            stderr=subprocess.DEVNULL, timeout=5
        ).decode(errors="ignore")
        for line in result.strip().splitlines():
            parts = line.replace('"', '').split(",")
            if len(parts) >= 1:
                mac_candidate = parts[0].strip()
                # getmac separa com hífen, ex: AA-BB-CC-DD-EE-FF
                mac_candidate = _normalize_mac(mac_candidate)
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
    return None

def _salvar_json_atomico(path, dados):
    """Grava JSON num arquivo temporário e troca de uma vez, para não corromper a fila se o app fechar no meio."""
    tmp_path = path + ".tmp"
    with open(tmp_path, "w", encoding="utf-8") as f:
        json.dump(dados, f, ensure_ascii=False, indent=4)
        f.flush()
        os.fsync(f.fileno())
    os.replace(tmp_path, path)

def get_config_path(filename):
    if getattr(sys, 'frozen', False):
        dir_path = os.path.dirname(sys.executable)
    else:
        dir_path = os.path.dirname(os.path.abspath(__file__))
    return os.path.join(dir_path, filename)

def get_mac_robusto():
    """
    Tenta obter o MAC address real do equipamento usando múltiplos métodos,
    garantindo resultado mesmo quando o adaptador de rede está sem internet.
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

def get_pc_info():
    try:
        mac = get_mac_robusto()
        hostname = socket.gethostname().upper()
        return mac, hostname
    except:
        return "MAC-DESCONHECIDO", "PC-UNKNOWN"

def _versao_maior(nova, atual):
    """True se `nova` for maior que `atual` (ex.: '1.0.10' > '1.0.9')."""
    def partes(v):
        return tuple(int(p) if p.isdigit() else 0 for p in re.split(r"[.\-]", v.strip()))
    try:
        return partes(nova) > partes(atual)
    except Exception:
        return False

def verificar_internet(timeout=5):
    """Verifica se há conexão estável com a internet."""
    hosts = [
        ("8.8.8.8", 53),       # Google DNS
        ("1.1.1.1", 53),       # Cloudflare DNS
        ("8.8.4.4", 53),       # Google DNS secundário
    ]
    for host, port in hosts:
        try:
            sock = socket.create_connection((host, port), timeout=timeout)
            sock.close()
            return True
        except:
            continue
    return False

class LoginKiosk(ctk.CTk):
    def __init__(self):
        super().__init__()
        self.title("Sistema de Acesso - Gestão de Ativos")
        self.attributes("-fullscreen", True)
        self.attributes("-topmost", True)
        self.protocol("WM_DELETE_WINDOW", lambda: None)

        ctk.set_appearance_mode("dark")
        ctk.set_default_color_theme("blue")

        # Obtém MAC e hostname ANTES de qualquer checagem de rede
        # usando método robusto que não depende de internet ativa
        self.mac, self.hostname = get_pc_info()
        # Se o adaptador retornou um MAC inválido (ex.: 00:00:..), tentar usar último MAC salvo
        if not _is_valid_mac(self.mac):
            saved = _load_saved_mac()
            if saved:
                self.mac = saved
        self.equipamento_id = None
        self.is_offline_mode = False
        self.logo_clicks = 0
        self._aguardando_internet = True  # Flag: ainda na tela de espera?

        # Dados do usuário anterior para auto-logoff
        self.last_user = None
        self.last_setor = None
        self.last_status = None

        # Contador de falhas de rede
        self.network_failures = 0

        # Dados do usuário atual (para logoff no shutdown)
        self.logged_user = None
        self.logged_setor = None

        # Cadeado (Lock) para evitar concorrência no arquivo fila_offline.json
        self.fila_lock = threading.Lock()

        # Define ícone da janela
        if os.path.exists("app_icon.ico"):
            try: self.iconbitmap("app_icon.ico")
            except: pass

        # Exibe tela de espera enquanto aguarda internet estável
        self._setup_splash_aguardando()

        # Inicia verificação de internet em background
        threading.Thread(target=self._aguardar_internet_estavel, daemon=True).start()

        # Inicializa a Thread de Sincronização em background da Fila Offline
        self.iniciar_thread_sincronizacao()

    def _setup_splash_aguardando(self):
        """Exibe tela de verificação rápida de conexão."""
        self._splash_frame = ctk.CTkFrame(self, width=420, height=260, corner_radius=20)
        self._splash_frame.place(relx=0.5, rely=0.5, anchor="center")

        ctk.CTkLabel(
            self._splash_frame,
            text="💻 ACESSO TI",
            font=("Inter", 24, "bold")
        ).pack(pady=(40, 10))

        self._splash_msg = ctk.CTkLabel(
            self._splash_frame,
            text="Verificando conexão...",
            font=("Inter", 13),
            text_color="gray",
            justify="center"
        )
        self._splash_msg.pack(pady=(0, 20))

        ctk.CTkLabel(
            self._splash_frame,
            text=f"PC: {self.hostname} | MAC: {self.mac}",
            font=("Inter", 10),
            text_color="gray"
        ).pack(side="bottom", pady=15)

    def _aguardar_internet_estavel(self):
        """
        Faz uma verificação rápida de internet (máx. 5s).
        - Com internet: inicia normalmente (online).
        - Sem internet: inicia imediatamente em modo offline.
        O usuário nunca fica bloqueado.
        """
        tem_internet = verificar_internet(timeout=5)

        if tem_internet and not _is_valid_mac(self.mac):
            # Aproveita a conexão para tentar capturar o MAC novamente
            novo_mac, _ = get_pc_info()
            self.mac = novo_mac

        self.after(0, lambda: self._iniciar_app_principal(online=tem_internet))

    def _iniciar_app_principal(self, online=True):
        """Remove splash e monta UI principal — online ou offline."""
        self._aguardando_internet = False

        # Remove tela de verificação
        if hasattr(self, '_splash_frame'):
            self._splash_frame.destroy()

        # Monta UI principal
        self.setup_ui()

        if online:
            # Sincroniza dados offline pendentes
            threading.Thread(target=self.sync_offline_data, daemon=True).start()
            # Verifica atualização
            threading.Thread(target=self.check_for_updates, daemon=True).start()
            # Verifica registro do dispositivo no Firestore
            self.check_registration()
        else:
            # Sem internet: abre direto em modo offline
            self.is_offline_mode = True
            self.enable_offline_mode()

    def setup_ui(self):
        self.main_frame = ctk.CTkFrame(self, width=400, height=500, corner_radius=20)
        self.main_frame.place(relx=0.5, rely=0.5, anchor="center")

        # Label do Logo com evento de clique secreto
        self.title_label = ctk.CTkLabel(self.main_frame, text="💻 ACESSO TI", font=("Inter", 24, "bold"), cursor="hand2")
        self.title_label.pack(pady=(40, 10))
        self.title_label.bind("<Button-1>", self.secret_bypass_click)

        self.subtitle_label = ctk.CTkLabel(self.main_frame, text="Identifique-se para liberar o uso", font=("Inter", 14), text_color="gray")
        self.subtitle_label.pack(pady=(0, 30))

        self.entry_nome = ctk.CTkEntry(self.main_frame, placeholder_text="Nome Completo", width=300, height=45)
        self.entry_nome.pack(pady=10)

        self.entry_setor = ctk.CTkEntry(self.main_frame, placeholder_text="Setor", width=300, height=45)
        self.entry_setor.pack(pady=10)

        self.btn_acessar = ctk.CTkButton(self.main_frame, text="LIBERAR COMPUTADOR", font=("Inter", 14, "bold"), 
                                        width=300, height=50, corner_radius=10, command=self.handle_login)
        self.btn_acessar.pack(pady=(30, 20))

        self.info_label = ctk.CTkLabel(self.main_frame, text=f"PC: {self.hostname} | MAC: {self.mac}", font=("Inter", 10), text_color="gray")
        self.info_label.pack(side="bottom", pady=20)

    def check_registration(self):
        self.btn_acessar.configure(state="disabled", text="VERIFICANDO CONEXÃO...")
        threading.Thread(target=self._query_mac_with_fallback, daemon=True).start()

    def _query_mac_with_fallback(self):
        try:
            config_path = get_config_path("device_config.json")
            device_id = None
            
            # 1. Tentar ler do arquivo de configuracao local
            if os.path.exists(config_path):
                try:
                        with open(config_path, "r") as f:
                            cfg_data = json.load(f)
                            device_id = cfg_data.get("equipamento_id")
                            if device_id:
                                self.equipamento_id = device_id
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
                payload = {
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
                response = http.post(url_query, json=payload, timeout=5)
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
                payload = {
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
                response = http.post(url_query, json=payload, timeout=5)
                if response.status_code == 200:
                    results = response.json()
                    if results and 'document' in results[0]:
                        doc = results[0]['document']
                        # Se achou por Hostname, vamos atualizar o mac_address no Firestore
                        temp_id = doc['name'].split('/')[-1]
                        try:
                            now = datetime.utcnow().isoformat() + "Z"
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
                fields = doc.get('fields', {})
                
                # Salvar localmente o ID correto
                try:
                    with open(config_path, "w") as f:
                        json.dump({"equipamento_id": self.equipamento_id, "mac": self.mac}, f)
                except:
                    pass
                
                # Armazena estado atual para auto-logoff
                self.last_user = fields.get('usuario_atual', {}).get('stringValue')
                self.last_setor = fields.get('setor_atual', {}).get('stringValue')
                self.last_status = fields.get('status', {}).get('stringValue')
                
                self.after(0, lambda: self.btn_acessar.configure(state="normal", text="LIBERAR COMPUTADOR"))
            else:
                # Nao encontrado em nenhum fallback -> Auto-cadastro
                self._auto_register()
                
        except Exception:
            # FALHA DE CONEXÃO -> ENTRAR EM MODO OFFLINE
            self.is_offline_mode = True
            self.after(0, self.enable_offline_mode)

    def enable_offline_mode(self):
        self.title_label.configure(text="💻 ACESSO OFFLINE", text_color="#f59e0b")
        self.subtitle_label.configure(text="Sem internet. Seus dados serão\nsincronizados depois.", text_color="#f59e0b")
        self.btn_acessar.configure(state="normal", text="LIBERAR (OFFLINE)", fg_color="#f59e0b", hover_color="#d97706")

    def _auto_register(self):
        try:
            now = datetime.utcnow().isoformat() + "Z"
            url = f"{BASE_URL}/equipamentos?key={FIREBASE_API_KEY}"
            payload = {"fields": {"nome": {"stringValue": f"NOVO: {self.hostname}"}, "marca": {"stringValue": "AUTO-DETECT"}, "mac_address": {"stringValue": self.mac}, "nome_pc": {"stringValue": self.hostname}, "status": {"stringValue": "Em Estoque"}, "data_cadastro": {"timestampValue": now}}}
            response = http.post(url, json=payload, timeout=5)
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
                        "usuario_setor": {"stringValue": "Auto-Cadastro"},
                        "acao": {"stringValue": "ativacao"},
                        "timestamp": {"timestampValue": now},
                        "origem": {"stringValue": "script_desktop"}
                    }}, timeout=5)
                except: pass
                
                self.after(0, lambda: self.btn_acessar.configure(state="normal", text="LIBERAR COMPUTADOR"))
        except Exception:
            self.is_offline_mode = True
            self.after(0, self.enable_offline_mode)

    def handle_login(self):
        nome = self.entry_nome.get().strip()
        setor = self.entry_setor.get().strip()
        if not nome or not setor: return

        if self.is_offline_mode:
            now = datetime.utcnow().isoformat() + "Z"
            dados_equipamento = {
                "fields": {
                    "status": {"stringValue": "Em Uso"},
                    "usuario_atual": {"stringValue": nome},
                    "setor_atual": {"stringValue": setor},
                    "data_ultima_ativacao": {"timestampValue": now},
                    "mac_address": {"stringValue": self.mac},
                    "nome": {"stringValue": f"NOVO: {self.hostname}"}
                }
            }
            dados_movimentacao = {
                "fields": {
                    "equipamento_id": {"stringValue": self.equipamento_id or ""},
                    "nome_pc": {"stringValue": self.hostname},
                    "mac_address": {"stringValue": self.mac},
                    "usuario_nome": {"stringValue": nome},
                    "usuario_setor": {"stringValue": setor},
                    "acao": {"stringValue": "login"},
                    "timestamp": {"timestampValue": now},
                    "origem": {"stringValue": "script_desktop"}
                }
            }
            self.adicionar_fila_offline(dados_equipamento, dados_movimentacao)
            self.release_pc()
        else:
            self.btn_acessar.configure(state="disabled", text="CONECTANDO...")
            threading.Thread(target=self._perform_online_login, args=(nome, setor), daemon=True).start()

    def _perform_online_login(self, nome, setor):
        now = datetime.utcnow().isoformat() + "Z"
        
        # 1. Finalizar sessão anterior se outro usuário estava logado (se houver rede)
        if self.last_status == "Em Uso" and self.last_user and self.last_user != nome:
            try:
                mov_url = f"{BASE_URL}/movimentacoes?key={FIREBASE_API_KEY}"
                requests.post(mov_url, json={"fields": {
                    "equipamento_id": {"stringValue": self.equipamento_id},
                    "nome_pc": {"stringValue": self.hostname},
                    "mac_address": {"stringValue": self.mac},
                    "usuario_nome": {"stringValue": self.last_user},
                    "usuario_setor": {"stringValue": self.last_setor or "N/A"},
                    "acao": {"stringValue": "logoff"},
                    "timestamp": {"timestampValue": now},
                    "origem": {"stringValue": "auto_logoff_on_login"}
                }}, timeout=5)
            except: pass

        # 2. Prepara os dados exatos exigidos pelas regras do Firestore
        dados_equipamento = {
            "fields": {
                "status": {"stringValue": "Em Uso"},
                "usuario_atual": {"stringValue": nome},
                "setor_atual": {"stringValue": setor},
                "data_ultima_ativacao": {"timestampValue": now},
                "mac_address": {"stringValue": self.mac},
                "nome": {"stringValue": f"NOVO: {self.hostname}"}
            }
        }
        
        dados_movimentacao = {
            "fields": {
                "equipamento_id": {"stringValue": self.equipamento_id or ""},
                "nome_pc": {"stringValue": self.hostname},
                "mac_address": {"stringValue": self.mac},
                "usuario_nome": {"stringValue": nome},
                "usuario_setor": {"stringValue": setor},
                "acao": {"stringValue": "login"},
                "timestamp": {"timestampValue": now},
                "origem": {"stringValue": "script_desktop"}
            }
        }

        # 3. Envia os dados usando o Wrapper Seguro
        sucesso = self.registrar_uso_firestore(dados_equipamento, dados_movimentacao)
        
        if sucesso:
            # Inicia monitoramento remoto do status em background apenas se o envio foi bem-sucedido
            self.after(10000, self.monitor_status)
            
        # Libera a interface do computador (minimiza/esconde a tela) independente do sucesso do envio
        self.after(0, self.withdraw)

    def monitor_status(self):
        """Verifica se o status mudou para bloquear o PC novamente, com tolerância a falhas de rede"""
        if not self.equipamento_id: return
        
        try:
            url = f"{BASE_URL}/equipamentos/{self.equipamento_id}?key={FIREBASE_API_KEY}"
            # Aumentado timeout para 15s devido a internet instável
            response = http.get(url, timeout=15)
            
            if response.status_code == 200:
                data = response.json()
                self.network_failures = 0 # Reseta contador se a conexão teve sucesso
                
                if 'fields' in data:
                    status = data['fields'].get('status', {}).get('stringValue')
                    if status != "Em Uso":
                        # Volta a tela de login
                        self.after(0, self.deiconify)
                        self.after(0, self.focus_force)
                        self.after(0, lambda: self.attributes("-topmost", True))
                        self.after(0, lambda: self.btn_acessar.configure(text="LIBERAR COMPUTADOR", state="normal"))
                        self.after(0, lambda: self.entry_nome.delete(0, tk.END))
                        self.after(0, lambda: self.entry_setor.delete(0, tk.END))
                        return # Para o monitoramento enquanto estiver visível
            else:
                # Se não for 200, conta como falha mas não bloqueia imediatamente
                self.network_failures += 1
                
        except Exception:
            # Erro de conexão (timeout, DNS, etc)
            self.network_failures += 1
        
        # Se falhar mais de 5 vezes seguidas (aprox. 2.5 minutos de queda total), 
        # poderíamos tomar uma decisão, mas por enquanto apenas continuamos tentando.
        if self.network_failures > 5:
            print(f"Alerta: {self.network_failures} falhas de conexão seguidas.")

        # Continua monitorando se estiver escondido (check a cada 30 segundos)
        self.after(30000, self.monitor_status)

    def save_offline_log(self, nome, setor):
        log_entry = {
            "nome": nome, "setor": setor,
            "mac": self.mac, "hostname": self.hostname,
            "timestamp": datetime.utcnow().isoformat() + "Z"
        }
        logs = []
        if os.path.exists(OFFLINE_FILE):
            with open(OFFLINE_FILE, "r") as f:
                try: logs = json.load(f)
                except: logs = []
        
        logs.append(log_entry)
        with open(OFFLINE_FILE, "w") as f:
            json.dump(logs, f)

    def sync_offline_data(self):
        if not os.path.exists(OFFLINE_FILE): return
        
        # Tenta verificar conexão rápida
        try:
            requests.get("https://www.google.com", timeout=3)
        except: return

        with open(OFFLINE_FILE, "r") as f:
            logs = json.load(f)
        
        remaining_logs = []
        for log in logs:
            try:
                # 1. Buscar ID do PC pelo MAC do log
                url_query = f"{BASE_URL}:runQuery?key={FIREBASE_API_KEY}"
                payload = {"structuredQuery": {"from": [{"collectionId": "equipamentos"}], "where": {"fieldFilter": {"field": {"fieldPath": "mac_address"}, "op": "EQUAL", "value": {"stringValue": log['mac']}}}, "limit": 1}}
                res = requests.post(url_query, json=payload, timeout=5).json()
                
                e_id = None
                if res and 'document' in res[0]:
                    e_id = res[0]['document']['name'].split('/')[-1]
                else:
                    # Auto-registra se não existir
                    reg = requests.post(f"{BASE_URL}/equipamentos?key={FIREBASE_API_KEY}", json={"fields": {"nome": {"stringValue": f"NOVO: {log['hostname']}"}, "mac_address": {"stringValue": log['mac']}, "nome_pc": {"stringValue": log['hostname']}, "status": {"stringValue": "Em Uso"}, "data_cadastro": {"timestampValue": datetime.now(timezone.utc).isoformat().replace("+00:00", "Z")}}}, timeout=5).json()
                    e_id = reg['name'].split('/')[-1]
                    if log['mac'] == self.mac:
                        try:
                            config_path = get_config_path("device_config.json")
                            with open(config_path, "w") as f:
                                json.dump({"equipamento_id": e_id}, f)
                        except:
                            pass

                # 2. Enviar Movimentação
                mov_url = f"{BASE_URL}/movimentacoes?key={FIREBASE_API_KEY}"
                requests.post(mov_url, json={"fields": {"equipamento_id": {"stringValue": e_id}, "nome_pc": {"stringValue": log['hostname']}, "mac_address": {"stringValue": log['mac']}, "usuario_nome": {"stringValue": log['nome']}, "usuario_setor": {"stringValue": log['setor']}, "acao": {"stringValue": "login_offline"}, "timestamp": {"timestampValue": log['timestamp']}, "origem": {"stringValue": "script_offline"}}}, timeout=5)
            except:
                remaining_logs.append(log)

        if not remaining_logs: os.remove(OFFLINE_FILE)
        else:
            with open(OFFLINE_FILE, "w") as f: json.dump(remaining_logs, f)

    def registrar_uso_firestore(self, dados_equipamento, dados_movimentacao):
        """
        Tenta enviar os dados do equipamento e movimentação para o Firestore.
        Se falhar por falta de conexão ou erro HTTP, delega para a fila offline.
        """
        try:
            equip_id = self.equipamento_id
            if not equip_id:
                # Tenta ler o ID do cache local
                config_path = get_config_path("device_config.json")
                if os.path.exists(config_path):
                    with open(config_path, "r") as f:
                        cfg_data = json.load(f)
                        equip_id = cfg_data.get("equipamento_id")
                        self.equipamento_id = equip_id

            if not equip_id:
                raise ValueError("Equipamento ID não configurado no quiosque.")

            # 1. Atualizar Equipamento (/equipamentos/{equipId})
            # Inclui o updateMask para garantir que os campos necessários sejam atualizados sem sobrescrever outros
            update_mask = "updateMask.fieldPaths=status&updateMask.fieldPaths=usuario_atual&updateMask.fieldPaths=setor_atual&updateMask.fieldPaths=data_ultima_ativacao&updateMask.fieldPaths=mac_address&updateMask.fieldPaths=nome"
            update_url = f"{BASE_URL}/equipamentos/{equip_id}?{update_mask}&key={FIREBASE_API_KEY}"
            response_patch = requests.patch(update_url, json=dados_equipamento, timeout=5)
            response_patch.raise_for_status()

            # 2. Registra Movimentação (/movimentacoes)
            mov_url = f"{BASE_URL}/movimentacoes?key={FIREBASE_API_KEY}"
            response_post = requests.post(mov_url, json=dados_movimentacao, timeout=5)
            response_post.raise_for_status()

            print("Sincronização remota via Firestore concluída com sucesso.")
            return True
        except Exception as e:
            print(f"Erro ao registrar dados no Firestore (enfileirando offline): {e}")
            self.adicionar_fila_offline(dados_equipamento, dados_movimentacao)
            return False

    def adicionar_fila_offline(self, dados_equipamento, dados_movimentacao):
        """
        Adiciona os dados de atualização e movimentação na fila local do arquivo fila_offline.json.
        Utiliza threading.Lock para evitar condições de corrida com o worker em background.
        """
        fila_path = get_config_path(FILA_OFFLINE)
        item = {
            "equipamento_id": self.equipamento_id,
            "dados_equipamento": dados_equipamento,
            "dados_movimentacao": dados_movimentacao
        }
        
        with self.fila_lock:
            fila = []
            if os.path.exists(fila_path):
                try:
                    with open(fila_path, "r", encoding="utf-8") as f:
                        fila = json.load(f)
                        if not isinstance(fila, list):
                            fila = []
                except Exception:
                    fila = []
                    
            fila.append(item)

            try:
                _salvar_json_atomico(fila_path, fila)
                print("Registro inserido com sucesso na fila offline local.")
            except Exception as e:
                print(f"Erro ao persistir a fila offline no arquivo: {e}")

    def iniciar_thread_sincronizacao(self):
        """
        Inicializa a thread de monitoramento da fila offline em background.
        """
        threading.Thread(target=self._background_sync_loop, daemon=True).start()

    def _background_sync_loop(self):
        """
        Verifica a cada 5 minutos se há internet e se fila_offline.json possui itens pendentes.
        """
        print("Thread de sincronização offline iniciada.")
        while True:
            try:
                fila_path = get_config_path(FILA_OFFLINE)
                
                tem_itens = False
                with self.fila_lock:
                    if os.path.exists(fila_path):
                        try:
                            with open(fila_path, "r", encoding="utf-8") as f:
                                fila = json.load(f)
                                if isinstance(fila, list) and len(fila) > 0:
                                    tem_itens = True
                        except Exception:
                            pass
                
                if tem_itens:
                    print("Itens detectados na fila offline. Verificando conectividade...")
                    if verificar_internet(timeout=5):
                        print("Internet estabelecida. Iniciando drenagem da fila...")
                        self._drenar_fila_offline()
            except Exception as e:
                print(f"Erro no loop da thread de sincronização: {e}")
            
            time.sleep(300)

    def _drenar_fila_offline(self):
        """
        Processa cada item pendente da fila_offline.json, enviando para o Firestore
        e removendo do arquivo após obter sucesso.
        """
        fila_path = get_config_path(FILA_OFFLINE)
        
        with self.fila_lock:
            if not os.path.exists(fila_path):
                return

            try:
                with open(fila_path, "r", encoding="utf-8") as f:
                    fila = json.load(f)
            except Exception as e:
                print(f"Erro ao ler arquivo da fila offline: {e}")
                return

            if not isinstance(fila, list) or not fila:
                return

            remaining = []
            for item in fila:
                equip_id = item.get("equipamento_id")
                dados_equipamento = item.get("dados_equipamento")
                dados_movimentacao = item.get("dados_movimentacao")

                # Caso equipamento_id não tenha sido salvo originalmente
                if not equip_id:
                    equip_id = self.equipamento_id
                    if equip_id and dados_equipamento and "fields" in dados_equipamento:
                        item["equipamento_id"] = equip_id

                sucesso = False
                try:
                    # Tenta recuperar o equipamento_id pelo MAC se ainda estiver nulo
                    if not equip_id and dados_movimentacao:
                        mac_val = dados_movimentacao.get("fields", {}).get("mac_address", {}).get("stringValue") or self.mac
                        url_query = f"{BASE_URL}:runQuery?key={FIREBASE_API_KEY}"
                        payload_query = {
                            "structuredQuery": {
                                "from": [{"collectionId": "equipamentos"}],
                                "where": {
                                    "fieldFilter": {
                                        "field": {"fieldPath": "mac_address"},
                                        "op": "EQUAL",
                                        "value": {"stringValue": mac_val}
                                    }
                                },
                                "limit": 1
                            }
                        }
                        response = requests.post(url_query, json=payload_query, timeout=5)
                        if response.status_code == 200:
                            results = response.json()
                            if results and 'document' in results[0]:
                                equip_id = results[0]['document']['name'].split('/')[-1]
                                item["equipamento_id"] = equip_id
                                if dados_movimentacao and "fields" in dados_movimentacao:
                                    dados_movimentacao["fields"]["equipamento_id"] = {"stringValue": equip_id}

                    if equip_id:
                        # Garante que a movimentação aponte para o equipamento resolvido
                        if dados_movimentacao and "fields" in dados_movimentacao:
                            campo_id = dados_movimentacao["fields"].get("equipamento_id", {}).get("stringValue")
                            if not campo_id:
                                dados_movimentacao["fields"]["equipamento_id"] = {"stringValue": equip_id}

                        # Itens só de movimentação (ex.: bypass) não alteram o equipamento
                        if dados_equipamento:
                            update_mask = "updateMask.fieldPaths=status&updateMask.fieldPaths=usuario_atual&updateMask.fieldPaths=setor_atual&updateMask.fieldPaths=data_ultima_ativacao&updateMask.fieldPaths=mac_address&updateMask.fieldPaths=nome"
                            update_url = f"{BASE_URL}/equipamentos/{equip_id}?{update_mask}&key={FIREBASE_API_KEY}"
                            response_patch = requests.patch(update_url, json=dados_equipamento, timeout=5)
                            response_patch.raise_for_status()

                        mov_url = f"{BASE_URL}/movimentacoes?key={FIREBASE_API_KEY}"
                        response_post = requests.post(mov_url, json=dados_movimentacao, timeout=5)
                        response_post.raise_for_status()

                        sucesso = True
                        print(f"Item sincronizado com sucesso no Firestore (Equipamento: {equip_id}).")
                    else:
                        print("Não foi possível resolver o ID do equipamento para sincronizar este registro. Mantendo na fila.")
                except Exception as e:
                    print(f"Erro ao sincronizar item da fila offline: {e}")
                    sucesso = False

                if not sucesso:
                    remaining.append(item)

            try:
                if not remaining:
                    if os.path.exists(fila_path):
                        os.remove(fila_path)
                    print("Todos os itens da fila offline foram sincronizados.")
                else:
                    _salvar_json_atomico(fila_path, remaining)
                    print(f"Fila offline atualizada. Restam {len(remaining)} itens.")
            except Exception as e:
                print(f"Erro ao salvar arquivo da fila offline após sincronização: {e}")

    def release_pc(self):
        self.btn_acessar.configure(text="ACESSO LIBERADO!", fg_color="#10b981")
        self.after(1000, self.destroy)

    def secret_bypass_click(self, event):
        """Segredo para encerrar o script: 10 cliques no logo"""
        self.logo_clicks += 1
        
        # Reset automático após 2 segundos sem clicar
        if hasattr(self, '_reset_timer'):
            self.after_cancel(self._reset_timer)
        self._reset_timer = self.after(2000, self._reset_clicks)

        if self.logo_clicks >= 10:
            print("Bypass acionado pelo Administrador.")
            self.registrar_bypass()
            self.destroy()

    def registrar_bypass(self):
        """
        Registra o uso do bypass como movimentação 'bypass'.
        Sempre grava primeiro na fila offline (não se perde se faltar internet
        ou o app fechar); depois tenta enviar na hora, esperando no máximo 4s.
        O que não for enviado agora sobe na próxima vez que o app abrir com internet.
        """
        try:
            now = datetime.now(timezone.utc).isoformat().replace("+00:00", "Z")
            dados_movimentacao = {
                "fields": {
                    "equipamento_id": {"stringValue": self.equipamento_id or ""},
                    "nome_pc": {"stringValue": self.hostname},
                    "mac_address": {"stringValue": self.mac},
                    "usuario_nome": {"stringValue": "Bypass"},
                    "usuario_setor": {"stringValue": "TI"},
                    "acao": {"stringValue": "bypass"},
                    "timestamp": {"timestampValue": now},
                    "origem": {"stringValue": "script_desktop"},
                    "observacoes": {"stringValue": "Quiosque encerrado pelo bypass (10 cliques no logo)" +
                                    (" em modo offline" if self.is_offline_mode else "")}
                }
            }
            self.adicionar_fila_offline(None, dados_movimentacao)
        except Exception as e:
            print(f"Erro ao registrar bypass na fila offline: {e}")
            return

        if self.is_offline_mode:
            return  # sem internet: fica na fila para depois

        envio = threading.Thread(target=self._drenar_fila_offline, daemon=True)
        envio.start()
        envio.join(timeout=4)

    def _reset_clicks(self):
        self.logo_clicks = 0

    # ============================================================
    # LÓGICA DE AUTO-UPDATE
    # ============================================================
    def check_for_updates(self):
        try:
            # Consulta o Firestore pela configuração de versão
            # Espera um documento em: configuracoes/versao_desktop
            url = f"{BASE_URL}/configuracoes/versao_desktop?key={FIREBASE_API_KEY}"
            response = requests.get(url, timeout=10)
            data = response.json()
            
            if 'fields' in data:
                latest_version = data['fields'].get('versao', {}).get('stringValue')
                download_url = data['fields'].get('url_download', {}).get('stringValue')
                sha256 = data['fields'].get('sha256', {}).get('stringValue')

                if latest_version and download_url and _versao_maior(latest_version, VERSION):
                    if not sha256:
                        print("Atualização ignorada: campo 'sha256' ausente em configuracoes/versao_desktop.")
                        return
                    print(f"Atualização encontrada: {latest_version}")
                    self.perform_update(download_url, sha256)
        except Exception as e:
            print(f"Erro ao verificar atualização: {e}")

    def perform_update(self, url, sha256_esperado):
        temp_exe = None
        try:
            # Só substitui quando rodando como executável (PyInstaller)
            if not getattr(sys, "frozen", False):
                print("Atualização ignorada: não está rodando como executável.")
                return

            # 1. Caminho do executável atual
            current_exe = sys.executable
            temp_exe = current_exe + ".new"

            # 2. Download da nova versão, calculando o hash
            response = requests.get(url, stream=True, timeout=30)
            response.raise_for_status()
            hasher = hashlib.sha256()
            with open(temp_exe, 'wb') as f:
                for chunk in response.iter_content(chunk_size=8192):
                    if chunk:
                        f.write(chunk)
                        hasher.update(chunk)

            # 2.1 Valida integridade antes de trocar o executável
            with open(temp_exe, 'rb') as f:
                assinatura_pe = f.read(2)
            if assinatura_pe != b"MZ":
                raise ValueError("arquivo baixado não é um executável Windows")
            if hasher.hexdigest().lower() != sha256_esperado.strip().lower():
                raise ValueError("SHA-256 do arquivo baixado não confere")
            
            # 3. Cria script batch para substituição
            # O script espera 3 segundos, deleta o atual, renomeia o novo e reinicia
            bat_content = f'''@echo off
timeout /t 3 /nobreak > nul
del "{current_exe}"
move "{temp_exe}" "{current_exe}"
start "" "{current_exe}"
del "%~f0"
'''
            bat_path = os.path.join(os.path.dirname(current_exe), "update_temp.bat")
            with open(bat_path, "w") as f:
                f.write(bat_content)
            
            # 4. Executa o batch e encerra o programa atual
            subprocess.Popen([bat_path], shell=True)
            self.after(0, self.destroy)
            
        except Exception as e:
            print(f"Falha no processo de update: {e}")
            if temp_exe and os.path.exists(temp_exe):
                try: os.remove(temp_exe)
                except OSError: pass

if __name__ == "__main__":
    LoginKiosk().mainloop()
