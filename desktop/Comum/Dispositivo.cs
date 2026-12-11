// Registro e estado do dispositivo em dispositivos/{uid} (contrato §1 e §2).
using System;
using System.Collections.Generic;

namespace AcessoTI.Comum
{
    public class EstadoDispositivo
    {
        public const string Pendente = "pendente";
        public const string Aprovado = "aprovado";
        public const string Revogado = "revogado";

        /// <summary>pendente | aprovado | revogado (valor fora disso do servidor vira pendente).</summary>
        public string StatusAprovacao = Pendente;
        /// <summary>Só preenchido (e validado) quando aprovado.</summary>
        public string EquipamentoId;
        public bool Criado;     // criado nesta chamada
        public Documento Doc;

        public bool EstaAprovado { get { return StatusAprovacao == Aprovado && EquipamentoId != null; } }
    }

    public class Dispositivo
    {
        /// <summary>Campos que o próprio dispositivo pode gravar, com o limite de tamanho das strings (0 = não-string).</summary>
        public static readonly Dictionary<string, int> CamposDoDispositivo = CriarCampos();

        private static Dictionary<string, int> CriarCampos()
        {
            Dictionary<string, int> c = new Dictionary<string, int>();
            c["tipo"] = 10; c["hostname"] = 80; c["mac_address"] = 64; c["sistema"] = 120;
            c["versao_quiosque"] = 20; c["versao_agente"] = 20; c["ultimo_contato"] = 0; c["criado_em"] = 0;
            c["ip_local"] = 64; c["usuario_windows"] = 100; c["disco_livre_gb"] = 0; c["disco_total_gb"] = 0;
            c["ram_livre_mb"] = 0; c["ram_total_mb"] = 0; c["uptime_horas"] = 0; c["bateria_pct"] = 0;
            c["diagnostico_ativo"] = 0; c["diagnostico_processos"] = 0; c["rustdesk_id"] = 32;
            c["remoto_bloqueado"] = 0; c["localizacao_disponivel"] = 0;
            return c;
        }

        private readonly ClienteFirestore _fs;
        private readonly string _uid;

        public Dispositivo(ClienteFirestore fs, string uid)
        {
            if (!ClienteFirestore.IdValido(uid)) throw new ArgumentException("uid inválido");
            _fs = fs;
            _uid = uid;
        }

        public string Caminho { get { return "dispositivos/" + _uid; } }

        /// <summary>Remove campos fora da lista do dispositivo, recorta strings, valida tipos. Nunca deixa passar campo da TI.</summary>
        public static Dictionary<string, object> Filtrar(IDictionary<string, object> campos, bool permitirCriadoEm)
        {
            Dictionary<string, object> r = new Dictionary<string, object>();
            if (campos == null) return r;
            foreach (KeyValuePair<string, object> kv in campos)
            {
                int max;
                if (!CamposDoDispositivo.TryGetValue(kv.Key, out max)) continue;
                if (kv.Key == "criado_em" && !permitirCriadoEm) continue;
                object v = kv.Value;
                if (kv.Key == "tipo")
                {
                    string t = v as string;
                    if (t != "notebook" && t != "desktop") continue;
                }
                if (max > 0)
                {
                    string s = v as string;
                    if (s == null) continue;
                    r[kv.Key] = SistemaInfo.Recortar(s, max);
                }
                else if (kv.Key == "diagnostico_processos")
                {
                    // Aceita List<string> ou List<object> (já filtrado antes); só itens string entram.
                    System.Collections.IEnumerable l = v as System.Collections.IEnumerable;
                    if (l == null || v is string) continue;
                    List<object> lista = new List<object>();
                    foreach (object o in l)
                    {
                        string s = o as string;
                        if (s == null) continue;
                        if (lista.Count >= 10) break;
                        lista.Add(SistemaInfo.Recortar(s, 60));
                    }
                    r[kv.Key] = lista;
                }
                else if (v is bool || v is DateTime || v is HoraServidor || v is int || v is long || v is double)
                {
                    r[kv.Key] = v;
                }
            }
            return r;
        }

        /// <summary>Código do dispositivo: 6 primeiros caracteres do uid em MAIÚSCULAS. null se sem uid.</summary>
        public static string CodigoDe(string uid)
        {
            if (string.IsNullOrEmpty(uid)) return null;
            string s = uid.Length <= 6 ? uid : uid.Substring(0, 6);
            return s.ToUpperInvariant();
        }

        public static EstadoDispositivo Interpretar(Documento d)
        {
            EstadoDispositivo e = new EstadoDispositivo();
            e.Doc = d;
            if (d == null) return e;
            string st = d.Texto("status_aprovacao");
            if (st == EstadoDispositivo.Aprovado || st == EstadoDispositivo.Revogado) e.StatusAprovacao = st;
            string eq = d.Texto("equipamento_id");
            if (e.StatusAprovacao == EstadoDispositivo.Aprovado && eq != null && eq.Length <= 64 && ClienteFirestore.IdValido(eq))
                e.EquipamentoId = eq;
            return e;
        }

        /// <summary>Lê o estado. null se o documento não existe. Lança ErroFirestore em falha.</summary>
        public EstadoDispositivo Ler()
        {
            Documento d = _fs.Get(Caminho);
            return d == null ? null : Interpretar(d);
        }

        /// <summary>Garante que dispositivos/{uid} existe (cria como pendente). Lança ErroFirestore em falha de rede etc.</summary>
        public EstadoDispositivo Garantir(IDictionary<string, object> camposIniciais)
        {
            EstadoDispositivo e = null;
            try { e = Ler(); }
            catch (ErroFirestore ex)
            {
                // Algumas regras negam leitura de doc inexistente: tenta criar mesmo assim.
                if (ex.Tipo != TipoErro.Negado) throw;
            }
            if (e != null) return e;

            // criado_em e ultimo_contato = REQUEST_TIME (contrato auditado): via commit (createDocument não tem
            // transforms). WriteCriar com currentDocument.exists=false = cria só se não existir (idempotente).
            Dictionary<string, object> c = Filtrar(camposIniciais, false);
            c["criado_em"] = HoraServidor.Valor;
            c["ultimo_contato"] = HoraServidor.Valor;
            c["status_aprovacao"] = EstadoDispositivo.Pendente;
            c["codigo"] = CodigoDe(_uid);   // o mesmo exibido no quiosque; a TI digita no painel para aprovar
            try
            {
                _fs.Commit(new object[] { ClienteFirestore.WriteCriar(Caminho, c) });
                Log.Info("Dispositivo registrado como pendente: " + _uid);
                EstadoDispositivo n = new EstadoDispositivo();
                n.Criado = true;
                return n;
            }
            catch (ErroFirestore ex)
            {
                // Corrida quiosque x agente ou precondição exists=false falhando: se o doc já existe, sucesso.
                if (ex.Tipo == TipoErro.JaExiste || ex.Tipo == TipoErro.Negado || ex.Tipo == TipoErro.Invalido)
                {
                    EstadoDispositivo x = null;
                    try { x = Ler(); } catch { }
                    if (x != null) return x;
                }
                throw;
            }
        }

        /// <summary>
        /// Atualiza só campos do dispositivo, com ultimo_contato = REQUEST_TIME (nunca hora do cliente).
        /// Vai por commit (REST PATCH não suporta transforms). Lança ErroFirestore; o chamador trata 403
        /// (intervalo &lt; 60 s / não aprovado) como "próximo ciclo".
        /// </summary>
        public void Atualizar(IDictionary<string, object> campos)
        {
            Dictionary<string, object> c = Filtrar(campos, false);
            if (c.Count == 0) return;
            c["ultimo_contato"] = HoraServidor.Valor;   // sempre REQUEST_TIME
            _fs.Commit(new object[] { ClienteFirestore.WriteAtualizar(Caminho, c, true, false) });
        }
    }
}

namespace AcessoTI.Comum
{
    /// <summary>
    /// Regra de escrita do próprio dispositivo em dispositivos/{uid} (heartbeat e afins), espelho das regras:
    ///  - aprovado → mínimo 60 s entre ultimo_contato (o agente usa intervalo ≥ 5 min; 403 eventual é tolerado);
    ///  - pendente → mínimo 6 h entre ultimo_contato;
    ///  - revogado → nenhuma escrita.
    /// </summary>
    public static class RegraHeartbeat
    {
        public static readonly TimeSpan MinimoAprovado = TimeSpan.FromSeconds(60);
        public static readonly TimeSpan MinimoPendente = TimeSpan.FromHours(6);

        /// <summary>
        /// Pode tentar escrever agora? estado = leitura fresca (null = documento inexistente → false, falta registrar).
        /// ultimoSucessoUtc = último heartbeat bem-sucedido conhecido localmente; também vale o ultimo_contato do documento
        /// (registro ou escrita do quiosque contam para o servidor). agoraUtc = relógio corrigido.
        /// </summary>
        public static bool PodeEscrever(EstadoDispositivo estado, DateTime? ultimoSucessoUtc, DateTime agoraUtc)
        {
            if (estado == null) return false;
            if (estado.StatusAprovacao == EstadoDispositivo.Revogado) return false;
            if (estado.StatusAprovacao == EstadoDispositivo.Aprovado) return true;
            DateTime? ultimo = ultimoSucessoUtc;
            DateTime? doc = estado.Doc != null ? estado.Doc.Data("ultimo_contato") : null;
            if (doc.HasValue && (!ultimo.HasValue || doc.Value > ultimo.Value)) ultimo = doc;
            return !ultimo.HasValue || agoraUtc - ultimo.Value >= MinimoPendente;
        }
    }

    /// <summary>Deixa passar um aviso no máximo uma vez por intervalo (evita log repetido a cada ciclo).</summary>
    public class AvisoLimitado
    {
        private readonly Func<DateTime> _agora;
        private readonly TimeSpan _intervalo;
        private DateTime? _ultimo;
        private readonly object _trava = new object();

        public AvisoLimitado(TimeSpan intervalo, Func<DateTime> agoraUtc)
        {
            _intervalo = intervalo;
            _agora = agoraUtc ?? delegate() { return DateTime.UtcNow; };
        }

        public int Registrados { get; private set; }

        /// <summary>Registra Log.Aviso se já passou o intervalo desde o último; devolve true se registrou.</summary>
        public bool Avisar(string mensagem)
        {
            lock (_trava)
            {
                DateTime agora = _agora();
                if (_ultimo.HasValue && agora - _ultimo.Value < _intervalo && agora >= _ultimo.Value) return false;
                _ultimo = agora;
                Registrados++;
            }
            Log.Aviso(mensagem);
            return true;
        }
    }
}
