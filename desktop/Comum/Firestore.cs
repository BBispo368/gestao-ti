// Cliente Firestore REST mínimo: codificação de valores, Get, Patch(updateMask), Commit, CreateDocument.
// Erros tipados em ErroFirestore. Caminhos relativos ("equipamentos/abc") são resolvidos no envio.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace AcessoTI.Comum
{
    public enum TipoErro
    {
        Rede,            // sem resposta (status 0)
        NaoAutorizado,   // 401 (token ausente/expirado)
        Negado,          // 403 PERMISSION_DENIED
        Invalido,        // 400 INVALID_ARGUMENT / FAILED_PRECONDITION
        NaoEncontrado,   // 404
        JaExiste,        // 409 ALREADY_EXISTS (idempotência: tratar como sucesso no reenvio)
        Servidor,        // 5xx, 409 ABORTED, 429 RESOURCE_EXHAUSTED: transitório, tentar depois
        RespostaInvalida // 2xx com corpo que não é o esperado
    }

    public class ErroFirestore : Exception
    {
        public readonly TipoErro Tipo;
        public readonly int Status;
        public readonly string StatusApi;

        public ErroFirestore(TipoErro tipo, int status, string statusApi, string msg)
            : base(msg)
        {
            Tipo = tipo;
            Status = status;
            StatusApi = statusApi;
        }

        /// <summary>Erro que pode sumir sozinho (rede, servidor, token).</summary>
        public bool Transitorio
        {
            get { return Tipo == TipoErro.Rede || Tipo == TipoErro.Servidor || Tipo == TipoErro.NaoAutorizado; }
        }
    }

    /// <summary>Documento decodificado. Campos já convertidos para tipos .NET (ver ValorFirestore.Decodificar).</summary>
    public class Documento
    {
        public string Nome;   // caminho completo projects/.../documents/col/id
        public string Id;
        public Dictionary<string, object> Campos = new Dictionary<string, object>();

        public string Texto(string campo)
        {
            object o;
            return Campos.TryGetValue(campo, out o) ? o as string : null;
        }

        public bool? Logico(string campo)
        {
            object o;
            if (Campos.TryGetValue(campo, out o) && o is bool) return (bool)o;
            return null;
        }

        public double? Numero(string campo)
        {
            object o;
            if (!Campos.TryGetValue(campo, out o)) return null;
            if (o is long) return (long)o;
            if (o is double) return (double)o;
            return null;
        }

        public DateTime? Data(string campo)
        {
            object o;
            if (Campos.TryGetValue(campo, out o) && o is DateTime) return (DateTime)o;
            return null;
        }

        public IList<object> ListaDe(string campo)
        {
            object o;
            return Campos.TryGetValue(campo, out o) ? o as IList<object> : null;
        }
    }

    /// <summary>Marca de timestamp do servidor para uso em Firestore.WriteCriar/WriteAtualizar (vira updateTransforms).</summary>
    public sealed class HoraServidor
    {
        public static readonly HoraServidor Valor = new HoraServidor();
        private HoraServidor() { }
    }

    public static class ValorFirestore
    {
        public static string FormatarTimestamp(DateTime dt)
        {
            DateTime u = dt.Kind == DateTimeKind.Local ? dt.ToUniversalTime() : dt;
            return u.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);
        }

        /// <summary>Valor .NET → valor Firestore ({"stringValue":...} etc.).</summary>
        public static Dictionary<string, object> Codificar(object v)
        {
            Dictionary<string, object> r = new Dictionary<string, object>();
            if (v == null) { r["nullValue"] = null; return r; }
            if (v is string) { r["stringValue"] = v; return r; }
            if (v is bool) { r["booleanValue"] = v; return r; }
            if (v is int || v is long || v is short || v is byte || v is uint)
            {
                r["integerValue"] = Convert.ToInt64(v, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture);
                return r;
            }
            if (v is double || v is float || v is decimal)
            {
                double d = Convert.ToDouble(v, CultureInfo.InvariantCulture);
                if (double.IsNaN(d) || double.IsInfinity(d)) throw new ArgumentException("double inválido");
                r["doubleValue"] = d;
                return r;
            }
            if (v is DateTime) { r["timestampValue"] = FormatarTimestamp((DateTime)v); return r; }
            IDictionary mapa = v as IDictionary;
            if (mapa != null)
            {
                Dictionary<string, object> m = new Dictionary<string, object>();
                m["fields"] = CodificarCampos(mapa);
                r["mapValue"] = m;
                return r;
            }
            IEnumerable lista = v as IEnumerable;
            if (lista != null)
            {
                List<object> vals = new List<object>();
                foreach (object o in lista) vals.Add(Codificar(o));
                Dictionary<string, object> a = new Dictionary<string, object>();
                a["values"] = vals;
                r["arrayValue"] = a;
                return r;
            }
            throw new ArgumentException("tipo não suportado: " + v.GetType().Name);
        }

        public static Dictionary<string, object> CodificarCampos(IDictionary campos)
        {
            Dictionary<string, object> f = new Dictionary<string, object>();
            foreach (DictionaryEntry kv in campos)
            {
                if (kv.Value is HoraServidor) continue; // vai em updateTransforms
                f[(string)kv.Key] = Codificar(kv.Value);
            }
            return f;
        }

        /// <summary>
        /// Valor Firestore → .NET: string, long, double, bool, DateTime (UTC), Dictionary&lt;string,object&gt;,
        /// List&lt;object&gt;, null. Lança FormatException se o valor não tiver a forma esperada.
        /// referenceValue → string; bytesValue → byte[]; geoPointValue → Dictionary {latitude, longitude}.
        /// </summary>
        public static object Decodificar(object valor)
        {
            Dictionary<string, object> d = Json.Obj(valor);
            if (d == null || d.Count != 1) throw new FormatException("valor Firestore malformado");
            foreach (KeyValuePair<string, object> kv in d)
            {
                object x = kv.Value;
                switch (kv.Key)
                {
                    case "nullValue": return null;
                    case "stringValue":
                        if (x is string) return x;
                        break;
                    case "booleanValue":
                        if (x is bool) return x;
                        break;
                    case "integerValue":
                        {
                            long? l = Json.ComoLong(x);
                            if (l.HasValue) return l.Value;
                            break;
                        }
                    case "doubleValue":
                        {
                            double? n = Json.ComoDouble(x);
                            if (n.HasValue) return n.Value;
                            string s = x as string; // "NaN"/"Infinity" vêm como string
                            if (s == "NaN") return double.NaN;
                            if (s == "Infinity") return double.PositiveInfinity;
                            if (s == "-Infinity") return double.NegativeInfinity;
                            break;
                        }
                    case "timestampValue":
                        {
                            string s = x as string;
                            DateTime dt;
                            if (s != null && DateTime.TryParse(s, CultureInfo.InvariantCulture,
                                DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out dt))
                                return DateTime.SpecifyKind(dt, DateTimeKind.Utc);
                            break;
                        }
                    case "referenceValue":
                        if (x is string) return x;
                        break;
                    case "bytesValue":
                        {
                            string s = x as string;
                            if (s != null) { try { return Convert.FromBase64String(s); } catch (FormatException) { } }
                            break;
                        }
                    case "geoPointValue":
                        {
                            Dictionary<string, object> g = Json.Obj(x);
                            if (g != null)
                            {
                                Dictionary<string, object> r = new Dictionary<string, object>();
                                r["latitude"] = Json.Num(g, "latitude") ?? 0.0;
                                r["longitude"] = Json.Num(g, "longitude") ?? 0.0;
                                return r;
                            }
                            break;
                        }
                    case "mapValue":
                        {
                            Dictionary<string, object> m = Json.Obj(x);
                            if (m != null)
                            {
                                Dictionary<string, object> f = Json.Obj(m, "fields");
                                return DecodificarCampos(f);
                            }
                            break;
                        }
                    case "arrayValue":
                        {
                            Dictionary<string, object> a = Json.Obj(x);
                            if (a != null)
                            {
                                List<object> res = new List<object>();
                                IList vals = Json.Lista(a, "values");
                                if (vals != null) foreach (object o in vals) res.Add(Decodificar(o));
                                return res;
                            }
                            break;
                        }
                }
                throw new FormatException("valor Firestore com tipo inesperado: " + kv.Key);
            }
            throw new FormatException("valor Firestore vazio");
        }

        public static Dictionary<string, object> DecodificarCampos(Dictionary<string, object> fields)
        {
            Dictionary<string, object> r = new Dictionary<string, object>();
            if (fields == null) return r;
            foreach (KeyValuePair<string, object> kv in fields)
            {
                try { r[kv.Key] = Decodificar(kv.Value); }
                catch (FormatException) { /* campo inválido é ignorado, não derruba o documento */ }
            }
            return r;
        }
    }

    public class ClienteFirestore
    {
        private readonly IHttp _http;
        private readonly IProvedorToken _token;
        private readonly string _projeto;
        private readonly int _timeoutMs;

        public ClienteFirestore(IHttp http, IProvedorToken token, string projectId, int timeoutMs)
        {
            _http = http;
            _token = token;
            _projeto = projectId;
            _timeoutMs = timeoutMs;
        }

        public string RaizDocumentos
        {
            get { return "projects/" + _projeto + "/databases/(default)/documents"; }
        }

        /// <summary>Segmento de id aceito no caminho (evita injeção de caminho com dados do servidor/usuário).</summary>
        public static bool IdValido(string id)
        {
            if (string.IsNullOrEmpty(id) || id.Length > 128) return false;
            foreach (char c in id)
                if (!((c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || c == '_' || c == '-'))
                    return false;
            return true;
        }

        public static bool CaminhoValido(string caminho)
        {
            if (string.IsNullOrEmpty(caminho)) return false;
            string[] p = caminho.Split('/');
            if (p.Length % 2 != 0) return false;
            foreach (string s in p) if (!IdValido(s)) return false;
            return true;
        }

        /// <summary>"equipamentos/x" → "projects/p/databases/(default)/documents/equipamentos/x".</summary>
        public string NomeCompleto(string caminho)
        {
            if (caminho.StartsWith("projects/")) return caminho;
            if (!CaminhoValido(caminho)) throw new ArgumentException("caminho inválido: " + caminho);
            return RaizDocumentos + "/" + caminho;
        }

        /// <summary>Lê documento. null se não existir (404).</summary>
        public Documento Get(string caminho)
        {
            Resposta r;
            try { r = Enviar("GET", Config.UrlFirestore + NomeCompleto(caminho), null); }
            catch (ErroFirestore e)
            {
                if (e.Tipo == TipoErro.NaoEncontrado) return null;
                throw;
            }
            return DocumentoDe(r.Corpo);
        }

        /// <summary>PATCH com updateMask (só os campos da máscara são alterados). exigirExistente: currentDocument.exists=true.</summary>
        public Documento Patch(string caminho, IDictionary<string, object> campos, IList<string> mascara, bool exigirExistente)
        {
            StringBuilder url = new StringBuilder(Config.UrlFirestore + NomeCompleto(caminho));
            char sep = '?';
            foreach (string m in mascara)
            {
                url.Append(sep).Append("updateMask.fieldPaths=").Append(Uri.EscapeDataString(m));
                sep = '&';
            }
            if (exigirExistente) { url.Append(sep).Append("currentDocument.exists=true"); sep = '&'; }
            Dictionary<string, object> corpo = new Dictionary<string, object>();
            corpo["fields"] = ValorFirestore.CodificarCampos((IDictionary)campos);
            Resposta r = Enviar("PATCH", url.ToString(), Json.Serializar(corpo));
            return DocumentoDe(r.Corpo);
        }

        /// <summary>POST .../colecao?documentId=id. Lança ErroFirestore(JaExiste) se já existir.</summary>
        public Documento CriarDocumento(string colecao, string id, IDictionary<string, object> campos)
        {
            if (!IdValido(colecao) || !IdValido(id)) throw new ArgumentException("coleção/id inválido");
            string url = Config.UrlFirestore + RaizDocumentos + "/" + colecao + "?documentId=" + Uri.EscapeDataString(id);
            Dictionary<string, object> corpo = new Dictionary<string, object>();
            corpo["fields"] = ValorFirestore.CodificarCampos((IDictionary)campos);
            Resposta r = Enviar("POST", url, Json.Serializar(corpo));
            return DocumentoDe(r.Corpo);
        }

        /// <summary>Commit atômico. writes no formato REST; "update.name" relativo é resolvido aqui.</summary>
        public void Commit(IList writes)
        {
            List<object> resolvidos = new List<object>();
            foreach (object w in writes)
            {
                Dictionary<string, object> d = Json.Obj(w);
                if (d == null) throw new ArgumentException("write inválido");
                Dictionary<string, object> copia = new Dictionary<string, object>(d);
                Dictionary<string, object> up = Json.Obj(d, "update");
                if (up != null)
                {
                    Dictionary<string, object> upc = new Dictionary<string, object>(up);
                    string nome = Json.Str(up, "name");
                    if (nome == null) throw new ArgumentException("write sem name");
                    upc["name"] = NomeCompleto(nome);
                    copia["update"] = upc;
                }
                resolvidos.Add(copia);
            }
            Dictionary<string, object> corpo = new Dictionary<string, object>();
            corpo["writes"] = resolvidos;
            Enviar("POST", Config.UrlFirestore + RaizDocumentos + ":commit", Json.Serializar(corpo));
        }

        // ---------- montagem de writes ----------

        private static List<object> Transformacoes(IDictionary<string, object> campos)
        {
            List<object> t = new List<object>();
            foreach (KeyValuePair<string, object> kv in campos)
            {
                if (kv.Value is HoraServidor)
                {
                    Dictionary<string, object> x = new Dictionary<string, object>();
                    x["fieldPath"] = kv.Key;
                    x["setToServerValue"] = "REQUEST_TIME";
                    t.Add(x);
                }
            }
            return t;
        }

        /// <summary>Write de criação (falha com ALREADY_EXISTS se o doc existir). HoraServidor.Valor → REQUEST_TIME.</summary>
        public static Dictionary<string, object> WriteCriar(string caminho, IDictionary<string, object> campos)
        {
            Dictionary<string, object> w = new Dictionary<string, object>();
            Dictionary<string, object> up = new Dictionary<string, object>();
            up["name"] = caminho;
            up["fields"] = ValorFirestore.CodificarCampos((IDictionary)campos);
            w["update"] = up;
            Dictionary<string, object> pre = new Dictionary<string, object>();
            pre["exists"] = false;
            w["currentDocument"] = pre;
            List<object> t = Transformacoes(campos);
            if (t.Count > 0) w["updateTransforms"] = t;
            return w;
        }

        /// <summary>Write de atualização com updateMask = chaves de campos (inclusive as HoraServidor, que não
        /// entram na máscara mas em updateTransforms). exigirExistente → currentDocument.exists=true.
        /// sem máscara (substituirTudo) grava o documento inteiro (create ou overwrite).</summary>
        public static Dictionary<string, object> WriteAtualizar(string caminho, IDictionary<string, object> campos, bool exigirExistente, bool substituirTudo)
        {
            Dictionary<string, object> w = new Dictionary<string, object>();
            Dictionary<string, object> up = new Dictionary<string, object>();
            up["name"] = caminho;
            up["fields"] = ValorFirestore.CodificarCampos((IDictionary)campos);
            w["update"] = up;
            if (!substituirTudo)
            {
                List<object> mask = new List<object>();
                foreach (KeyValuePair<string, object> kv in campos) if (!(kv.Value is HoraServidor)) mask.Add(kv.Key);
                Dictionary<string, object> um = new Dictionary<string, object>();
                um["fieldPaths"] = mask;
                w["updateMask"] = um;
            }
            if (exigirExistente)
            {
                Dictionary<string, object> pre = new Dictionary<string, object>();
                pre["exists"] = true;
                w["currentDocument"] = pre;
            }
            List<object> t = Transformacoes(campos);
            if (t.Count > 0) w["updateTransforms"] = t;
            return w;
        }

        // ---------- transporte ----------

        private Resposta Enviar(string metodo, string url, string corpo)
        {
            for (int tentativa = 0; tentativa < 2; tentativa++)
            {
                Requisicao req = new Requisicao(metodo, url);
                req.Corpo = corpo;
                req.TimeoutMs = _timeoutMs;
                if (_token != null)
                {
                    string tk = _token.ObterToken();
                    if (tk == null) throw new ErroFirestore(TipoErro.NaoAutorizado, 401, null, "sem token de identidade");
                    req.Cabecalhos["Authorization"] = "Bearer " + tk;
                }
                Resposta r = _http.Enviar(req);
                if (r.Sucesso) return r;
                if (r.Status == 401 && tentativa == 0 && _token != null)
                {
                    _token.TokenRejeitado();
                    continue;
                }
                throw Erro(r);
            }
            throw new ErroFirestore(TipoErro.NaoAutorizado, 401, null, "não autorizado");
        }

        public static ErroFirestore Erro(Resposta r)
        {
            if (r.Status == 0) return new ErroFirestore(TipoErro.Rede, 0, null, "rede: " + (r.ErroRede ?? "?"));
            string statusApi = null, msg = null;
            try
            {
                object o = Json.Desserializar(r.Corpo ?? "");
                IList l = Json.Lista(o);
                Dictionary<string, object> d = l != null && l.Count > 0 ? Json.Obj(l[0]) : Json.Obj(o);
                Dictionary<string, object> e = Json.Obj(d, "error");
                statusApi = Json.Str(e, "status");
                msg = Json.Str(e, "message");
            }
            catch (FormatException) { }
            if (msg != null && msg.Length > 200) msg = msg.Substring(0, 200);
            string texto = "HTTP " + r.Status + (statusApi != null ? " " + statusApi : "") + (msg != null ? ": " + msg : "");
            TipoErro t;
            if (r.Status == 401) t = TipoErro.NaoAutorizado;
            else if (r.Status == 403) t = TipoErro.Negado;
            else if (r.Status == 404) t = TipoErro.NaoEncontrado;
            else if (r.Status == 409 && statusApi == "ABORTED") t = TipoErro.Servidor;
            else if (r.Status == 409) t = TipoErro.JaExiste;
            else if (r.Status == 429 || r.Status == 408 || r.Status >= 500) t = TipoErro.Servidor;
            else t = TipoErro.Invalido; // 400 e demais 4xx: o pedido em si está errado, reenviar não resolve
            return new ErroFirestore(t, r.Status, statusApi, texto);
        }

        private Documento DocumentoDe(string corpo)
        {
            Dictionary<string, object> d = Json.DesserializarObjeto(corpo ?? "");
            if (d == null) throw new ErroFirestore(TipoErro.RespostaInvalida, 200, null, "documento inválido");
            Documento doc = new Documento();
            doc.Nome = Json.Str(d, "name");
            if (doc.Nome != null)
            {
                int i = doc.Nome.LastIndexOf('/');
                doc.Id = i >= 0 ? doc.Nome.Substring(i + 1) : doc.Nome;
            }
            doc.Campos = ValorFirestore.DecodificarCampos(Json.Obj(d, "fields"));
            return doc;
        }
    }
}
