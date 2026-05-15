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

def get_pc_info():
    try:
        mac = get_mac_robusto()
        hostname = socket.gethostname().upper()
        return mac, hostname
    except:
        return "MAC-DESCONHECIDO", "PC-UNKNOWN"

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

        # Define ícone da janela
        if os.path.exists("app_icon.ico"):
            try: self.iconbitmap("app_icon.ico")
            except: pass

        # Exibe tela de espera enquanto aguarda internet estável
        self._setup_splash_aguardando()

        # Inicia verificação de internet em background
        threading.Thread(target=self._aguardar_internet_estavel, daemon=True).start()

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
            url = f"{BASE_URL}:runQuery?key={FIREBASE_API_KEY}"
            payload = {"structuredQuery": {"from": [{"collectionId": "equipamentos"}], "where": {"fieldFilter": {"field": {"fieldPath": "mac_address"}, "op": "EQUAL", "value": {"stringValue": self.mac}}}, "limit": 1}}
            
            response = requests.post(url, json=payload, timeout=5)
            results = response.json()

            if results and 'document' in results[0]:
                doc = results[0]['document']
                fields = doc.get('fields', {})
                self.equipamento_id = doc['name'].split('/')[-1]
                
                # Armazena estado atual para auto-logoff
                self.last_user = fields.get('usuario_atual', {}).get('stringValue')
                self.last_setor = fields.get('setor_atual', {}).get('stringValue')
                self.last_status = fields.get('status', {}).get('stringValue')
                
                self.after(0, lambda: self.btn_acessar.configure(state="normal", text="LIBERAR COMPUTADOR"))
            else:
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
            res_data = response.json()
            if 'name' in res_data:
                self.equipamento_id = res_data['name'].split('/')[-1]
                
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
            self.save_offline_log(nome, setor)
            self.release_pc()
        else:
            self.btn_acessar.configure(state="disabled", text="CONECTANDO...")
            threading.Thread(target=self._perform_online_login, args=(nome, setor), daemon=True).start()

    def _perform_online_login(self, nome, setor):
        try:
            now = datetime.utcnow().isoformat() + "Z"
            
            # 1. Finalizar sessão anterior se outro usuário estava logado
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

            # 2. Atualiza Equipamento
            update_url = f"{BASE_URL}/equipamentos/{self.equipamento_id}?updateMask.fieldPaths=status&updateMask.fieldPaths=usuario_atual&updateMask.fieldPaths=setor_atual&updateMask.fieldPaths=data_ultima_ativacao&key={FIREBASE_API_KEY}"
            http.patch(update_url, json={"fields": {"status": {"stringValue": "Em Uso"}, "usuario_atual": {"stringValue": nome}, "setor_atual": {"stringValue": setor}, "data_ultima_ativacao": {"timestampValue": now}}}, timeout=5)
            
            # 3. Registra Movimentação de Login
            mov_url = f"{BASE_URL}/movimentacoes?key={FIREBASE_API_KEY}"
            requests.post(mov_url, json={"fields": {"equipamento_id": {"stringValue": self.equipamento_id}, "nome_pc": {"stringValue": self.hostname}, "mac_address": {"stringValue": self.mac}, "usuario_nome": {"stringValue": nome}, "usuario_setor": {"stringValue": setor}, "acao": {"stringValue": "login"}, "timestamp": {"timestampValue": now}, "origem": {"stringValue": "script_desktop"}}}, timeout=5)
            
            # Salva para logoff posterior
            # Inicia monitoramento em segundo plano
            self.after(10000, self.monitor_status)
            self.after(0, self.withdraw) 
        except Exception:
            self.save_offline_log(nome, setor)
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
                if res and 'document' in res[0]: e_id = res[0]['document']['name'].split('/')[-1]
                else:
                    # Auto-registra se não existir
                    reg = requests.post(f"{BASE_URL}/equipamentos?key={FIREBASE_API_KEY}", json={"fields": {"nome": {"stringValue": f"NOVO: {log['hostname']}"}, "mac_address": {"stringValue": log['mac']}, "nome_pc": {"stringValue": log['hostname']}, "status": {"stringValue": "Em Uso"}}}, timeout=5).json()
                    e_id = reg['name'].split('/')[-1]

                # 2. Enviar Movimentação
                mov_url = f"{BASE_URL}/movimentacoes?key={FIREBASE_API_KEY}"
                requests.post(mov_url, json={"fields": {"equipamento_id": {"stringValue": e_id}, "nome_pc": {"stringValue": log['hostname']}, "mac_address": {"stringValue": log['mac']}, "usuario_nome": {"stringValue": log['nome']}, "usuario_setor": {"stringValue": log['setor']}, "acao": {"stringValue": "login_offline"}, "timestamp": {"timestampValue": log['timestamp']}, "origem": {"stringValue": "script_offline"}}}, timeout=5)
            except:
                remaining_logs.append(log)

        if not remaining_logs: os.remove(OFFLINE_FILE)
        else:
            with open(OFFLINE_FILE, "w") as f: json.dump(remaining_logs, f)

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
            self.destroy()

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
                
                if latest_version and latest_version != VERSION and download_url:
                    print(f"Atualização encontrada: {latest_version}")
                    self.perform_update(download_url)
        except Exception as e:
            print(f"Erro ao verificar atualização: {e}")

    def perform_update(self, url):
        try:
            # 1. Caminho do executável atual
            current_exe = sys.executable
            temp_exe = current_exe + ".new"
            
            # 2. Download da nova versão
            response = requests.get(url, stream=True, timeout=30)
            with open(temp_exe, 'wb') as f:
                for chunk in response.iter_content(chunk_size=8192):
                    if chunk: f.write(chunk)
            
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

if __name__ == "__main__":
    LoginKiosk().mainloop()
