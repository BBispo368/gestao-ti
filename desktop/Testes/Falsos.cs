// Dublês de teste: Firestore + Auth em memória (IHttp), protetor DPAPI falso, relógio e GPS falsos.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;
using AcessoTI.Comum;

namespace AcessoTI.Testes
{
    public class RelogioFalso
    {
        public DateTime Agora = new DateTime(2026, 11, 16, 12, 0, 0, DateTimeKind.Utc);
        public void Avancar(TimeSpan t) { Agora = Agora + t; }
        public DateTime Ler() { return Agora; }
    }

    public class ProtetorFalso : IProtetor
    {
        private static readonly byte[] Cabecalho = Encoding.ASCII.GetBytes("PF1");

        public byte[] Proteger(byte[] dados)
        {
            byte[] r = new byte[dados.Length + 3];
            Array.Copy(Cabecalho, r, 3);
            for (int i = 0; i < dados.Length; i++) r[i + 3] = (byte)(dados[i] ^ 0x5A);
            return r;
        }

        public byte[] Desproteger(byte[] dados)
        {
            if (dados.Length < 3 || dados[0] != Cabecalho[0] || dados[1] != Cabecalho[1] || dados[2] != Cabecalho[2])
                throw new CryptographicException("não decifra");
            byte[] r = new byte[dados.Length - 3];
            for (int i = 0; i < r.Length; i++) r[i] = (byte)(dados[i + 3] ^ 0x5A);
            return r;
        }
    }

    public class LeitorLocalizacaoFalso : ILeitorLocalizacao
    {
        public bool Disponivel = true;
        public Posicao Atual;
        public bool Iniciar() { return Disponivel; }
        public Posicao Ler() { return Atual; }
        public void Parar() { }
    }

    /// <summary>
    /// Simula Auth (signUp/refresh) e Firestore REST (GET, PATCH, POST documentId, :commit atômico com
    /// precondições e REQUEST_TIME) + um subconjunto das regras do contrato (dispositivo aprovado, sem "nome").
    /// </summary>
    public class FirestoreFalso : IHttp
    {
        public const string Raiz = "projects/gestao-ti-bd/databases/(default)/documents";
        private readonly object _trava = new object();

        public Dictionary<string, Dictionary<string, object>> Docs = new Dictionary<string, Dictionary<string, object>>();
        public List<Requisicao> Requisicoes = new List<Requisicao>();
        public List<IList> Commits = new List<IList>();
        public bool SemRede;
        public bool Regras = true;
        /// <summary>Como nas regras reais: create repetido vira "update" e é negado (403). false → 409 ALREADY_EXISTS.</summary>
        public bool ReenvioCreate403 = true;
        public Func<Requisicao, Resposta> Interceptar;
        public Func<DateTime> Agora = delegate() { return DateTime.UtcNow; };
        public int ExpiraEm = 3600;
        public int SignUps, Refreshes;
        /// <summary>Regra auditada (APROVADO): nega update do dispositivo com menos de N s desde o último ultimo_contato (0 = desligado).</summary>
        public int MinSegundosEntreHeartbeat = 60;
        /// <summary>Regra (PENDENTE): mínimo entre ultimo_contato. Padrão 6 h, como nas regras. 0 = desligado.</summary>
        public int MinSegundosPendente = 6 * 3600;
        /// <summary>Updates do dispositivo negados por intervalo/status (para os testes).</summary>
        public int HeartbeatsNegados;
        private readonly Dictionary<string, DateTime> _ultimoContato = new Dictionary<string, DateTime>();

        private static readonly string[] CamposDispUpdate = {
            "tipo", "hostname", "mac_address", "sistema", "versao_quiosque", "versao_agente",
            "ultimo_contato", "ip_local", "usuario_windows", "disco_livre_gb", "disco_total_gb",
            "ram_livre_mb", "ram_total_mb", "uptime_horas", "bateria_pct", "diagnostico_ativo",
            "diagnostico_processos", "rustdesk_id", "remoto_bloqueado", "localizacao_disponivel" };

        private int _seq;
        private readonly Dictionary<string, string> _idTokens = new Dictionary<string, string>();   // idToken → uid
        private readonly Dictionary<string, string> _refresh = new Dictionary<string, string>();    // refresh → uid

        // ------------- utilitários para os testes -------------
        public void Definir(string caminho, Dictionary<string, object> camposNet)
        {
            lock (_trava) Docs[caminho] = ValorFirestore.CodificarCampos(camposNet);
        }

        public Dictionary<string, object> Ler(string caminho)
        {
            lock (_trava)
            {
                Dictionary<string, object> f;
                if (!Docs.TryGetValue(caminho, out f)) return null;
                return ValorFirestore.DecodificarCampos(Json.Obj(Json.Desserializar(Json.Serializar(f))));
            }
        }

        public List<string> Caminhos(string prefixo)
        {
            List<string> r = new List<string>();
            lock (_trava) foreach (string k in Docs.Keys) if (k.StartsWith(prefixo)) r.Add(k);
            return r;
        }

        public int Contar(string metodo, string trechoUrl)
        {
            int n = 0;
            lock (_trava) foreach (Requisicao q in Requisicoes) if (q.Metodo == metodo && q.Url.Contains(trechoUrl)) n++;
            return n;
        }

        public static Resposta ErroJson(int status, string statusApi, string msg)
        {
            return new Resposta(status, "{\"error\":{\"code\":" + status + ",\"message\":\"" + msg + "\",\"status\":\"" + statusApi + "\"}}");
        }

        // ------------- IHttp -------------
        public Resposta Enviar(Requisicao req)
        {
            lock (_trava)
            {
                Requisicoes.Add(req);
                if (SemRede) return Resposta.FalhaRede("sem rede (teste)");
                if (Interceptar != null)
                {
                    Resposta x = Interceptar(req);
                    if (x != null) return x;
                }
                if (req.Url.StartsWith(Config.UrlSignUp)) return SignUp();
                if (req.Url.StartsWith(Config.UrlRefresh)) return Refresh(req);
                if (req.Url.StartsWith(Config.UrlFirestore + Raiz)) return Firestore(req);
                return new Resposta(404, "{}");
            }
        }

        private Resposta SignUp()
        {
            SignUps++;
            _seq++;
            string uid = "uidTeste" + _seq;
            string id = "eyJteste" + _seq + "aaaaaaaa.bbbbbbbbbb.cc";
            string rt = "rt-" + uid + "-" + _seq;
            _idTokens[id] = uid;
            _refresh[rt] = uid;
            return new Resposta(200, "{\"idToken\":\"" + id + "\",\"refreshToken\":\"" + rt + "\",\"localId\":\"" + uid +
                                     "\",\"expiresIn\":\"" + ExpiraEm + "\"}");
        }

        private Resposta Refresh(Requisicao req)
        {
            Refreshes++;
            string rt = null;
            foreach (string par in (req.Corpo ?? "").Split('&'))
                if (par.StartsWith("refresh_token=")) rt = Uri.UnescapeDataString(par.Substring(14));
            string uid;
            if (rt == null || !_refresh.TryGetValue(rt, out uid))
                return ErroJson(400, "INVALID_ARGUMENT", "INVALID_REFRESH_TOKEN");
            _seq++;
            string id = "eyJrefr" + _seq + "aaaaaaaa.bbbbbbbbbb.cc";
            _idTokens[id] = uid;
            return new Resposta(200, "{\"id_token\":\"" + id + "\",\"refresh_token\":\"" + rt + "\",\"user_id\":\"" + uid +
                                     "\",\"expires_in\":\"" + ExpiraEm + "\"}");
        }

        public void InvalidarTokens() { lock (_trava) _idTokens.Clear(); }

        private Resposta Firestore(Requisicao req)
        {
            string auth;
            string uid = null;
            if (req.Cabecalhos.TryGetValue("Authorization", out auth) && auth.StartsWith("Bearer "))
                _idTokens.TryGetValue(auth.Substring(7), out uid);
            if (uid == null) return ErroJson(401, "UNAUTHENTICATED", "token");

            string resto = req.Url.Substring((Config.UrlFirestore + Raiz).Length);
            string query = "";
            int q = resto.IndexOf('?');
            if (q >= 0) { query = resto.Substring(q + 1); resto = resto.Substring(0, q); }

            if (resto == ":commit" && req.Metodo == "POST") return Commit(req.Corpo, uid);
            if (!resto.StartsWith("/")) return ErroJson(400, "INVALID_ARGUMENT", "url");
            string caminho = resto.Substring(1);

            if (req.Metodo == "GET")
            {
                Dictionary<string, object> f;
                bool tem = Docs.TryGetValue(caminho, out f);
                if (Regras)
                {
                    // equipamentos: só o dispositivo dono (device_uid); movimentacoes: só get da própria.
                    if (caminho.StartsWith("equipamentos/") || caminho.StartsWith("movimentacoes/"))
                    {
                        string campo = caminho.StartsWith("equipamentos/") ? "device_uid" : "dispositivo_uid";
                        if (!tem || Json.Str(Json.Obj(f, campo), "stringValue") != uid)
                            return ErroJson(403, "PERMISSION_DENIED", "leitura");
                    }
                    else if (caminho.StartsWith("dispositivos/") && caminho != "dispositivos/" + uid)
                        return ErroJson(403, "PERMISSION_DENIED", "leitura");
                }
                if (!tem) return ErroJson(404, "NOT_FOUND", "no doc");
                return new Resposta(200, DocJson(caminho, f));
            }
            if (req.Metodo == "PATCH")
            {
                List<string> mask = new List<string>();
                bool exigir = false;
                foreach (string par in query.Split('&'))
                {
                    if (par.StartsWith("updateMask.fieldPaths=")) mask.Add(Uri.UnescapeDataString(par.Substring(22)));
                    if (par == "currentDocument.exists=true") exigir = true;
                }
                if (Regras && caminho.StartsWith("dispositivos/") && caminho != "dispositivos/" + uid)
                    return ErroJson(403, "PERMISSION_DENIED", "outro dispositivo");
                foreach (string m in mask)
                    if (m == "status_aprovacao" || m == "equipamento_id" || m.StartsWith("aprovado_") || m == "observacoes" || m == "criado_em")
                        return ErroJson(403, "PERMISSION_DENIED", "campo da TI");
                bool existe = Docs.ContainsKey(caminho);
                if (exigir && !existe) return ErroJson(404, "NOT_FOUND", "no doc");
                Dictionary<string, object> campos = Json.Obj(Json.DesserializarObjeto(req.Corpo), "fields") ?? new Dictionary<string, object>();
                Dictionary<string, object> alvo = existe ? new Dictionary<string, object>(Docs[caminho]) : new Dictionary<string, object>();
                foreach (string m in mask) { if (campos.ContainsKey(m)) alvo[m] = campos[m]; else alvo.Remove(m); }
                Docs[caminho] = alvo;
                return new Resposta(200, DocJson(caminho, alvo));
            }
            if (req.Metodo == "POST")
            {
                string id = null;
                foreach (string par in query.Split('&'))
                    if (par.StartsWith("documentId=")) id = Uri.UnescapeDataString(par.Substring(11));
                if (id == null) return ErroJson(400, "INVALID_ARGUMENT", "sem id");
                string c = caminho + "/" + id;
                if (Docs.ContainsKey(c)) return ErroJson(409, "ALREADY_EXISTS", "Document already exists");
                Dictionary<string, object> campos = Json.Obj(Json.DesserializarObjeto(req.Corpo), "fields") ?? new Dictionary<string, object>();
                if (Regras && caminho == "dispositivos")
                {
                    if (id != uid) return ErroJson(403, "PERMISSION_DENIED", "id != uid");
                    string st = Json.Str(Json.Obj(campos, "status_aprovacao"), "stringValue");
                    if (st != "pendente" || campos.ContainsKey("equipamento_id")) return ErroJson(403, "PERMISSION_DENIED", "create inválido");
                    if (Json.Str(Json.Obj(campos, "codigo"), "stringValue") != CodigoEsperado(uid)) return ErroJson(403, "PERMISSION_DENIED", "codigo");
                }
                Docs[c] = campos;
                return new Resposta(200, DocJson(c, campos));
            }
            return ErroJson(400, "INVALID_ARGUMENT", "método");
        }

        private static string DocJson(string caminho, Dictionary<string, object> f)
        {
            Dictionary<string, object> d = new Dictionary<string, object>();
            d["name"] = Raiz + "/" + caminho;
            d["fields"] = f;
            return Json.Serializar(d);
        }

        /// <summary>Regra: codigo == uid[0:6].upper().</summary>
        public static string CodigoEsperado(string uid)
        {
            if (string.IsNullOrEmpty(uid)) return null;
            return (uid.Length <= 6 ? uid : uid.Substring(0, 6)).ToUpperInvariant();
        }

        private string DeviceEquip(string uid)
        {
            Dictionary<string, object> dv;
            if (!Docs.TryGetValue("dispositivos/" + uid, out dv)) return null;
            if (Json.Str(Json.Obj(dv, "status_aprovacao"), "stringValue") != "aprovado") return null;
            return Json.Str(Json.Obj(dv, "equipamento_id"), "stringValue");
        }

        /// <summary>Último ultimo_contato: o gravado por escrita do próprio falso, senão o do documento (Definir).</summary>
        private bool UltimoContatoDe(string caminho, Dictionary<string, Dictionary<string, object>> docs, out DateTime ultimo)
        {
            if (_ultimoContato.TryGetValue(caminho, out ultimo)) return true;
            Dictionary<string, object> d;
            if (docs.TryGetValue(caminho, out d) && d.ContainsKey("ultimo_contato"))
            {
                object v = ValorFirestore.Decodificar(d["ultimo_contato"]);
                if (v is DateTime) { ultimo = (DateTime)v; return true; }
            }
            return false;
        }

        private Resposta Commit(string corpo, string uid)
        {
            Dictionary<string, object> d = Json.DesserializarObjeto(corpo);
            IList writes = Json.Lista(d, "writes");
            if (writes == null) return ErroJson(400, "INVALID_ARGUMENT", "writes");
            Dictionary<string, Dictionary<string, object>> novo = new Dictionary<string, Dictionary<string, object>>(Docs);
            string equipDisp = DeviceEquip(uid);
            foreach (object wo in writes)
            {
                Dictionary<string, object> w = Json.Obj(wo);
                Dictionary<string, object> up = Json.Obj(w, "update");
                string nome = Json.Str(up, "name");
                if (nome == null || !nome.StartsWith(Raiz + "/")) return ErroJson(400, "INVALID_ARGUMENT", "name");
                string caminho = nome.Substring(Raiz.Length + 1);
                if (!ClienteFirestore.CaminhoValido(caminho)) return ErroJson(400, "INVALID_ARGUMENT", "caminho");
                Dictionary<string, object> campos = Json.Obj(up, "fields") ?? new Dictionary<string, object>();
                bool? exists = Json.Bool(Json.Obj(w, "currentDocument"), "exists");
                bool existe = novo.ContainsKey(caminho);
                if (exists == false && existe)
                {
                    if (Regras && ReenvioCreate403) return ErroJson(403, "PERMISSION_DENIED", "create repetido avaliado como update");
                    return ErroJson(409, "ALREADY_EXISTS", "Document already exists");
                }
                if (exists == true && !existe) return ErroJson(404, "NOT_FOUND", "No document to update");
                IList mask = Json.Lista(Json.Obj(w, "updateMask"), "fieldPaths");
                IList transf = Json.Lista(w, "updateTransforms");

                if (Regras)
                {
                    if (caminho.StartsWith("movimentacoes/"))
                    {
                        if (equipDisp == null) return ErroJson(403, "PERMISSION_DENIED", "não aprovado");
                        string[] permitidos = { "equipamento_id", "equipamento_nome", "usuario_nome", "usuario_setor", "nome_pc",
                                                "mac_address", "acao", "timestamp", "origem", "observacoes", "dispositivo_uid", "registrado_em" };
                        foreach (string k in campos.Keys) if (Array.IndexOf(permitidos, k) < 0) return ErroJson(403, "PERMISSION_DENIED", "campo " + k);
                        string acao = Json.Str(Json.Obj(campos, "acao"), "stringValue");
                        if (Array.IndexOf(new string[] { "login", "logoff", "login_offline", "bypass", "auto_logoff" }, acao) < 0)
                            return ErroJson(403, "PERMISSION_DENIED", "acao");
                        object tsv = ValorFirestore.Decodificar(campos["timestamp"]);
                        if (!(tsv is DateTime) || (DateTime)tsv > Agora().AddMinutes(5)) return ErroJson(403, "PERMISSION_DENIED", "timestamp");
                        if (string.IsNullOrEmpty(Json.Str(Json.Obj(campos, "equipamento_id"), "stringValue"))) return ErroJson(403, "PERMISSION_DENIED", "equip vazio");
                        if (Json.Str(Json.Obj(campos, "equipamento_id"), "stringValue") != equipDisp) return ErroJson(403, "PERMISSION_DENIED", "equip");
                        if (Json.Str(Json.Obj(campos, "dispositivo_uid"), "stringValue") != uid) return ErroJson(403, "PERMISSION_DENIED", "uid");
                        bool temReg = false;
                        if (transf != null) foreach (object t in transf) if (Json.Str(Json.Obj(t), "fieldPath") == "registrado_em") temReg = true;
                        if (!temReg) return ErroJson(403, "PERMISSION_DENIED", "registrado_em");
                        if (campos.Count + 1 > 16) return ErroJson(403, "PERMISSION_DENIED", ">16");
                    }
                    else if (caminho.StartsWith("equipamentos/"))
                    {
                        if (equipDisp == null || caminho != "equipamentos/" + equipDisp) return ErroJson(403, "PERMISSION_DENIED", "equip");
                        if (existe && Json.Str(Json.Obj(novo[caminho], "device_uid"), "stringValue") != uid) return ErroJson(403, "PERMISSION_DENIED", "device_uid");
                        if (mask == null) return ErroJson(403, "PERMISSION_DENIED", "sem máscara");
                        foreach (object m in mask)
                        {
                            string ms = m as string;
                            if (ms != "status" && ms != "usuario_atual" && ms != "setor_atual" && ms != "data_ultima_ativacao" &&
                                ms != "mac_address" && ms != "data_atualizacao") return ErroJson(403, "PERMISSION_DENIED", "campo " + ms);
                        }
                    }
                    else if (caminho.StartsWith("dispositivos/" + uid + "/localizacoes/"))
                    {
                        if (equipDisp == null) return ErroJson(403, "PERMISSION_DENIED", "não aprovado");
                        if (existe && !caminho.EndsWith("/atual")) return ErroJson(403, "PERMISSION_DENIED", "histórico imutável");
                        if (campos.Count != 5) return ErroJson(403, "PERMISSION_DENIED", "campos loc");
                        foreach (string k in new string[] { "lat", "lon", "precisao_m", "fonte", "quando" })
                            if (!campos.ContainsKey(k)) return ErroJson(403, "PERMISSION_DENIED", "falta " + k);
                        object q = ValorFirestore.Decodificar(campos["quando"]);
                        if (!(q is DateTime) || (DateTime)q > Agora().AddMinutes(5)) return ErroJson(403, "PERMISSION_DENIED", "quando");
                    }
                    else if (caminho == "dispositivos/" + uid)
                    {
                        bool ehCreate = exists == false;
                        foreach (string k in campos.Keys)
                        {
                            if (ehCreate && k == "status_aprovacao")
                            {
                                if (Json.Str(Json.Obj(campos, k), "stringValue") != "pendente") return ErroJson(403, "PERMISSION_DENIED", "create != pendente");
                                continue;
                            }
                            if (ehCreate && k == "codigo")
                            {
                                if (Json.Str(Json.Obj(campos, k), "stringValue") != CodigoEsperado(uid)) return ErroJson(403, "PERMISSION_DENIED", "codigo != uid[0:6] maiúsculo");
                                continue;
                            }
                            if (Array.IndexOf(CamposDispUpdate, k) < 0) return ErroJson(403, "PERMISSION_DENIED", "campo dispositivo " + k);
                        }
                        if (ehCreate && campos.ContainsKey("equipamento_id")) return ErroJson(403, "PERMISSION_DENIED", "create com equipamento_id");
                        if (ehCreate && !campos.ContainsKey("codigo")) return ErroJson(403, "PERMISSION_DENIED", "create sem codigo");
                        // ultimo_contato e criado_em devem vir como REQUEST_TIME (transform).
                        bool temUltimoContato = false;
                        if (transf != null) foreach (object t in transf) if (Json.Str(Json.Obj(t), "fieldPath") == "ultimo_contato") temUltimoContato = true;
                        if (!temUltimoContato) return ErroJson(403, "PERMISSION_DENIED", "ultimo_contato não é REQUEST_TIME");
                        if (!ehCreate)
                        {
                            // aprovado → ≥ MinSegundosEntreHeartbeat; pendente → ≥ 6 h; revogado → nenhuma escrita.
                            string stAtual = existe ? Json.Str(Json.Obj(novo[caminho], "status_aprovacao"), "stringValue") : null;
                            if (stAtual == "revogado") { HeartbeatsNegados++; return ErroJson(403, "PERMISSION_DENIED", "revogado: sem escrita"); }
                            int min = stAtual == "aprovado" ? MinSegundosEntreHeartbeat : MinSegundosPendente;
                            DateTime ultimo;
                            if (min > 0 && UltimoContatoDe(caminho, novo, out ultimo) && (Agora() - ultimo).TotalSeconds < min)
                            {
                                HeartbeatsNegados++;
                                return ErroJson(403, "PERMISSION_DENIED", "ultimo_contato < " + min + "s (" + (stAtual ?? "pendente") + ")");
                            }
                        }
                        _ultimoContato[caminho] = Agora();
                    }
                    else if (caminho.StartsWith("dispositivos/"))
                        return ErroJson(403, "PERMISSION_DENIED", "outro dispositivo");
                    else return ErroJson(403, "PERMISSION_DENIED", "coleção");
                }

                Dictionary<string, object> alvo;
                if (mask != null)
                {
                    alvo = existe ? new Dictionary<string, object>(novo[caminho]) : new Dictionary<string, object>();
                    foreach (object m in mask)
                    {
                        string ms = (string)m;
                        if (campos.ContainsKey(ms)) alvo[ms] = campos[ms]; else alvo.Remove(ms);
                    }
                }
                else alvo = new Dictionary<string, object>(campos);
                if (transf != null)
                {
                    foreach (object t in transf)
                    {
                        Dictionary<string, object> td = Json.Obj(t);
                        if (Json.Str(td, "setToServerValue") != "REQUEST_TIME") return ErroJson(400, "INVALID_ARGUMENT", "transform");
                        Dictionary<string, object> v = new Dictionary<string, object>();
                        v["timestampValue"] = ValorFirestore.FormatarTimestamp(Agora());
                        alvo[Json.Str(td, "fieldPath")] = v;
                    }
                }
                novo[caminho] = alvo;
            }
            Docs = novo;
            Commits.Add(writes);
            return new Resposta(200, "{\"commitTime\":\"" + ValorFirestore.FormatarTimestamp(Agora()) + "\"}");
        }
    }
}
