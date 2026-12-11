// HTTP mínimo e substituível (IHttp) para Auth/Firestore. Testes usam um IHttp falso.
using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;

namespace AcessoTI.Comum
{
    public class Requisicao
    {
        public string Metodo;
        public string Url;
        public string Corpo;          // null = sem corpo
        public string ContentType;    // padrão application/json
        public Dictionary<string, string> Cabecalhos;
        public int TimeoutMs;          // 0 = Config.TimeoutHttpMs

        public Requisicao(string metodo, string url)
        {
            Metodo = metodo;
            Url = url;
            Cabecalhos = new Dictionary<string, string>();
        }
    }

    public class Resposta
    {
        /// <summary>Código HTTP; 0 = falha de rede (DNS, timeout, conexão recusada, TLS).</summary>
        public int Status;
        public string Corpo;
        public string ErroRede;
        /// <summary>Header HTTP Date da resposta (UTC), se veio e é válido. Usado pelo Relogio.</summary>
        public DateTime? DataServidorUtc;

        public bool Sucesso { get { return Status >= 200 && Status < 300; } }

        public Resposta(int status, string corpo)
        {
            Status = status;
            Corpo = corpo;
        }

        public static Resposta FalhaRede(string motivo)
        {
            Resposta r = new Resposta(0, null);
            r.ErroRede = motivo;
            return r;
        }
    }

    public interface IHttp
    {
        /// <summary>Nunca lança por erro de rede/HTTP: devolve Status 0 ou o código HTTP.</summary>
        Resposta Enviar(Requisicao req);
    }

    public static class Tls
    {
        /// <summary>TLS 1.2 (3072). Chamar no início de todo processo (contrato §0).</summary>
        public static void Configurar()
        {
            try
            {
                ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072;
                ServicePointManager.Expect100Continue = false;
                ServicePointManager.DefaultConnectionLimit = Math.Max(ServicePointManager.DefaultConnectionLimit, 4);
            }
            catch (Exception ex) { Log.Erro("Falha ao configurar TLS 1.2", ex); }
        }
    }

    public class HttpReal : IHttp
    {
        public const int LimiteResposta = 4 * 1024 * 1024;

        public Resposta Enviar(Requisicao req)
        {
            if (req == null || string.IsNullOrEmpty(req.Url)) return Resposta.FalhaRede("requisição vazia");
            if (!req.Url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                return Resposta.FalhaRede("somente https");
            int timeout = req.TimeoutMs > 0 ? req.TimeoutMs : Config.TimeoutHttpMs;
            HttpWebResponse resp = null;
            try
            {
                HttpWebRequest w = (HttpWebRequest)WebRequest.Create(req.Url);
                w.Method = req.Metodo;
                w.Timeout = timeout;
                w.ReadWriteTimeout = timeout;
                w.KeepAlive = true;
                w.AllowAutoRedirect = false;
                w.UserAgent = "AcessoTI/" + Config.VersaoQuiosque;
                w.Accept = "application/json";
                w.AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate;
                foreach (KeyValuePair<string, string> kv in req.Cabecalhos) w.Headers[kv.Key] = kv.Value;

                if (req.Corpo != null)
                {
                    byte[] b = Encoding.UTF8.GetBytes(req.Corpo);
                    w.ContentType = req.ContentType ?? "application/json; charset=utf-8";
                    w.ContentLength = b.Length;
                    using (Stream s = w.GetRequestStream()) s.Write(b, 0, b.Length);
                }
                else if (req.Metodo == "POST" || req.Metodo == "PATCH")
                {
                    w.ContentLength = 0;
                }

                resp = (HttpWebResponse)w.GetResponse();
                Resposta ok = new Resposta((int)resp.StatusCode, Ler(resp));
                ok.DataServidorUtc = DataDe(resp);
                return ok;
            }
            catch (WebException ex)
            {
                HttpWebResponse r = ex.Response as HttpWebResponse;
                if (r != null)
                {
                    Resposta erro;
                    try
                    {
                        try { erro = new Resposta((int)r.StatusCode, Ler(r)); }
                        catch { erro = new Resposta((int)r.StatusCode, null); }
                        erro.DataServidorUtc = DataDe(r);
                    }
                    finally { try { r.Close(); } catch { } }
                    return erro;
                }
                return Resposta.FalhaRede(ex.Status.ToString());
            }
            catch (Exception ex)
            {
                return Resposta.FalhaRede(ex.GetType().Name + ": " + ex.Message);
            }
            finally
            {
                if (resp != null) { try { resp.Close(); } catch { } }
            }
        }

        private static DateTime? DataDe(HttpWebResponse r)
        {
            try { return Relogio.LerDataHttp(r.Headers["Date"]); }
            catch { return null; }
        }

        private static string Ler(HttpWebResponse r)
        {
            using (Stream s = r.GetResponseStream())
            using (MemoryStream ms = new MemoryStream())
            {
                byte[] buf = new byte[8192];
                int n;
                while ((n = s.Read(buf, 0, buf.Length)) > 0)
                {
                    ms.Write(buf, 0, n);
                    if (ms.Length > LimiteResposta) throw new IOException("resposta grande demais");
                }
                return Encoding.UTF8.GetString(ms.ToArray());
            }
        }
    }

    /// <summary>Teste rápido de conectividade: TCP 8.8.8.8:53 e 1.1.1.1:53 em paralelo.</summary>
    public static class Conectividade
    {
        public static bool TemInternet(int timeoutMs)
        {
            string[] hosts = new string[] { "8.8.8.8", "1.1.1.1" };
            ManualResetEvent ok = new ManualResetEvent(false);
            int pendentes = hosts.Length;
            ManualResetEvent todosFalharam = new ManualResetEvent(false);
            foreach (string h in hosts)
            {
                string host = h;
                Thread t = new Thread(delegate()
                {
                    bool sucesso = false;
                    TcpClient c = null;
                    try
                    {
                        c = new TcpClient();
                        IAsyncResult ar = c.BeginConnect(IPAddress.Parse(host), 53, null, null);
                        if (ar.AsyncWaitHandle.WaitOne(timeoutMs) && c.Connected)
                        {
                            c.EndConnect(ar);
                            sucesso = true;
                        }
                    }
                    catch { }
                    finally { if (c != null) { try { c.Close(); } catch { } } }
                    if (sucesso) { try { ok.Set(); } catch { } }
                    if (Interlocked.Decrement(ref pendentes) == 0) { try { todosFalharam.Set(); } catch { } }
                });
                t.IsBackground = true;
                t.Start();
            }
            int idx = WaitHandle.WaitAny(new WaitHandle[] { ok, todosFalharam }, timeoutMs + 500);
            if (idx == 0) return true;
            // corrida: os dois terminaram mas um teve sucesso
            return ok.WaitOne(0);
        }
    }
}
