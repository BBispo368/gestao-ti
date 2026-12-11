// Regra de negócio do quiosque, sem UI (testável com IHttp falso e relógio falso).
// Contrato: ARQUITETURA_V2.md §0 (válvulas de escape), §2 (modelo) e §3 (Quiosque).
//
// Princípio: o PC NUNCA fica preso. Login sempre libera (online → commit; qualquer falha → fila).
using System;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using AcessoTI.Comum;

namespace AcessoTI.Quiosque
{
    public enum ModoQuiosque
    {
        Inicializando,
        Online,     // aprovado, com rede: login vai direto (commit atômico)
        Offline,    // sem rede: login vai para a fila
        Pendente    // com rede, mas dispositivo não aprovado/sem identidade: comportamento offline + aviso
    }

    public class DependenciasQuiosque
    {
        public IHttp Http;
        public IProtetor Protetor;
        public string ArquivoIdentidade;
        public string PastaFila;
        public string NomeMutexFila = Config.MutexFila;
        public int LimiteFila = Config.LimiteFila;
        public int TimeoutHttpMs = Config.TimeoutHttpMs;
        public Func<DateTime> AgoraUtc;
        public Func<bool> TemInternet;
        public string Hostname;
        public string Mac;
        public string Versao = Config.VersaoQuiosque;
        /// <summary>Telemetria inicial para o registro do dispositivo (pode ser null).</summary>
        public Func<Dictionary<string, object>> ColetarSistema;
        /// <summary>null = sem localização.</summary>
        public ILeitorLocalizacao Localizacao;

        public static DependenciasQuiosque Reais()
        {
            DependenciasQuiosque d = new DependenciasQuiosque();
            // Relógio corrigido pelo header Date do Google (offset salvo pelo agente vale até a 1ª resposta).
            Relogio.Global.Carregar(Config.ArquivoRelogio);
            d.Http = new HttpComRelogio(new HttpReal(), Relogio.Global);
            d.Protetor = new ProtetorDpapi();
            d.ArquivoIdentidade = Config.ArquivoIdentidade;
            d.PastaFila = Config.PastaFila;
            d.AgoraUtc = Relogio.Global.AgoraUtc;
            d.TemInternet = delegate() { return Conectividade.TemInternet(5000); };
            d.Hostname = SistemaInfo.Hostname();
            d.Mac = Comum.Mac.Obter();
            d.ColetarSistema = delegate() { return SistemaInfo.Coletar(Config.VersaoQuiosque, null, false); };
            d.Localizacao = new LeitorLocalizacaoWindows();
            return d;
        }
    }

    public class ResultadoLogin
    {
        public bool Liberado;
        public bool EnviadoOnline;
        public bool Enfileirado;
        public string Mensagem;
    }

    /// <summary>10 cliques no título, cada um até 2 s depois do anterior (contrato §0 b).</summary>
    public class ContadorCliques
    {
        private readonly int _alvo;
        private readonly TimeSpan _janela;
        private readonly Func<DateTime> _agora;
        private int _cliques;
        private DateTime _ultimo;

        public ContadorCliques(int alvo, TimeSpan janela, Func<DateTime> agora)
        {
            _alvo = alvo;
            _janela = janela;
            _agora = agora ?? delegate() { return DateTime.UtcNow; };
        }

        public int Cliques { get { return _cliques; } }

        /// <summary>true quando atingiu o alvo (e zera).</summary>
        public bool Clicar()
        {
            DateTime t = _agora();
            if (_cliques > 0 && t - _ultimo > _janela) _cliques = 0;
            _cliques++;
            _ultimo = t;
            if (_cliques >= _alvo) { _cliques = 0; return true; }
            return false;
        }
    }

    /// <summary>Motivo do fechamento da janela (espelho de System.Windows.Forms.CloseReason, sem depender de WinForms).</summary>
    public enum MotivoFechamento { Nenhum, Usuario, DesligamentoWindows, GerenciadorTarefas, ChamadaAplicacao, DonoFechou, MdiPai, Outro }

    public enum AcaoFechamento
    {
        /// <summary>Cancelar o fechamento (Alt+F4 etc.).</summary>
        Cancelar,
        /// <summary>Deixar fechar sem registro (desligamento/logoff do Windows, bypass, liberado).</summary>
        Permitir,
        /// <summary>Deixar fechar, mas avisar no log e enfileirar movimentação 'bypass' (encerrado sem liberação).</summary>
        PermitirERegistrar
    }

    public class LogicaQuiosque
    {
        public const string StatusEmUso = "Em Uso";
        /// <summary>origem das movimentações manuais do quiosque (login/logoff/bypass/login_offline).</summary>
        public const string OrigemQuiosque = "quiosque_v2";
        /// <summary>origem do logoff automático ao trocar de usuário.</summary>
        public const string OrigemAutoLogoff = "auto_logoff_on_login";
        public static readonly TimeSpan IntervaloMonitor = TimeSpan.FromSeconds(120);
        public static readonly TimeSpan IntervaloDrenagem = TimeSpan.FromMinutes(5);
        public static readonly TimeSpan IntervaloLocalizacao = TimeSpan.FromSeconds(60);
        public const int PrazoBypassMs = 4000;
        /// <summary>Encerramento forçado da janela: no máximo ~2 s registrando antes de deixar fechar.</summary>
        public const int PrazoEncerramentoMs = 2000;

        // ---------------- decisões da janela (testáveis; a tela só executa) ----------------

        /// <summary>
        /// O que fazer quando a janela vai fechar.
        ///  - encerramentoAutorizado (bypass/encerramento interno) → Permitir;
        ///  - usuário (Alt+F4, botão fechar) → Cancelar sempre;
        ///  - desligamento/logoff do Windows → Permitir (nunca segurar o desligamento);
        ///  - qualquer outro motivo (Gerenciador de Tarefas, WM_CLOSE de outro programa, Application.Exit...) →
        ///    Permitir se o PC já estava liberado; se ainda BLOQUEADO → PermitirERegistrar.
        /// </summary>
        public static AcaoFechamento DecidirFechamento(MotivoFechamento motivo, bool bloqueado, bool encerramentoAutorizado)
        {
            if (encerramentoAutorizado) return AcaoFechamento.Permitir;
            if (motivo == MotivoFechamento.Usuario) return AcaoFechamento.Cancelar;
            if (motivo == MotivoFechamento.DesligamentoWindows) return AcaoFechamento.Permitir;
            return bloqueado ? AcaoFechamento.PermitirERegistrar : AcaoFechamento.Permitir;
        }

        /// <summary>Enquanto bloqueado e visível, a janela não pode ficar minimizada (restaurar + TopMost).</summary>
        public static bool DeveRestaurarJanela(bool bloqueado, bool visivel, bool minimizada)
        {
            return bloqueado && visivel && minimizada;
        }

        /// <summary>Enquanto bloqueado e visível, reafirmar TopMost (perdeu foco, redimensionou etc.).</summary>
        public static bool DeveReafirmarTopo(bool bloqueado, bool visivel)
        {
            return bloqueado && visivel;
        }

        public static string ObservacaoEncerramento(string motivo)
        {
            string m = Limpar(motivo, 60);
            if (m.Length == 0) m = "motivo desconhecido";
            return "Quiosque encerrado por " + m + " sem liberação";
        }

        private readonly DependenciasQuiosque _d;
        private readonly GerenciadorIdentidade _identidade;
        private readonly ClienteFirestore _fs;
        private readonly FilaOffline _fila;
        private readonly RegraLocalizacao _regraLoc;
        private readonly object _trava = new object();

        private ModoQuiosque _modo = ModoQuiosque.Inicializando;
        private string _statusAprovacao;
        private string _equipamentoId;
        private string _aviso;
        private string _ultimoUsuario, _ultimoSetor, _ultimoStatus;
        private bool _logado, _monitorAtivo;
        private string _usuarioLogado;
        private string _itemSessao;
        private int _falhasMonitor;
        private bool _locIniciada;
        private bool _locDisponivel;
        private bool? _locDisponivelInformada;
        private Thread _laco;
        private volatile bool _parar;
        private readonly AvisoLimitado _aviso403;

        public event Action ModoAlterado;
        /// <summary>Monitor detectou equipamento fora de "Em Uso": a UI deve voltar a bloquear.</summary>
        public event Action BloqueioSolicitado;

        public LogicaQuiosque(DependenciasQuiosque d)
        {
            _d = d;
            if (_d.AgoraUtc == null) _d.AgoraUtc = delegate() { return DateTime.UtcNow; };
            if (_d.TemInternet == null) _d.TemInternet = delegate() { return true; };
            _identidade = new GerenciadorIdentidade(d.Http, d.Protetor, d.ArquivoIdentidade, d.AgoraUtc);
            _fs = new ClienteFirestore(d.Http, _identidade, Config.ProjectId, d.TimeoutHttpMs);
            _fila = new FilaOffline(d.PastaFila, d.LimiteFila, d.NomeMutexFila);
            _regraLoc = new RegraLocalizacao(d.AgoraUtc);
            _aviso403 = new AvisoLimitado(TimeSpan.FromHours(1), d.AgoraUtc);
        }

        // ---------------- estado (somente leitura para a UI/testes) ----------------
        public ModoQuiosque Modo { get { lock (_trava) return _modo; } }
        public string Aviso { get { lock (_trava) return _aviso; } }
        public bool Logado { get { lock (_trava) return _logado; } }
        public bool MonitorAtivo { get { lock (_trava) return _monitorAtivo; } }
        public string UsuarioLogado { get { lock (_trava) return _usuarioLogado; } }
        public string EquipamentoId { get { lock (_trava) return _equipamentoId; } }
        public string StatusAprovacao { get { lock (_trava) return _statusAprovacao; } }
        public string Uid { get { return _identidade.Uid; } }
        /// <summary>Código que a TI digita no painel para aprovar: 6 primeiros caracteres do uid em maiúsculas. null se sem identidade.</summary>
        public string CodigoDispositivo { get { return CodigoDe(_identidade.Uid); } }

        public static string CodigoDe(string uid) { return Dispositivo.CodigoDe(uid); }
        public string Hostname { get { return _d.Hostname; } }
        public string Mac { get { return _d.Mac; } }
        public string Versao { get { return _d.Versao; } }
        public FilaOffline Fila { get { return _fila; } }
        public bool OfflineVisual { get { ModoQuiosque m = Modo; return m == ModoQuiosque.Offline; } }

        private void DefinirModo(ModoQuiosque m, string aviso)
        {
            bool mudou;
            lock (_trava)
            {
                mudou = _modo != m || _aviso != aviso;
                _modo = m;
                _aviso = aviso;
            }
            if (mudou)
            {
                Log.Info("Modo: " + m + (aviso != null ? " (" + aviso + ")" : ""));
                Disparar(ModoAlterado);
            }
        }

        private static void Disparar(Action a)
        {
            if (a == null) return;
            try { a(); } catch (Exception ex) { Log.Erro("Erro em evento da UI", ex); }
        }

        // ---------------- inicialização ----------------

        /// <summary>Bloqueante (chamar fora da thread da UI). Nunca lança.</summary>
        public void Inicializar()
        {
            try
            {
                if (!_d.TemInternet())
                {
                    _identidade.Garantir(false); // sem rede: só carrega do disco (uid para a fila)
                    DefinirModo(ModoQuiosque.Offline, "Sem internet. Seus dados serão sincronizados depois.");
                    return;
                }
                AtualizarEstadoServidor(true);
                CicloDrenagemInterno(false);
            }
            catch (Exception ex)
            {
                Log.Erro("Inicializar falhou; seguindo offline", ex);
                DefinirModo(ModoQuiosque.Offline, "Sem conexão com o servidor. Seus dados serão sincronizados depois.");
            }
        }

        /// <summary>Lê identidade + dispositivo (+ equipamento se aprovado) e define o modo. true se online.</summary>
        private bool AtualizarEstadoServidor(bool lerEquipamento)
        {
            try
            {
                if (!_identidade.Garantir(true))
                {
                    DefinirModo(ModoQuiosque.Pendente, "Dispositivo ainda não registrado (aguardando a TI)");
                    return false;
                }
                Dispositivo disp = new Dispositivo(_fs, _identidade.Uid);
                Dictionary<string, object> iniciais = null;
                try { iniciais = _d.ColetarSistema != null ? _d.ColetarSistema() : null; } catch { }
                if (iniciais == null) iniciais = new Dictionary<string, object>();
                iniciais["hostname"] = _d.Hostname;
                if (Comum.Mac.Valido(_d.Mac)) iniciais["mac_address"] = _d.Mac;
                iniciais["versao_quiosque"] = _d.Versao;

                EstadoDispositivo e = disp.Garantir(iniciais);
                // Revogado: nenhuma escrita; pendente: só se o último contato tem ≥ 6 h (regras do heartbeat).
                if (!e.Criado && e.Doc != null && e.Doc.Texto("versao_quiosque") != _d.Versao &&
                    RegraHeartbeat.PodeEscrever(e, null, _d.AgoraUtc()))
                {
                    try
                    {
                        Dictionary<string, object> c = new Dictionary<string, object>();
                        c["versao_quiosque"] = _d.Versao;   // ultimo_contato vira REQUEST_TIME em Atualizar
                        disp.Atualizar(c);
                    }
                    catch (ErroFirestore ex)
                    {
                        // 403 = intervalo < 60 s desde o heartbeat do agente, ou não aprovado: tolerado.
                        if (ex.Tipo == TipoErro.Negado) _aviso403.Avisar("versao_quiosque: atualização negada (" + ex.StatusApi + "); adiada");
                        else Log.Aviso("Não atualizou versao_quiosque: " + ex.Message);
                    }
                }
                lock (_trava)
                {
                    _statusAprovacao = e.StatusAprovacao;
                    _equipamentoId = e.EquipamentoId;
                }
                if (!e.EstaAprovado)
                {
                    DefinirModo(ModoQuiosque.Pendente, e.StatusAprovacao == EstadoDispositivo.Revogado
                        ? "Dispositivo revogado pela TI"
                        : "Dispositivo aguardando aprovação da TI");
                    return false;
                }
                if (lerEquipamento)
                {
                    Documento eq = null;
                    try { eq = _fs.Get("equipamentos/" + e.EquipamentoId); }
                    catch (ErroFirestore ex)
                    {
                        // 403: equipamento sem device_uid deste dispositivo (vínculo incompleto no painel).
                        if (ex.Tipo != TipoErro.Negado) throw;
                        Log.Aviso("Equipamento " + e.EquipamentoId + " não legível por este dispositivo (device_uid?)");
                    }
                    lock (_trava)
                    {
                        _ultimoStatus = eq == null ? null : eq.Texto("status");
                        _ultimoUsuario = eq == null ? null : eq.Texto("usuario_atual");
                        _ultimoSetor = eq == null ? null : eq.Texto("setor_atual");
                    }
                }
                DefinirModo(ModoQuiosque.Online, null);
                return true;
            }
            catch (ErroFirestore ex)
            {
                Log.Aviso("Servidor indisponível (" + ex.Message + "); offline");
                DefinirModo(ModoQuiosque.Offline, "Sem conexão com o servidor. Seus dados serão sincronizados depois.");
                return false;
            }
        }

        // ---------------- login ----------------

        public static string Limpar(string s, int max)
        {
            if (s == null) return "";
            StringBuilder sb = new StringBuilder(s.Length);
            bool espaco = false;
            foreach (char c in s)
            {
                if (char.IsControl(c) || char.IsWhiteSpace(c)) { espaco = true; continue; }
                if (espaco && sb.Length > 0) sb.Append(' ');
                espaco = false;
                sb.Append(c);
            }
            string r = sb.ToString();
            return r.Length <= max ? r : r.Substring(0, max).TrimEnd();
        }

        private static bool MesmoUsuario(string a, string b)
        {
            return string.Equals(Limpar(a, 100), Limpar(b, 100), StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>Campos da movimentação SEM equipamento_id/dispositivo_uid/registrado_em (a fila injeta no envio).</summary>
        private MovimentacaoFila Movimentacao(string acao, string origem, string nome, string setor, DateTime ts, string obs)
        {
            Dictionary<string, object> m = new Dictionary<string, object>();
            m["nome_pc"] = SistemaInfo.Recortar(_d.Hostname ?? "", 80);
            m["mac_address"] = SistemaInfo.Recortar(_d.Mac ?? Comum.Mac.Desconhecido, 64);
            m["usuario_nome"] = nome;
            m["usuario_setor"] = setor;
            m["acao"] = acao;
            m["timestamp"] = ts;
            m["origem"] = origem;
            if (obs != null) m["observacoes"] = SistemaInfo.Recortar(obs, 500);
            return new MovimentacaoFila(Guid.NewGuid().ToString("N"), m);
        }

        /// <summary>Campos de uso do equipamento. NUNCA "nome"/"device_uid" (bug do Python antigo).
        /// data_atualizacao entra no envio como REQUEST_TIME.</summary>
        private Dictionary<string, object> Uso(string nome, string setor, DateTime ts)
        {
            Dictionary<string, object> c = new Dictionary<string, object>();
            c["status"] = StatusEmUso;
            c["usuario_atual"] = nome;
            c["setor_atual"] = setor;
            c["data_ultima_ativacao"] = ts;
            if (Comum.Mac.Valido(_d.Mac)) c["mac_address"] = _d.Mac;
            return c;
        }

        /// <summary>Sempre libera (Liberado=true) se nome e setor foram preenchidos. Bloqueante: chamar fora da UI.</summary>
        public ResultadoLogin Login(string nomeDigitado, string setorDigitado)
        {
            ResultadoLogin r = new ResultadoLogin();
            string nome = Limpar(nomeDigitado, 100);
            string setor = Limpar(setorDigitado, 100);
            if (nome.Length == 0 || setor.Length == 0)
            {
                r.Mensagem = "Preencha Nome Completo e Setor.";
                return r;
            }
            r.Liberado = true;
            DateTime agora = _d.AgoraUtc();
            ModoQuiosque modo;
            string equip, uid = _identidade.Uid, ultimoUsuario, ultimoSetor, ultimoStatus;
            lock (_trava)
            {
                modo = _modo;
                equip = _statusAprovacao == EstadoDispositivo.Aprovado ? _equipamentoId : null;
                ultimoUsuario = _ultimoUsuario;
                ultimoSetor = _ultimoSetor;
                ultimoStatus = _ultimoStatus;
            }

            bool online = modo == ModoQuiosque.Online && equip != null && uid != null;
            ItemFila item = new ItemFila();
            item.CriadoEmUtc = agora;

            if (online && ultimoStatus == StatusEmUso && !string.IsNullOrEmpty(ultimoUsuario) && !MesmoUsuario(ultimoUsuario, nome))
            {
                // logoff do usuário anterior (acao 'logoff', origem 'auto_logoff_on_login'), 1 ms antes do login
                // (ordena certo no painel), no MESMO commit atômico.
                item.Movimentacoes.Add(Movimentacao("logoff", OrigemAutoLogoff,
                    Limpar(ultimoUsuario, 100), Limpar(string.IsNullOrEmpty(ultimoSetor) ? "N/A" : ultimoSetor, 100),
                    agora.AddMilliseconds(-1), null));
            }
            item.Movimentacoes.Add(online
                ? Movimentacao("login", OrigemQuiosque, nome, setor, agora, null)
                : Movimentacao("login_offline", OrigemQuiosque, nome, setor, agora, null));
            item.Uso = Uso(nome, setor, agora);

            bool enviado = false;
            if (online)
            {
                try
                {
                    List<object> writes = FilaOffline.MontarWrites(item, uid, equip, true);
                    item.Tentativas = 1; // se a resposta se perder, o reenvio da fila sabe que já tentou
                    _fs.Commit(writes);
                    _fila.RegistrarEstadoEnviado(agora);
                    enviado = true;
                    Log.Info("Login online registrado");
                }
                catch (ErroFirestore ex)
                {
                    Log.Aviso("Login online falhou (" + ex.Message + "); enfileirando");
                    if (ex.Tipo == TipoErro.Rede)
                        DefinirModo(ModoQuiosque.Offline, "Sem conexão com o servidor. Seus dados serão sincronizados depois.");
                }
                catch (Exception ex)
                {
                    Log.Erro("Login online: erro inesperado; enfileirando", ex);
                }
            }

            string idFila = null;
            if (!enviado)
            {
                try
                {
                    idFila = _fila.Enfileirar(item);
                    r.Enfileirado = true;
                    Log.Info("Login enfileirado (" + (online ? "login" : "login_offline") + ")");
                }
                catch (Exception ex)
                {
                    Log.Erro("Não foi possível gravar o login na fila (liberando mesmo assim)", ex);
                }
            }
            r.EnviadoOnline = enviado;
            lock (_trava)
            {
                _logado = true;
                _usuarioLogado = nome;
                _monitorAtivo = enviado;
                _itemSessao = idFila;
                _falhasMonitor = 0;
                _ultimoUsuario = nome;
                _ultimoSetor = setor;
                _ultimoStatus = StatusEmUso;
            }
            return r;
        }

        // ---------------- monitor ----------------

        /// <summary>Uma leitura do equipamento. true se pediu bloqueio (status != "Em Uso").</summary>
        public bool CicloMonitor()
        {
            string equip;
            lock (_trava)
            {
                if (!_logado || !_monitorAtivo || _modo != ModoQuiosque.Online || _equipamentoId == null) return false;
                equip = _equipamentoId;
            }
            Documento d;
            try { d = _fs.Get("equipamentos/" + equip); }
            catch (ErroFirestore ex)
            {
                int f;
                lock (_trava) f = ++_falhasMonitor;
                if (f == 5) Log.Aviso("Monitor: 5 falhas seguidas (" + ex.Message + ")");
                return false;
            }
            lock (_trava) _falhasMonitor = 0;
            if (d == null) return false; // equipamento sumiu: não prende o usuário
            string status = d.Texto("status");
            if (status == null || status == StatusEmUso) return false;
            lock (_trava)
            {
                _logado = false;
                _monitorAtivo = false;
                _usuarioLogado = null;
                _ultimoStatus = status;
                _ultimoUsuario = d.Texto("usuario_atual");
                _ultimoSetor = d.Texto("setor_atual");
            }
            Log.Info("Monitor: equipamento ficou '" + SistemaInfo.Recortar(status, 30) + "' → bloqueando");
            Disparar(BloqueioSolicitado);
            return true;
        }

        // ---------------- fila ----------------

        private ContextoEnvio Contexto()
        {
            ContextoEnvio c = new ContextoEnvio();
            c.Uid = delegate() { return _identidade.Uid; };
            c.LerDispositivo = delegate()
            {
                string uid = _identidade.Uid;
                if (uid == null) return null;
                EstadoDispositivo e = new Dispositivo(_fs, uid).Ler();
                if (e != null) lock (_trava) { _statusAprovacao = e.StatusAprovacao; _equipamentoId = e.EquipamentoId; }
                return e;
            };
            return c;
        }

        /// <summary>Drenagem periódica (5 min). Se a rede voltou, reavalia o dispositivo e volta a online.</summary>
        public ResultadoDrenagem CicloDrenagem()
        {
            try { return CicloDrenagemInterno(true); }
            catch (Exception ex)
            {
                Log.Erro("Drenagem falhou", ex);
                return new ResultadoDrenagem();
            }
        }

        private ResultadoDrenagem CicloDrenagemInterno(bool reavaliar)
        {
            ModoQuiosque modo = Modo;
            if (reavaliar && modo != ModoQuiosque.Online)
            {
                // Offline/pendente: só gasta leitura se há rede.
                if (!_d.TemInternet()) return new ResultadoDrenagem();
                AtualizarEstadoServidor(!Logado);
                modo = Modo;
            }
            // Pendente: a fila só aguardaria (cada drenagem lê o dispositivo); revogado: drena para rejeitados.
            if (modo == ModoQuiosque.Offline || _fila.Contar() == 0 ||
                (modo == ModoQuiosque.Pendente && StatusAprovacao != EstadoDispositivo.Revogado)) return new ResultadoDrenagem();
            ResultadoDrenagem res = _fila.Drenar(_fs, Contexto(), null);
            lock (_trava)
            {
                if (_itemSessao != null && res.IdsEnviados.Contains(_itemSessao) && _logado && _modo == ModoQuiosque.Online)
                {
                    // O login desta sessão (feito offline) chegou ao servidor: agora o monitor pode valer.
                    _monitorAtivo = true;
                    _itemSessao = null;
                }
            }
            return res;
        }

        // ---------------- localização ----------------

        /// <summary>Lê a posição (se disponível e dispositivo aprovado) e grava pela regra 200 m / 60 min.</summary>
        public bool CicloLocalizacao()
        {
            try
            {
                if (_d.Localizacao == null) return false;
                lock (_trava) { if (_statusAprovacao != EstadoDispositivo.Aprovado) return false; }
                if (!_locIniciada)
                {
                    _locIniciada = true;
                    _locDisponivel = _d.Localizacao.Iniciar();
                }
                // Repete a cada ciclo até conseguir (403 por intervalo mínimo entre escritas não perde a informação).
                InformarLocalizacaoDisponivel(_locDisponivel);
                if (!_locDisponivel) return false;
                Posicao p = _d.Localizacao.Ler();
                if (p == null || !_regraLoc.Avaliar(p)) return false;
                _fila.Enfileirar(LocalizacaoFirestore.MontarItem(p));
                if (Modo == ModoQuiosque.Online) _fila.Drenar(_fs, Contexto(), null);
                return true;
            }
            catch (Exception ex)
            {
                Log.Erro("Localização: erro", ex);
                return false;
            }
        }

        private void InformarLocalizacaoDisponivel(bool disponivel)
        {
            if (_locDisponivelInformada == disponivel || Modo != ModoQuiosque.Online || _identidade.Uid == null) return;
            try
            {
                Dictionary<string, object> c = new Dictionary<string, object>();
                c["localizacao_disponivel"] = disponivel;
                new Dispositivo(_fs, _identidade.Uid).Atualizar(c);
                _locDisponivelInformada = disponivel;
            }
            catch (ErroFirestore ex)
            {
                if (ex.Tipo == TipoErro.Negado) _aviso403.Avisar("localizacao_disponivel: escrita negada (" + ex.StatusApi + "); adiada");
                else Log.Aviso("Não informou localizacao_disponivel: " + ex.Message);
            }
        }

        // ---------------- bypass ----------------

        /// <summary>Registra o bypass (fila primeiro, depois tenta enviar por até prazoMs). Nunca lança.
        /// true se chegou ao servidor dentro do prazo.</summary>
        public bool Bypass(int prazoMs)
        {
            bool offline = Modo != ModoQuiosque.Online;
            Log.Info("Bypass acionado");
            return RegistrarBypass("Quiosque encerrado pelo bypass (10 cliques no título)" + (offline ? " em modo offline" : ""), prazoMs);
        }

        /// <summary>
        /// A janela está sendo fechada por motivo que não é do usuário nem do Windows, com o PC ainda BLOQUEADO
        /// (ex.: Gerenciador de Tarefas, outro programa mandando WM_CLOSE). Registra aviso e uma movimentação
        /// 'bypass' ("Quiosque encerrado por &lt;motivo&gt; sem liberação"), com o mesmo caminho do bypass,
        /// sem segurar o encerramento por mais de prazoMs. Nunca lança. true se chegou ao servidor no prazo.
        /// </summary>
        public bool RegistrarEncerramentoSemLiberacao(string motivo, int prazoMs)
        {
            string obs = ObservacaoEncerramento(motivo);
            Log.Aviso("Quiosque: encerramento sem liberação (CloseReason=" + Limpar(motivo, 60) + "); registrando 'bypass'");
            return RegistrarBypass(obs, prazoMs);
        }

        private bool RegistrarBypass(string observacoes, int prazoMs)
        {
            string id = null;
            bool offline = Modo != ModoQuiosque.Online;
            try
            {
                DateTime agora = _d.AgoraUtc();
                ItemFila item = new ItemFila();
                item.CriadoEmUtc = agora;
                item.Movimentacoes.Add(Movimentacao("bypass", OrigemQuiosque, "Bypass", "TI", agora, observacoes));
                id = _fila.Enfileirar(item);
                Log.Info("Bypass registrado na fila");
            }
            catch (Exception ex)
            {
                Log.Erro("Bypass: não gravou na fila", ex);
                return false;
            }
            if (offline || prazoMs <= 0) return false;

            bool enviado = false;
            string idLocal = id;
            Thread t = new Thread(delegate()
            {
                try
                {
                    ResultadoDrenagem r = _fila.Drenar(_fs, Contexto(), DateTime.UtcNow.AddMilliseconds(prazoMs), idLocal);
                    enviado = r.IdsEnviados.Contains(idLocal);
                }
                catch (Exception ex) { Log.Erro("Bypass: envio falhou", ex); }
            });
            t.IsBackground = true;
            t.Start();
            t.Join(prazoMs);
            return enviado;
        }

        // ---------------- laços em segundo plano ----------------

        public void IniciarLacos()
        {
            if (_laco != null) return;
            _parar = false;
            _laco = new Thread(Laco);
            _laco.IsBackground = true;
            _laco.Name = "AcessoTI.Lacos";
            _laco.Priority = ThreadPriority.BelowNormal;
            _laco.Start();
        }

        public void Parar() { _parar = true; }

        private void Laco()
        {
            DateTime proxMonitor = DateTime.UtcNow + IntervaloMonitor;
            DateTime proxDrenagem = DateTime.UtcNow + IntervaloDrenagem;
            DateTime proxLoc = DateTime.UtcNow.AddSeconds(15);
            bool estavaLogado = false;
            while (!_parar)
            {
                try
                {
                    Thread.Sleep(1000);
                    DateTime agora = DateTime.UtcNow;
                    bool logado = Logado;
                    if (logado && !estavaLogado) proxMonitor = agora + IntervaloMonitor; // 1ª leitura 120 s após login
                    estavaLogado = logado;
                    if (agora >= proxMonitor) { proxMonitor = agora + IntervaloMonitor; CicloMonitor(); }
                    if (agora >= proxDrenagem) { proxDrenagem = agora + IntervaloDrenagem; CicloDrenagem(); }
                    if (agora >= proxLoc) { proxLoc = agora + IntervaloLocalizacao; CicloLocalizacao(); }
                }
                catch (Exception ex) { Log.Erro("Laço", ex); }
            }
            try { if (_d.Localizacao != null) _d.Localizacao.Parar(); } catch { }
        }
    }
}
