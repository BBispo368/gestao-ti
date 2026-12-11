// Identidade do dispositivo = conta anônima do Firebase Auth (contrato §1).
// Arquivo identidade.dat = JSON {uid, refreshToken} cifrado (DPAPI LocalMachine + entropia fixa).
// idToken fica só em memória. Nada de token em log.
using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace AcessoTI.Comum
{
    /// <summary>Abstrai o DPAPI (no Linux/testes usa-se um protetor falso).</summary>
    public interface IProtetor
    {
        byte[] Proteger(byte[] dados);
        /// <summary>Lança CryptographicException se não decifrar (ex.: arquivo copiado de outra máquina).</summary>
        byte[] Desproteger(byte[] dados);
    }

    public class ProtetorDpapi : IProtetor
    {
        private static readonly byte[] _entropia = Encoding.UTF8.GetBytes(Config.EntropiaDpapi);

        public byte[] Proteger(byte[] dados)
        {
            return ProtectedData.Protect(dados, _entropia, DataProtectionScope.LocalMachine);
        }

        public byte[] Desproteger(byte[] dados)
        {
            return ProtectedData.Unprotect(dados, _entropia, DataProtectionScope.LocalMachine);
        }
    }

    /// <summary>Quem fornece o token para o Firestore.</summary>
    public interface IProvedorToken
    {
        /// <summary>idToken válido ou null (sem identidade / sem rede).</summary>
        string ObterToken();
        /// <summary>O servidor respondeu 401: descartar o idToken em memória para forçar refresh.</summary>
        void TokenRejeitado();
    }

    public class ErroIdentidade : Exception
    {
        public ErroIdentidade(string msg) : base(msg) { }
    }

    public class GerenciadorIdentidade : IProvedorToken
    {
        public static readonly TimeSpan MargemRenovacao = TimeSpan.FromMinutes(5);
        /// <summary>identidade.dat cifrado tem ~1-2 KB; acima disso não é lido.</summary>
        public const long TamanhoMaximoArquivo = 64 * 1024;

        private readonly IHttp _http;
        private readonly IProtetor _protetor;
        private readonly string _arquivo;
        private readonly Func<DateTime> _agoraUtc;
        private readonly object _trava = new object();

        private string _uid;
        private string _refreshToken;
        private string _idToken;
        private DateTime _expiraEmUtc;
        private bool _criadaAgora;

        public GerenciadorIdentidade(IHttp http, IProtetor protetor, string arquivo, Func<DateTime> agoraUtc)
        {
            _http = http;
            _protetor = protetor;
            _arquivo = arquivo;
            _agoraUtc = agoraUtc ?? delegate() { return DateTime.UtcNow; };
        }

        public string Uid { get { lock (_trava) return _uid; } }
        /// <summary>True se a identidade foi criada nesta execução (precisa registrar o dispositivo).</summary>
        public bool CriadaAgora { get { lock (_trava) return _criadaAgora; } }
        public bool Carregada { get { lock (_trava) return _uid != null; } }

        /// <summary>
        /// Carrega do disco; se não houver (ou não decifrar) e podeCriar, cria uma conta anônima nova.
        /// Retorna true se há identidade utilizável. Não lança por rede/arquivo.
        /// </summary>
        public bool Garantir(bool podeCriar)
        {
            lock (_trava)
            {
                if (_uid != null) return true;
                try
                {
                    using (Trava t = Trava.Adquirir(Config.MutexIdentidade, 15000))
                    {
                        if (!t.Adquirida) { Log.Aviso("Identidade: mutex ocupado"); return false; }
                        if (CarregarArquivo()) return true;
                        if (!podeCriar) return false;
                        // Sem permissão de gravar (quiosque como usuário comum): não cria conta que não
                        // poderia salvar (geraria um dispositivo pendente novo a cada execução). O agente cria.
                        if (!PastaGravavel())
                        {
                            Log.Aviso("Identidade: sem permissão para criar identidade.dat; aguardando o agente");
                            return false;
                        }
                        return Criar();
                    }
                }
                catch (Exception ex)
                {
                    Log.Erro("Identidade: falha ao garantir", ex);
                    return false;
                }
            }
        }

        private bool CarregarArquivo()
        {
            if (!File.Exists(_arquivo)) return false;
            try
            {
                // Pasta gravável pelo quiosque (sessão do usuário): nunca carregar arquivo gigante.
                byte[] cifrado = Arquivos.LerBytes(_arquivo, TamanhoMaximoArquivo);
                if (cifrado == null)
                {
                    Log.Aviso("Identidade: arquivo grande demais; será recriada");
                    return false;
                }
                byte[] claro = _protetor.Desproteger(cifrado);
                Dictionary<string, object> d = Json.DesserializarObjeto(Encoding.UTF8.GetString(claro));
                string uid = Json.Str(d, "uid");
                string rt = Json.Str(d, "refreshToken");
                if (!UidValido(uid) || string.IsNullOrEmpty(rt) || rt.Length > 4096)
                {
                    Log.Aviso("Identidade: arquivo com conteúdo inválido; será recriada");
                    return false;
                }
                _uid = uid;
                _refreshToken = rt;
                _idToken = null;
                Log.Info("Identidade carregada: uid " + uid);
                return true;
            }
            catch (CryptographicException)
            {
                Log.Aviso("Identidade: arquivo não decifra nesta máquina (copiado?); será recriada");
                return false;
            }
            catch (Exception ex)
            {
                Log.Aviso("Identidade: arquivo ilegível (" + ex.GetType().Name + "); será recriada");
                return false;
            }
        }

        private bool Criar()
        {
            Requisicao req = new Requisicao("POST", Config.UrlSignUp + "?key=" + Config.ApiKey);
            req.Corpo = "{\"returnSecureToken\":true}";
            Resposta r = _http.Enviar(req);
            if (!r.Sucesso)
            {
                Log.Aviso("Identidade: signUp falhou (HTTP " + r.Status + ")");
                return false;
            }
            Dictionary<string, object> d = Json.DesserializarObjeto(r.Corpo);
            string uid = Json.Str(d, "localId");
            string id = Json.Str(d, "idToken");
            string rt = Json.Str(d, "refreshToken");
            if (!UidValido(uid) || string.IsNullOrEmpty(id) || string.IsNullOrEmpty(rt))
            {
                Log.Aviso("Identidade: resposta de signUp inválida");
                return false;
            }
            _uid = uid;
            _refreshToken = rt;
            _idToken = id;
            _expiraEmUtc = _agoraUtc().AddSeconds(Segundos(Json.Str(d, "expiresIn")));
            _criadaAgora = true;
            Salvar();
            Log.Info("Identidade nova criada: uid " + uid);
            return true;
        }

        private void Salvar()
        {
            try
            {
                Dictionary<string, object> d = new Dictionary<string, object>();
                d["uid"] = _uid;
                d["refreshToken"] = _refreshToken;
                byte[] cifrado = _protetor.Proteger(Encoding.UTF8.GetBytes(Json.Serializar(d)));
                Arquivos.GravarAtomico(_arquivo, cifrado);
            }
            catch (Exception ex)
            {
                // Quiosque roda como usuário comum e só tem leitura em identidade.dat: normal falhar aqui.
                Log.Aviso("Identidade: não foi possível salvar (" + ex.GetType().Name + ")");
            }
        }

        public string ObterToken()
        {
            lock (_trava)
            {
                if (_uid == null) return null;
                if (_idToken != null && _expiraEmUtc - _agoraUtc() > MargemRenovacao) return _idToken;
                Renovar();
                return _idToken;
            }
        }

        public void TokenRejeitado()
        {
            lock (_trava) { _idToken = null; }
        }

        private void Renovar()
        {
            Requisicao req = new Requisicao("POST", Config.UrlRefresh + "?key=" + Config.ApiKey);
            req.ContentType = "application/x-www-form-urlencoded";
            req.Corpo = "grant_type=refresh_token&refresh_token=" + Uri.EscapeDataString(_refreshToken);
            Resposta r = _http.Enviar(req);
            if (!r.Sucesso)
            {
                _idToken = null;
                string erro = null;
                Dictionary<string, object> e = Json.Obj(Json.DesserializarObjeto(r.Corpo ?? ""), "error");
                if (e != null) erro = Json.Str(e, "message");
                Log.Aviso("Identidade: refresh falhou (HTTP " + r.Status + (erro != null ? ", " + Recortar(erro, 60) : "") + ")");
                // Conta apagada no console ou refresh token inválido: identidade morta → recriar na próxima.
                // USER_DISABLED não recria (a TI desativou de propósito).
                if (r.Status == 400 && erro != null &&
                    (erro.StartsWith("USER_NOT_FOUND") || erro.StartsWith("INVALID_REFRESH_TOKEN")))
                {
                    _uid = null;
                    _refreshToken = null;
                    try { if (File.Exists(_arquivo)) File.Delete(_arquivo); } catch { }
                }
                return;
            }
            Dictionary<string, object> d = Json.DesserializarObjeto(r.Corpo);
            string id = Json.Str(d, "id_token");
            string rt = Json.Str(d, "refresh_token");
            string uid = Json.Str(d, "user_id");
            if (string.IsNullOrEmpty(id) || (uid != null && uid != _uid))
            {
                Log.Aviso("Identidade: resposta de refresh inválida");
                _idToken = null;
                return;
            }
            _idToken = id;
            _expiraEmUtc = _agoraUtc().AddSeconds(Segundos(Json.Str(d, "expires_in")));
            if (!string.IsNullOrEmpty(rt) && rt != _refreshToken)
            {
                _refreshToken = rt;
                Salvar();
            }
        }

        private bool PastaGravavel()
        {
            try
            {
                string dir = Path.GetDirectoryName(Path.GetFullPath(_arquivo));
                Directory.CreateDirectory(dir);
                string teste = Path.Combine(dir, ".teste-" + Guid.NewGuid().ToString("N"));
                File.WriteAllBytes(teste, new byte[] { 0 });
                File.Delete(teste);
                // Se o arquivo existe (não decifrou), precisa poder substituí-lo.
                if (File.Exists(_arquivo) && (File.GetAttributes(_arquivo) & FileAttributes.ReadOnly) != 0) return false;
                return true;
            }
            catch { return false; }
        }

        private static double Segundos(string s)
        {
            int v;
            if (s != null && int.TryParse(s, out v) && v > 0 && v <= 86400) return v;
            return 3600;
        }

        public static bool UidValido(string uid)
        {
            if (string.IsNullOrEmpty(uid) || uid.Length > 128) return false;
            foreach (char c in uid)
                if (!((c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || c == '_' || c == '-'))
                    return false;
            return true;
        }

        private static string Recortar(string s, int max)
        {
            return s.Length <= max ? s : s.Substring(0, max);
        }
    }
}
