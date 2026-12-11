// RustDesk: leitura do ID (campo rustdesk_id do painel) e trava operacional do acesso remoto.
//
// Contexto (confirmado pela TI): os notebooks programam/parametrizam centrais eletronicas de motores de
// caminhao. Uma sessao remota no meio dessa gravacao pode danificar a central. Por isso, enquanto o software
// de diagnostico estiver aberto, o acesso remoto fica suspenso para todos (inclusive a propria TI).
//
// Controle administrativo, nao oculto:
//  - configuravel no painel (configuracoes/agente.bloquear_remoto_em_diagnostico, padrao true);
//  - estado publicado no painel (dispositivos/{uid}.remoto_bloqueado e diagnostico_processos);
//  - cada suspensao/retomada registrada em agente.log com hora e motivo;
//  - age so sobre o servico chamado exatamente "RustDesk" (ferramenta da propria empresa); nunca mata processos;
//  - so retoma o servico se foi o agente que o suspendeu (lembrado em arquivo de estado em ProgramData).
using System;
using System.Collections.Generic;
using System.IO;
using System.ServiceProcess;
using System.Text.RegularExpressions;
using AcessoTI.Comum;

namespace AcessoTI.Agente
{
    public enum EstadoServico { NaoExiste, Parado, Rodando, EmTransicao, Desconhecido }

    /// <summary>Controle de servicos do Windows (abstraido para teste).</summary>
    public interface IServicos
    {
        EstadoServico Estado(string nome);
        /// <summary>Pede a parada e espera ate o tempo dado. true se ficou parado. Nunca lanca.</summary>
        bool Parar(string nome, TimeSpan espera);
        /// <summary>Pede o inicio e espera ate o tempo dado. true se ficou rodando. Nunca lanca.</summary>
        bool Iniciar(string nome, TimeSpan espera);
    }

    public class ServicosWindows : IServicos
    {
        public EstadoServico Estado(string nome)
        {
            ServiceController sc = null;
            try
            {
                sc = new ServiceController(nome);
                switch (sc.Status)
                {
                    case ServiceControllerStatus.Stopped: return EstadoServico.Parado;
                    case ServiceControllerStatus.Running: return EstadoServico.Rodando;
                    case ServiceControllerStatus.StartPending:
                    case ServiceControllerStatus.StopPending:
                    case ServiceControllerStatus.ContinuePending:
                    case ServiceControllerStatus.PausePending:
                    case ServiceControllerStatus.Paused: return EstadoServico.EmTransicao;
                    default: return EstadoServico.Desconhecido;
                }
            }
            catch (InvalidOperationException) { return EstadoServico.NaoExiste; } // serviço não instalado
            catch (Exception ex) { Log.Aviso("Serviço " + nome + ": estado indisponível (" + ex.GetType().Name + ")"); return EstadoServico.Desconhecido; }
            finally { if (sc != null) try { sc.Dispose(); } catch { } }
        }

        public bool Parar(string nome, TimeSpan espera)
        {
            ServiceController sc = null;
            try
            {
                sc = new ServiceController(nome);
                if (sc.Status == ServiceControllerStatus.Stopped) return true;
                if (!sc.CanStop) return false;
                sc.Stop();
                sc.WaitForStatus(ServiceControllerStatus.Stopped, espera);
                sc.Refresh();
                return sc.Status == ServiceControllerStatus.Stopped;
            }
            catch (Exception ex) { Log.Aviso("Serviço " + nome + ": não parou (" + ex.GetType().Name + ")"); return false; }
            finally { if (sc != null) try { sc.Dispose(); } catch { } }
        }

        public bool Iniciar(string nome, TimeSpan espera)
        {
            ServiceController sc = null;
            try
            {
                sc = new ServiceController(nome);
                if (sc.Status == ServiceControllerStatus.Running) return true;
                sc.Start();
                sc.WaitForStatus(ServiceControllerStatus.Running, espera);
                sc.Refresh();
                return sc.Status == ServiceControllerStatus.Running;
            }
            catch (Exception ex) { Log.Aviso("Serviço " + nome + ": não iniciou (" + ex.GetType().Name + ")"); return false; }
            finally { if (sc != null) try { sc.Dispose(); } catch { } }
        }
    }

    /// <summary>Abstrai o sistema de arquivos para ler os .toml e gravar o estado (testes usam uma pasta temporária).</summary>
    public interface IArquivosRemoto
    {
        string LerTexto(string caminho);   // null se não existe/ilegível
        bool Existe(string caminho);
        void GravarTexto(string caminho, string texto);
        void Apagar(string caminho);
    }

    public class ArquivosRemotoReais : IArquivosRemoto
    {
        public const long TamanhoMaximoToml = 1024 * 1024;

        public string LerTexto(string caminho)
        {
            try { if (!File.Exists(caminho)) return null; return Arquivos.LerTexto(caminho, TamanhoMaximoToml); }
            catch { return null; }
        }
        public bool Existe(string caminho) { try { return File.Exists(caminho); } catch { return false; } }
        public void GravarTexto(string caminho, string texto) { Arquivos.GravarTextoAtomico(caminho, texto); }
        public void Apagar(string caminho) { try { if (File.Exists(caminho)) File.Delete(caminho); } catch { } }
    }

    public static class RustDesk
    {
        public const string NomeServico = "RustDesk";
        public static readonly TimeSpan EsperaServico = TimeSpan.FromSeconds(20);
        private static readonly Regex _idValido = new Regex("^[A-Za-z0-9]{1,32}$", RegexOptions.Compiled);

        /// <summary>Extrai e valida o ID de um conteúdo de RustDesk.toml/RustDesk2.toml. null se não achar id válido.</summary>
        public static string ExtrairId(string toml)
        {
            if (string.IsNullOrEmpty(toml) || toml.Length > 1024 * 1024) return null;
            foreach (string linhaBruta in toml.Split('\n'))
            {
                string linha = linhaBruta.Trim();
                if (linha.Length == 0 || linha[0] == '#') continue;
                int eq = linha.IndexOf('=');
                if (eq <= 0) continue;
                string chave = linha.Substring(0, eq).Trim().ToLowerInvariant();
                if (chave != "id") continue;
                string val = linha.Substring(eq + 1).Trim();
                if (val.Length >= 2 && val[0] == '"' && val[val.Length - 1] == '"') val = val.Substring(1, val.Length - 2);
                val = val.Trim();
                if (_idValido.IsMatch(val)) return val;
                return null; // achou a chave id mas o valor é inválido: não continua procurando
            }
            return null;
        }

        public static bool IdValido(string id) { return id != null && _idValido.IsMatch(id); }

        private static readonly string[] NomesToml = { "RustDesk2.toml", "RustDesk.toml" };

        private static string Windir()
        {
            string windir = null;
            try { windir = Environment.GetEnvironmentVariable("WINDIR") ?? Environment.GetFolderPath(Environment.SpecialFolder.Windows); } catch { }
            return string.IsNullOrEmpty(windir) ? @"C:\Windows" : windir;
        }

        /// <summary>
        /// .toml nos perfis de SISTEMA (só SYSTEM/Administradores gravam): conta de serviço LocalService (onde o
        /// RustDesk instalado como serviço guarda a config) e o perfil do LocalSystem (System32 e SysWOW64).
        /// </summary>
        public static List<string> CaminhosSistema()
        {
            string windir = Windir();
            List<string> c = new List<string>();
            string[] perfis = {
                Path.Combine(windir, @"ServiceProfiles\LocalService\AppData\Roaming\RustDesk\config"),
                Path.Combine(windir, @"System32\config\systemprofile\AppData\Roaming\RustDesk\config"),
                Path.Combine(windir, @"SysWOW64\config\systemprofile\AppData\Roaming\RustDesk\config")
            };
            foreach (string p in perfis) foreach (string n in NomesToml) c.Add(Path.Combine(p, n));
            return c;
        }

        /// <summary>.toml em %APPDATA% do usuário atual e dos perfis em C:\Users (gravável pelo próprio usuário).</summary>
        public static List<string> CaminhosUsuarios()
        {
            List<string> c = new List<string>();
            string unidade = null;
            try { unidade = Path.GetPathRoot(Windir()); } catch { }
            if (string.IsNullOrEmpty(unidade)) unidade = @"C:\";
            List<string> roamings = new List<string>();
            try { string ap = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData); if (!string.IsNullOrEmpty(ap)) roamings.Add(ap); } catch { }
            try
            {
                string users = Path.Combine(unidade, "Users");
                if (Directory.Exists(users))
                    foreach (string u in Directory.GetDirectories(users))
                        roamings.Add(Path.Combine(u, @"AppData\Roaming"));
            }
            catch { }
            foreach (string roaming in roamings)
            {
                string cfg = Path.Combine(roaming, @"RustDesk\config");
                foreach (string n in NomesToml) c.Add(Path.Combine(cfg, n));
            }
            return c;
        }

        /// <summary>Todos os caminhos (sistema primeiro, depois usuários). Mantido para compatibilidade.</summary>
        public static List<string> CaminhosConhecidos()
        {
            List<string> c = CaminhosSistema();
            c.AddRange(CaminhosUsuarios());
            return c;
        }

        /// <summary>Primeiro ID válido encontrado nos caminhos dados (best-effort). null se nenhum.</summary>
        public static string LerId(IArquivosRemoto arq, IEnumerable<string> caminhos)
        {
            if (arq == null || caminhos == null) return null;
            HashSet<string> vistos = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string caminho in caminhos)
            {
                if (string.IsNullOrEmpty(caminho) || !vistos.Add(caminho)) continue;
                string id;
                try { id = ExtrairId(arq.LerTexto(caminho)); }
                catch { id = null; }
                if (id != null) return id;
            }
            return null;
        }

        /// <summary>
        /// Lê o ID conforme o modo de instalação:
        ///  - serviço "RustDesk" existe (qualquer estado, inclusive Desconhecido) → SOMENTE perfis de sistema.
        ///    Um usuário comum não consegue plantar um ID falso no painel gravando no próprio %APPDATA%;
        ///  - serviço não existe (RustDesk portátil) → sistema e depois perfis de usuário, com Portatil=true
        ///    (o ID vem de arquivo gravável pelo usuário; o chamador registra isso no log).
        /// </summary>
        public static LeituraId LerIdConformeModo(IArquivosRemoto arq, EstadoServico estadoServico,
            IEnumerable<string> caminhosSistema, IEnumerable<string> caminhosUsuarios)
        {
            LeituraId r = new LeituraId();
            r.ServicoExiste = estadoServico != EstadoServico.NaoExiste;
            r.Id = LerId(arq, caminhosSistema);
            if (r.Id != null) { r.Origem = OrigemId.PerfilSistema; return r; }
            if (r.ServicoExiste) { r.Origem = OrigemId.Nenhuma; return r; }
            r.Id = LerId(arq, caminhosUsuarios);
            r.Origem = r.Id != null ? OrigemId.PerfilUsuario : OrigemId.Nenhuma;
            return r;
        }

        public static LeituraId LerIdReal(IServicos servicos)
        {
            EstadoServico est = EstadoServico.Desconhecido;
            try { if (servicos != null) est = servicos.Estado(NomeServico); } catch { }
            try { return LerIdConformeModo(new ArquivosRemotoReais(), est, CaminhosSistema(), CaminhosUsuarios()); }
            catch (Exception ex) { Log.Aviso("RustDesk: falha ao ler ID (" + ex.GetType().Name + ")"); return new LeituraId(); }
        }
    }

    public enum OrigemId { Nenhuma, PerfilSistema, PerfilUsuario }

    public class LeituraId
    {
        public string Id;
        public OrigemId Origem = OrigemId.Nenhuma;
        public bool ServicoExiste;
        /// <summary>ID lido de perfil de usuário (sem serviço instalado): gravável pelo usuário, só informativo.</summary>
        public bool Portatil { get { return Origem == OrigemId.PerfilUsuario; } }

        /// <summary>Resumo estável para log (só registra quando muda).</summary>
        public string Resumo()
        {
            return "servico=" + (ServicoExiste ? "sim" : "nao") + " origem=" + Origem + " id=" + (Id ?? "-");
        }
    }

    /// <summary>
    /// Aplica a trava de acesso remoto conforme o diagnóstico. Guarda em arquivo de estado se FOI o agente que
    /// suspendeu o serviço, para só então retomá-lo ao fim do diagnóstico.
    /// </summary>
    public class TravaRemoto
    {
        private readonly IServicos _servicos;
        private readonly IArquivosRemoto _arq;
        private readonly string _arquivoEstado;
        private readonly string _nomeServico;
        private readonly TimeSpan _espera;

        public TravaRemoto(IServicos servicos, IArquivosRemoto arq, string arquivoEstado)
            : this(servicos, arq, arquivoEstado, RustDesk.NomeServico, RustDesk.EsperaServico) { }

        public TravaRemoto(IServicos servicos, IArquivosRemoto arq, string arquivoEstado, string nomeServico, TimeSpan espera)
        {
            _servicos = servicos;
            _arq = arq;
            _arquivoEstado = arquivoEstado;
            _nomeServico = nomeServico;
            _espera = espera;
        }

        private bool AgenteSuspendeu { get { return _arq.Existe(_arquivoEstado); } }

        private void MarcarAgenteSuspendeu(string motivo)
        {
            try
            {
                Dictionary<string, object> d = new Dictionary<string, object>();
                d["servico"] = _nomeServico;
                d["quando"] = ValorFirestore.FormatarTimestamp(Relogio.Global.AgoraUtc());
                d["motivo"] = motivo;
                _arq.GravarTexto(_arquivoEstado, Json.Serializar(d));
            }
            catch (Exception ex) { Log.Aviso("TravaRemoto: não gravou estado (" + ex.GetType().Name + ")"); }
        }

        private void LimparMarca() { try { _arq.Apagar(_arquivoEstado); } catch { } }

        /// <summary>
        /// Avalia e aplica. Devolve true se o acesso remoto está bloqueado agora (para publicar em remoto_bloqueado).
        /// bloquearConfig=false desativa a trava (e retoma o serviço se o agente o havia suspendido).
        /// </summary>
        public bool Avaliar(bool diagnosticoAtivo, bool bloquearConfig, string descricaoDiagnostico)
        {
            EstadoServico est;
            try { est = _servicos.Estado(_nomeServico); }
            catch { est = EstadoServico.Desconhecido; }

            if (est == EstadoServico.NaoExiste)
            {
                // Sem o serviço não há o que suspender; limpa qualquer marca velha.
                if (AgenteSuspendeu) LimparMarca();
                return false;
            }

            bool deveBloquear = diagnosticoAtivo && bloquearConfig;

            if (deveBloquear)
            {
                if (est == EstadoServico.Parado)
                {
                    // Já parado: se não fomos nós, não reivindicamos (não religaremos algo que não paramos).
                    return AgenteSuspendeu;
                }
                if (est == EstadoServico.EmTransicao || est == EstadoServico.Desconhecido)
                    return AgenteSuspendeu; // tenta de novo no próximo ciclo
                // Rodando → suspender.
                Log.Info("Acesso remoto SUSPENSO (diagnóstico ativo: " + SistemaInfo.Recortar(descricaoDiagnostico ?? "", 120) +
                    "). Serviço " + _nomeServico + " será parado para proteger a gravação da central.");
                MarcarAgenteSuspendeu(descricaoDiagnostico);   // marca ANTES de parar (se cair no meio, religa depois)
                bool parou = _servicos.Parar(_nomeServico, _espera);
                if (!parou) Log.Aviso("Acesso remoto: não confirmou a parada do serviço " + _nomeServico + " (tenta no próximo ciclo)");
                return true; // intenção de bloqueio publicada mesmo se a parada ainda não confirmou
            }

            // Não deve bloquear: retomar SÓ se fomos nós que suspendemos.
            if (AgenteSuspendeu)
            {
                if (est == EstadoServico.Parado)
                {
                    Log.Info("Diagnóstico encerrado: retomando o acesso remoto (serviço " + _nomeServico + ") — foi o agente que havia parado.");
                    bool iniciou = _servicos.Iniciar(_nomeServico, _espera);
                    if (iniciou) { LimparMarca(); return false; }
                    Log.Aviso("Acesso remoto: não confirmou o início do serviço " + _nomeServico + " (tenta no próximo ciclo)");
                    return false; // não está mais bloqueado por nós; marca fica para nova tentativa
                }
                if (est == EstadoServico.Rodando) { LimparMarca(); return false; } // alguém já religou
                return false;
            }
            return false; // serviço parado/rodando sem ser por nós: não mexe
        }
    }
}
