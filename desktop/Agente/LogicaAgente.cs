// Ciclo testável do serviço (sem ServiceBase): identidade + registro, heartbeat, diagnóstico, trava de acesso
// remoto, drenagem da fila e atualizador. Nenhum erro derruba o laço (cada etapa é isolada em try/catch).
// Contrato §3 (Agente). Agendamento pelo relógio LOCAL; timestamps gravados pelo relógio corrigido/REQUEST_TIME.
using System;
using System.Collections;
using System.Collections.Generic;
using AcessoTI.Comum;

namespace AcessoTI.Agente
{
    public class ConfigAgente
    {
        public const int HeartbeatMinimo = 5;
        public const int HeartbeatPadrao = 10;

        public int IntervaloHeartbeatMin = HeartbeatPadrao;
        public bool BloquearRemoto = true;              // padrão true (contrato)
        public List<string> ProcessosDiagnostico = new List<string>();

        /// <summary>Lê de um documento configuracoes/agente (campos não confiáveis).</summary>
        public static ConfigAgente De(Documento d)
        {
            ConfigAgente c = new ConfigAgente();
            if (d == null) return c;
            double? hb = d.Numero("intervalo_heartbeat_min");
            if (hb.HasValue && !double.IsNaN(hb.Value))
            {
                int v = (int)Math.Round(hb.Value);
                c.IntervaloHeartbeatMin = v < HeartbeatMinimo ? HeartbeatMinimo : (v > 1440 ? 1440 : v);
            }
            bool? bl = d.Logico("bloquear_remoto_em_diagnostico");
            c.BloquearRemoto = !bl.HasValue || bl.Value;   // ausente → true
            c.ProcessosDiagnostico = Diagnostico.NormalizarLista(d.ListaDe("processos_diagnostico"));
            return c;
        }
    }

    public class DependenciasAgente
    {
        public IHttp Http;                 // já envolvido com HttpComRelogio nas dependências reais
        public IProtetor Protetor;
        public Relogio Relogio;
        public Func<DateTime> AgoraLocal;  // relógio local, para agendamento
        public Func<bool> TemInternet;
        public string ArquivoIdentidade;
        public string PastaFila;
        public string NomeMutexFila = Config.MutexFila;
        public string ArquivoRelogio;
        public string ArquivoEstadoRemoto;
        public string VersaoAgente;
        public string CaminhoExeAgente;
        public string CaminhoExeQuiosque;
        public string ChavePublicaXml;     // null = sem chave (atualizador não atualiza)
        public IProcessos Processos;
        /// <summary>Opcional (testes): pastas protegidas; null = %ProgramFiles%, %ProgramFiles(x86)%, %WINDIR%.</summary>
        public IList<string> PastasProtegidas;
        public IServicos Servicos;
        public IArquivosRemoto ArquivosRemoto;
        /// <summary>Opcional (testes): caminhos dos .toml; null = caminhos reais do Windows.</summary>
        public IList<string> CaminhosRustDeskSistema;
        public IList<string> CaminhosRustDeskUsuarios;
        public IBaixador Baixador;
        public int TimeoutHttpMs = Config.TimeoutHttpMs;
        public int TimeoutDownloadMs = 120000;

        public static DependenciasAgente Reais(string versaoAgente)
        {
            DependenciasAgente d = new DependenciasAgente();
            d.Relogio = Relogio.Global;
            d.Http = new HttpComRelogio(new HttpReal(), Relogio.Global);
            d.Protetor = new ProtetorDpapi();
            d.AgoraLocal = delegate() { return DateTime.UtcNow; };
            d.TemInternet = delegate() { return Conectividade.TemInternet(5000); };
            d.ArquivoIdentidade = Config.ArquivoIdentidade;
            d.PastaFila = Config.PastaFila;
            d.ArquivoRelogio = Config.ArquivoRelogio;
            d.ArquivoEstadoRemoto = System.IO.Path.Combine(Config.PastaAgente, "remoto_parado.json");
            d.VersaoAgente = versaoAgente;
            d.CaminhoExeAgente = System.IO.Path.Combine(Config.PastaPrograma, "AgenteTI.exe");
            d.CaminhoExeQuiosque = System.IO.Path.Combine(Config.PastaPrograma, "AcessoTI.exe");
            d.ChavePublicaXml = Atualizador.LerChavePublica(Config.ArquivoChavePublica);
            d.Processos = new ProcessosReais();
            d.Servicos = new ServicosWindows();
            d.ArquivosRemoto = new ArquivosRemotoReais();
            d.Baixador = new BaixadorHttps();
            return d;
        }
    }

    public class LogicaAgente
    {
        public static readonly TimeSpan IntervaloDrenagem = TimeSpan.FromMinutes(5);
        public static readonly TimeSpan IntervaloAtualizador = TimeSpan.FromHours(6);
        /// <summary>Drenagens seguidas com a trava da fila ocupada (5 min cada → ~30 min) antes de drenar sem a trava.</summary>
        public const int LimiteOcupadaSeguidas = 6;
        /// <summary>Se o agente sair com este código, o SCM reinicia o serviço (recovery do instalar.bat).</summary>
        public const int CodigoSairParaReiniciar = 1;

        private readonly DependenciasAgente _d;
        private readonly GerenciadorIdentidade _identidade;
        private readonly ClienteFirestore _fs;
        private readonly FilaOffline _fila;
        private readonly TravaRemoto _travaRemoto;
        private readonly object _trava = new object();

        private bool _registrado;
        private DateTime _proxHeartbeat = DateTime.MinValue;
        private DateTime _proxDrenagem = DateTime.MinValue;
        private DateTime _proxAtualizador = DateTime.MinValue;
        private bool _precisaReiniciar;
        private int _ocupadaSeguidas;
        private string _ultimoResumoRustDesk;
        private string _ultimoForaDePasta = "";
        private DateTime? _ultimoHeartbeatOk;
        private string _statusAprovacao;
        private readonly AvisoLimitado _aviso403;
        private readonly AvisoLimitado _avisoRevogado;

        public LogicaAgente(DependenciasAgente d)
        {
            _d = d;
            if (_d.Relogio == null) _d.Relogio = Relogio.Global;
            if (_d.AgoraLocal == null) _d.AgoraLocal = delegate() { return DateTime.UtcNow; };
            if (_d.TemInternet == null) _d.TemInternet = delegate() { return true; };
            _identidade = new GerenciadorIdentidade(d.Http, d.Protetor, d.ArquivoIdentidade, _d.Relogio.AgoraUtc);
            _fs = new ClienteFirestore(d.Http, _identidade, Config.ProjectId, d.TimeoutHttpMs);
            _fila = new FilaOffline(d.PastaFila, Config.LimiteFila, d.NomeMutexFila ?? Config.MutexFila);
            _travaRemoto = new TravaRemoto(d.Servicos, d.ArquivosRemoto, d.ArquivoEstadoRemoto);
            _aviso403 = new AvisoLimitado(TimeSpan.FromHours(1), _d.Relogio.AgoraUtc);
            _avisoRevogado = new AvisoLimitado(TimeSpan.FromHours(1), _d.Relogio.AgoraUtc);
        }

        public string Uid { get { return _identidade.Uid; } }
        /// <summary>Drenagens seguidas que encontraram a trava da fila ocupada.</summary>
        public int OcupadaSeguidas { get { return _ocupadaSeguidas; } }
        /// <summary>true quando um ciclo trocou o AgenteTI.exe: o chamador deve sair com CodigoSairParaReiniciar.</summary>
        public bool PrecisaReiniciar { get { lock (_trava) return _precisaReiniciar; } }

        /// <summary>No início: limpa .old e carrega o offset do relógio salvo.</summary>
        public void Preparar()
        {
            try { Atualizador.LimparOld(Config.PastaPrograma); } catch { }
            try { _d.Relogio.Carregar(_d.ArquivoRelogio); } catch { }
        }

        /// <summary>Garante identidade + registro de dispositivos/{uid}. Nunca lança.</summary>
        public bool GarantirIdentidadeERegistro()
        {
            try
            {
                if (!_identidade.Garantir(true)) { Log.Aviso("Agente: sem identidade (sem rede na instalação?)"); return false; }
                if (_registrado) return true;
                Dispositivo disp = new Dispositivo(_fs, _identidade.Uid);
                Dictionary<string, object> iniciais;
                try { iniciais = SistemaInfo.Coletar(Config.VersaoQuiosque, _d.VersaoAgente, true); }
                catch { iniciais = new Dictionary<string, object>(); }
                iniciais["versao_agente"] = _d.VersaoAgente;
                disp.Garantir(iniciais);
                _registrado = true;
                return true;
            }
            catch (ErroFirestore ex) { Log.Aviso("Agente: registro adiado (" + ex.Message + ")"); return false; }
            catch (Exception ex) { Log.Erro("Agente: erro no registro", ex); return false; }
        }

        public ConfigAgente LerConfig()
        {
            try { return ConfigAgente.De(_fs.Get("configuracoes/agente")); }
            catch (ErroFirestore ex) { Log.Aviso("Agente: configuração indisponível (" + ex.Message + "); usando padrão"); return new ConfigAgente(); }
        }

        public class EstadoDiagnostico
        {
            public bool Ativo;
            /// <summary>Para diagnostico_processos (inclui "nome (?)" de caminho desconhecido).</summary>
            public List<string> Processos = new List<string>();
            /// <summary>Os que acionam a trava (executável em pasta protegida).</summary>
            public List<string> Confirmados = new List<string>();
            public string RustDeskId;
            public bool RemotoBloqueado;
        }

        /// <summary>Diagnóstico (processos) + leitura do RustDesk ID + aplicação da trava de acesso remoto.</summary>
        public EstadoDiagnostico AvaliarDiagnosticoERemoto(ConfigAgente cfg)
        {
            EstadoDiagnostico r = new EstadoDiagnostico();
            try
            {
                IList<ProcessoInfo> rodando = _d.Processos != null ? _d.Processos.Listar() : null;
                ResultadoDiagnostico rd = Diagnostico.Avaliar(cfg.ProcessosDiagnostico, rodando ?? new List<ProcessoInfo>(),
                    _d.PastasProtegidas ?? Diagnostico.PastasProtegidasPadrao());
                r.Processos = rd.Reportados;
                r.Confirmados = rd.Confirmados;
                r.Ativo = rd.Ativo;
                string fora = DescreverProcessos(rd.ForaDePastaProtegida);
                if (fora != _ultimoForaDePasta)
                {
                    _ultimoForaDePasta = fora;
                    if (fora.Length > 0)
                        Log.Aviso("Agente: processo(s) com nome de software de diagnóstico rodando FORA de pasta protegida (ignorados pela trava): " + fora);
                }
            }
            catch (Exception ex) { Log.Aviso("Agente: diagnóstico falhou (" + ex.GetType().Name + ")"); }

            try { r.RustDeskId = LerRustDeskId(); } catch { }

            try { r.RemotoBloqueado = _travaRemoto.Avaliar(r.Ativo, cfg.BloquearRemoto, DescreverProcessos(r.Confirmados)); }
            catch (Exception ex) { Log.Aviso("Agente: trava de acesso remoto falhou (" + ex.GetType().Name + ")"); }
            return r;
        }

        private string LerRustDeskId()
        {
            LeituraId l;
            if (_d.ArquivosRemoto == null) l = RustDesk.LerIdReal(_d.Servicos);
            else
            {
                EstadoServico est = EstadoServico.Desconhecido;
                try { if (_d.Servicos != null) est = _d.Servicos.Estado(RustDesk.NomeServico); } catch { }
                l = RustDesk.LerIdConformeModo(_d.ArquivosRemoto, est,
                    _d.CaminhosRustDeskSistema ?? RustDesk.CaminhosSistema(),
                    _d.CaminhosRustDeskUsuarios ?? RustDesk.CaminhosUsuarios());
            }
            string resumo = l.Resumo();
            if (resumo != _ultimoResumoRustDesk)
            {
                _ultimoResumoRustDesk = resumo;
                if (l.Portatil)
                    Log.Aviso("RustDesk: serviço não instalado (modo portátil); ID " + l.Id + " lido de perfil de USUÁRIO (gravável pelo usuário)");
                else if (l.ServicoExiste && l.Id == null)
                    Log.Aviso("RustDesk: serviço instalado mas sem ID no perfil de serviço; perfis de usuário ignorados");
                else
                    Log.Info("RustDesk: " + resumo);
            }
            return l.Id;
        }

        /// <summary>
        /// Heartbeat: só campos permitidos, ultimo_contato = REQUEST_TIME. Antes lê dispositivos/{uid} (status fresco):
        /// revogado → não escreve; pendente → só se passaram ≥ 6 h desde o último contato (local ou do documento);
        /// aprovado → escreve (intervalo do agente ≥ 5 min). 403 é tolerado: só aviso, no máximo 1 por hora.
        /// true se o heartbeat foi gravado.
        /// </summary>
        public bool Heartbeat(EstadoDiagnostico diag)
        {
            // Sem identidade (ex.: login anônimo ainda desligado no Firebase): nada a enviar.
            // Já foi avisado em GarantirIdentidadeERegistro; não é erro.
            if (string.IsNullOrEmpty(_identidade.Uid)) return false;
            try
            {
                Dispositivo disp = new Dispositivo(_fs, _identidade.Uid);
                EstadoDispositivo est;
                try { est = disp.Ler(); }
                catch (ErroFirestore ex)
                {
                    if (ex.Tipo == TipoErro.Negado) _aviso403.Avisar("Agente: leitura do dispositivo negada (" + ex.StatusApi + "); heartbeat adiado");
                    else Log.Aviso("Agente: heartbeat adiado; dispositivo ilegível (" + ex.Message + ")");
                    return false;
                }
                if (est == null) { _registrado = false; Log.Aviso("Agente: dispositivo inexistente no servidor; registro no próximo ciclo"); return false; }
                lock (_trava) _statusAprovacao = est.StatusAprovacao;
                DateTime agora = _d.Relogio.AgoraUtc();
                DateTime? ultimo;
                lock (_trava) ultimo = _ultimoHeartbeatOk;
                if (!RegraHeartbeat.PodeEscrever(est, ultimo, agora))
                {
                    if (est.StatusAprovacao == EstadoDispositivo.Revogado)
                        _avisoRevogado.Avisar("Agente: dispositivo REVOGADO pela TI; heartbeat suspenso (nenhuma escrita no dispositivo)");
                    return false;
                }

                EntradaTelemetria e = new EntradaTelemetria();
                e.VersaoAgente = _d.VersaoAgente;
                if (diag != null)
                {
                    e.DiagnosticoAtivo = diag.Ativo;
                    e.DiagnosticoProcessos = diag.Processos;
                    e.RustDeskId = diag.RustDeskId;
                    e.RemotoBloqueado = diag.RemotoBloqueado;
                }
                Dictionary<string, object> campos = Telemetria.Montar(e);
                disp.Atualizar(campos);
                lock (_trava) _ultimoHeartbeatOk = agora;
                return true;
            }
            catch (ErroFirestore ex)
            {
                // 403: intervalo mínimo (60 s aprovado / 6 h pendente) ou status mudou. Nunca é erro grave nem gera rejeitado.
                if (ex.Tipo == TipoErro.Negado) { _aviso403.Avisar("Agente: heartbeat negado (" + ex.StatusApi + "); tenta no próximo ciclo"); return false; }
                Log.Aviso("Agente: heartbeat falhou (" + ex.Message + ")");
                return false;
            }
            catch (Exception ex) { Log.Erro("Agente: heartbeat erro inesperado", ex); return false; }
        }

        /// <summary>Status lido no último heartbeat (null = ainda não leu).</summary>
        public string StatusAprovacao { get { lock (_trava) return _statusAprovacao; } }
        /// <summary>Avisos de 403 efetivamente registrados no log (limitados a 1 por hora).</summary>
        public int Avisos403Registrados { get { return _aviso403.Registrados; } }

        public ResultadoDrenagem Drenar()
        {
            try
            {
                if (_identidade.Uid == null) return new ResultadoDrenagem();
                ContextoEnvio ctx = new ContextoEnvio();
                ctx.Uid = delegate() { return _identidade.Uid; };
                ctx.LerDispositivo = delegate() { return new Dispositivo(_fs, _identidade.Uid).Ler(); };
                ResultadoDrenagem r = _fila.Drenar(_fs, ctx, null, null, false);
                if (!r.Ocupada) { _ocupadaSeguidas = 0; return r; }
                _ocupadaSeguidas++;
                if (_ocupadaSeguidas < LimiteOcupadaSeguidas)
                {
                    Log.Info("Agente: fila ocupada por outro processo (" + _ocupadaSeguidas + "/" + LimiteOcupadaSeguidas + ")");
                    return r;
                }
                // Mutex retido por muito tempo (um usuário comum consegue abrir e segurar Global\AcessoTI_Fila):
                // drena sem a trava. A idempotência (id fixo → 409 / GET de conferência) evita duplicata.
                Log.Aviso("Agente: trava da fila ocupada em " + _ocupadaSeguidas + " drenagens seguidas; drenando sem a trava");
                return _fila.Drenar(_fs, ctx, null, null, true);
            }
            catch (Exception ex) { Log.Erro("Agente: drenagem falhou", ex); return new ResultadoDrenagem(); }
        }

        /// <summary>Atualizador do quiosque e do agente. Marca PrecisaReiniciar se trocou o próprio exe.</summary>
        public void CicloAtualizador()
        {
            Atualizador at = new Atualizador(_d.Baixador, _d.ChavePublicaXml, Atualizador.TamanhoMaximo, _d.TimeoutDownloadMs);

            // Quiosque: versão instalada vem dos metadados do AcessoTI.exe.
            TentarAtualizar(at, "configuracoes/versao_quiosque", Versao.DoExecutavel(_d.CaminhoExeQuiosque) ?? Config.VersaoQuiosque, _d.CaminhoExeQuiosque, false);

            // Agente: se trocar o próprio exe, precisa reiniciar (SCM).
            ResultadoAtualizar ra = TentarAtualizar(at, "configuracoes/versao_agente", _d.VersaoAgente, _d.CaminhoExeAgente, true);
            if (ra == ResultadoAtualizar.Atualizado) lock (_trava) _precisaReiniciar = true;
        }

        private ResultadoAtualizar TentarAtualizar(Atualizador at, string caminhoConfig, string versaoAtual, string caminhoExe, bool ehAgente)
        {
            try
            {
                if (string.IsNullOrEmpty(caminhoExe)) return ResultadoAtualizar.ConfigInvalida;
                ConfigAtualizacao cfg = ConfigAtualizacao.De(_fs.Get(caminhoConfig));
                return at.Atualizar(cfg, versaoAtual, caminhoExe);
            }
            catch (ErroFirestore ex) { Log.Aviso("Agente: atualizador (" + caminhoConfig + ") indisponível (" + ex.Message + ")"); return ResultadoAtualizar.ConfigInvalida; }
            catch (Exception ex) { Log.Erro("Agente: atualizador (" + caminhoConfig + ") erro", ex); return ResultadoAtualizar.FalhaTroca; }
        }

        /// <summary>Um ciclo completo. forcar=true roda heartbeat/drenagem/atualizador independentemente do agendamento (--uma-vez).</summary>
        public void Ciclo(bool forcar)
        {
            DateTime agora = _d.AgoraLocal();
            bool online = true;
            try { online = _d.TemInternet(); } catch { }

            if (online) GarantirIdentidadeERegistro();

            ConfigAgente cfg = online ? LerConfig() : new ConfigAgente();

            // Diagnóstico e trava de acesso remoto: local, roda todo ciclo (barato, não depende de rede).
            EstadoDiagnostico diag = AvaliarDiagnosticoERemoto(cfg);

            if (online && (forcar || agora >= _proxHeartbeat))
            {
                Heartbeat(diag);
                _proxHeartbeat = agora + TimeSpan.FromMinutes(cfg.IntervaloHeartbeatMin);
            }
            if (online && (forcar || agora >= _proxDrenagem))
            {
                Drenar();
                _proxDrenagem = agora + IntervaloDrenagem;
            }
            if (online && (forcar || agora >= _proxAtualizador))
            {
                CicloAtualizador();
                _proxAtualizador = agora + IntervaloAtualizador;
                try { _d.Relogio.Salvar(_d.ArquivoRelogio); } catch { }
            }
        }

        private static string DescreverProcessos(List<string> p)
        {
            if (p == null || p.Count == 0) return "";
            return string.Join(", ", p.ToArray());
        }
    }
}
