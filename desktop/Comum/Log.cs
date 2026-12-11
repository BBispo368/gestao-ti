// Log em arquivo com rotação (1 MB x 3 arquivos antigos). Nunca grava tokens:
// toda mensagem passa por Log.Sanitizar antes de ir para o disco.
using System;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace AcessoTI.Comum
{
    public static class Log
    {
        public const long TamanhoMaximo = 1024 * 1024;
        public const int ArquivosAntigos = 3;

        private static readonly object _trava = new object();
        private static string _arquivo;
        private static bool _console;

        // JWT (eyJ...), "Bearer xxx", e pares chave=valor/"chave":"valor" de credenciais.
        private static readonly Regex _jwt = new Regex(@"eyJ[A-Za-z0-9_\-]{8,}\.[A-Za-z0-9_\-]{8,}\.[A-Za-z0-9_\-]*", RegexOptions.Compiled);
        private static readonly Regex _bearer = new Regex(@"(?i)bearer\s+[A-Za-z0-9_\-\.=]+", RegexOptions.Compiled);
        private static readonly Regex _chaveValor = new Regex(
            "(?i)((?<![A-Za-z0-9_])\"?(?:id_?token|refresh_?token|access_?token|refreshToken|idToken|key|api_?key|senha|password)\"?\\s*[:=]\\s*\"?)([^\"&\\s,}]+)",
            RegexOptions.Compiled);
        private static readonly Regex _apiKey = new Regex(@"AIza[0-9A-Za-z_\-]{20,}", RegexOptions.Compiled);

        /// <summary>Define o arquivo (ex.: Config.PastaLogs\quiosque.log). Sem chamar Iniciar, o log é descartado.</summary>
        public static void Iniciar(string arquivo, bool tambemConsole)
        {
            lock (_trava)
            {
                _arquivo = arquivo;
                _console = tambemConsole;
                try
                {
                    string dir = Path.GetDirectoryName(arquivo);
                    if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                }
                catch { }
            }
        }

        public static void Info(string msg) { Escrever("INFO", msg, null); }
        public static void Aviso(string msg) { Escrever("AVISO", msg, null); }
        public static void Erro(string msg) { Escrever("ERRO", msg, null); }
        public static void Erro(string msg, Exception ex) { Escrever("ERRO", msg, ex); }

        public static string Sanitizar(string s)
        {
            if (string.IsNullOrEmpty(s)) return s;
            s = _jwt.Replace(s, "[jwt]");
            s = _bearer.Replace(s, "Bearer [oculto]");
            s = _chaveValor.Replace(s, "$1[oculto]");
            s = _apiKey.Replace(s, "[apikey]");
            return s;
        }

        private static void Escrever(string nivel, string msg, Exception ex)
        {
            try
            {
                StringBuilder sb = new StringBuilder();
                sb.Append(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff"));
                sb.Append(" [").Append(nivel).Append("] ");
                sb.Append("[").Append(System.Threading.Thread.CurrentThread.ManagedThreadId).Append("] ");
                sb.Append(msg);
                if (ex != null) sb.Append(" | ").Append(ex.GetType().Name).Append(": ").Append(ex.Message)
                    .Append(Environment.NewLine).Append(ex.StackTrace);
                string linha = Sanitizar(sb.ToString());

                lock (_trava)
                {
                    if (_console) { try { Console.Error.WriteLine(linha); } catch { } }
                    if (_arquivo == null) return;
                    Rotacionar();
                    // FileShare.ReadWrite: outro processo (ex.: quiosque de outra sessão) pode estar escrevendo.
                    using (FileStream fs = new FileStream(_arquivo, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete))
                    {
                        byte[] b = Encoding.UTF8.GetBytes(linha + Environment.NewLine);
                        fs.Write(b, 0, b.Length);
                    }
                }
            }
            catch { /* log nunca derruba o programa */ }
        }

        private static void Rotacionar()
        {
            try
            {
                FileInfo fi = new FileInfo(_arquivo);
                if (!fi.Exists || fi.Length < TamanhoMaximo) return;
                string ultimo = _arquivo + "." + ArquivosAntigos;
                if (File.Exists(ultimo)) File.Delete(ultimo);
                for (int i = ArquivosAntigos - 1; i >= 1; i--)
                {
                    string de = _arquivo + "." + i;
                    if (File.Exists(de)) File.Move(de, _arquivo + "." + (i + 1));
                }
                File.Move(_arquivo, _arquivo + ".1");
            }
            catch { }
        }
    }
}
