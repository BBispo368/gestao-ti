// Detecção de "modo diagnóstico": algum processo da lista configurada (configuracoes/agente.processos_diagnostico)
// está rodando. A lista vem do servidor e é tratada como NÃO confiável: normalizada, filtrada e limitada.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace AcessoTI.Agente
{
    /// <summary>Processo em execução: nome (ProcessName, sem .exe) e caminho completo do executável (null = desconhecido).</summary>
    public class ProcessoInfo
    {
        public string Nome;
        public string Caminho;
        public ProcessoInfo() { }
        public ProcessoInfo(string nome, string caminho) { Nome = nome; Caminho = caminho; }
    }

    /// <summary>Processos em execução (abstraído para teste).</summary>
    public interface IProcessos
    {
        /// <summary>Nome + caminho do executável. Nunca lança: lista vazia em erro; Caminho null se não obtido.</summary>
        IList<ProcessoInfo> Listar();
    }

    public class ProcessosReais : IProcessos
    {
        private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr OpenProcess(uint acesso, bool herdar, int pid);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool QueryFullProcessImageName(IntPtr processo, int flags, StringBuilder nome, ref int tamanho);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr h);

        public IList<ProcessoInfo> Listar()
        {
            List<ProcessoInfo> r = new List<ProcessoInfo>();
            Process[] ps;
            try { ps = Process.GetProcesses(); }
            catch { return r; }
            foreach (Process p in ps)
            {
                try
                {
                    string nome = p.ProcessName;
                    r.Add(new ProcessoInfo(nome, CaminhoDe(p)));
                }
                catch { }
                finally { try { p.Dispose(); } catch { } }
            }
            return r;
        }

        /// <summary>QueryFullProcessImageName (funciona para processos de outras sessões como SYSTEM) e, se falhar,
        /// MainModule.FileName. null se nenhum funcionar.</summary>
        private static string CaminhoDe(Process p)
        {
            if (Environment.OSVersion.Platform == PlatformID.Win32NT)
            {
                IntPtr h = IntPtr.Zero;
                try
                {
                    h = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, p.Id);
                    if (h != IntPtr.Zero)
                    {
                        StringBuilder sb = new StringBuilder(1024);
                        int tam = sb.Capacity;
                        if (QueryFullProcessImageName(h, 0, sb, ref tam) && tam > 0) return sb.ToString(0, tam);
                    }
                }
                catch { }
                finally { if (h != IntPtr.Zero) try { CloseHandle(h); } catch { } }
            }
            try
            {
                ProcessModule m = p.MainModule;
                if (m != null && !string.IsNullOrEmpty(m.FileName)) return m.FileName;
            }
            catch { }
            return null;
        }
    }

    /// <summary>Resultado da detecção.</summary>
    public class ResultadoDiagnostico
    {
        /// <summary>Alvos rodando a partir de pasta protegida: acionam a trava do acesso remoto.</summary>
        public List<string> Confirmados = new List<string>();
        /// <summary>Para diagnostico_processos: confirmados + "nome (?)" dos de caminho desconhecido (≤10, ≤60 cada).</summary>
        public List<string> Reportados = new List<string>();
        /// <summary>Alvos rodando de pasta NÃO protegida (ex.: exe renomeado no perfil do usuário): ignorados.</summary>
        public List<string> ForaDePastaProtegida = new List<string>();
        public bool Ativo { get { return Confirmados.Count > 0; } }
    }

    public static class Diagnostico
    {
        public const int MaxEntradasConfig = 50;     // regras: lista ≤ 50
        public const int MaxItensLidos = 500;        // não percorre listas gigantes inteiras
        public const int MaxNomeConfig = 60;
        public const int MaxEncontrados = 10;        // regras: diagnostico_processos ≤ 10 strings ≤ 60

        /// <summary>
        /// minúsculo, sem espaços nas pontas, sem ".exe" no fim. null se vazio, longo demais ou com caracteres
        /// que não aparecem em nome de processo (barras, dois-pontos, "..", controle, aspas etc.).
        /// </summary>
        public static string Normalizar(string nome)
        {
            if (nome == null) return null;
            if (nome.Length > 200) return null;
            string s = nome.Trim().ToLowerInvariant();
            if (s.EndsWith(".exe", StringComparison.Ordinal)) s = s.Substring(0, s.Length - 4).TrimEnd();
            if (s.Length == 0 || s.Length > MaxNomeConfig) return null;
            if (s.Contains("..")) return null;
            foreach (char c in s)
            {
                if (char.IsLetterOrDigit(c)) continue;
                if (c == ' ' || c == '.' || c == '_' || c == '-' || c == '(' || c == ')' || c == '+') continue;
                return null;
            }
            return s;
        }

        /// <summary>Lista da configuração (qualquer coisa vinda do servidor) → até 50 nomes válidos, sem repetição.</summary>
        public static List<string> NormalizarLista(object bruto)
        {
            List<string> r = new List<string>();
            IEnumerable lista = bruto as IEnumerable;
            if (lista == null || bruto is string) return r;
            HashSet<string> vistos = new HashSet<string>(StringComparer.Ordinal);
            int lidos = 0;
            foreach (object o in lista)
            {
                if (++lidos > MaxItensLidos || r.Count >= MaxEntradasConfig) break;
                string n = Normalizar(o as string);
                if (n == null || !vistos.Add(n)) continue;
                r.Add(n);
            }
            return r;
        }

        /// <summary>Nomes da configuração que estão rodando (na ordem da configuração), no máximo 10.</summary>
        public static List<string> Encontrar(IList<string> alvos, IEnumerable<string> processos)
        {
            List<string> r = new List<string>();
            if (alvos == null || alvos.Count == 0 || processos == null) return r;
            HashSet<string> rodando = new HashSet<string>(StringComparer.Ordinal);
            foreach (string p in processos)
            {
                string n = Normalizar(p);
                if (n != null) rodando.Add(n);
            }
            foreach (string a in alvos)
            {
                if (r.Count >= MaxEncontrados) break;
                if (a != null && rodando.Contains(a) && !r.Contains(a)) r.Add(a);
            }
            return r;
        }

        public const string SufixoCaminhoDesconhecido = " (?)";

        /// <summary>Subpastas do Windows em que usuário comum consegue gravar/criar arquivos: não contam como protegidas.</summary>
        private static readonly string[] SubpastasGravaveisWindir = {
            @"Temp", @"Tasks", @"tracing", @"debug", @"Registration\CRMLog", @"System32\Tasks", @"SysWOW64\Tasks",
            @"System32\spool", @"SysWOW64\spool", @"System32\Microsoft\Crypto\RSA\MachineKeys",
            @"SysWOW64\Microsoft\Crypto\RSA\MachineKeys", @"System32\com\dmp", @"SysWOW64\com\dmp",
            @"System32\FxsTmp", @"SysWOW64\FxsTmp"
        };

        /// <summary>%ProgramFiles%, %ProgramFiles(x86)%, %ProgramW6432% e %WINDIR% (pastas que usuário comum não grava).</summary>
        public static List<string> PastasProtegidasPadrao()
        {
            List<string> r = new List<string>();
            foreach (string v in new string[] { "ProgramFiles", "ProgramFiles(x86)", "ProgramW6432", "WINDIR", "SystemRoot" })
            {
                try { string p = Environment.GetEnvironmentVariable(v); if (!string.IsNullOrEmpty(p)) r.Add(p); } catch { }
            }
            try { r.Add(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles)); } catch { }
            try { r.Add(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86)); } catch { }
            try { r.Add(Environment.GetFolderPath(Environment.SpecialFolder.Windows)); } catch { }
            List<string> u = new List<string>();
            foreach (string p in r) { string n = NormalizarPasta(p); if (n != null && !u.Contains(n)) u.Add(n); }
            return u;
        }

        /// <summary>Caminho absoluto no formato Windows, minúsculo, '\' como separador, sem '\' no fim. null se inválido.</summary>
        private static string NormalizarPasta(string p)
        {
            if (string.IsNullOrEmpty(p)) return null;
            string s = p.Trim().Replace('/', '\\');
            if (s.StartsWith(@"\\?\", StringComparison.Ordinal)) s = s.Substring(4);
            while (s.Length > 3 && s.EndsWith("\\", StringComparison.Ordinal)) s = s.Substring(0, s.Length - 1);
            // precisa ser "X:\..." (drive local); UNC/relativo não conta como pasta protegida
            if (s.Length < 3 || !char.IsLetter(s[0]) || s[1] != ':' || s[2] != '\\') return null;
            if (s.IndexOf('"') >= 0 || s.IndexOf("\\..", StringComparison.Ordinal) >= 0 || s.IndexOf("\\.\\", StringComparison.Ordinal) >= 0 ||
                s.EndsWith("\\.", StringComparison.Ordinal) || s.IndexOf(':', 2) >= 0) return null; // .., ., ADS (dois-pontos)
            return s.ToLowerInvariant();
        }

        /// <summary>true se o executável está sob uma das pastas protegidas (e fora das subpastas graváveis do Windows).</summary>
        public static bool EmPastaProtegida(string caminhoExe, IList<string> pastasProtegidas)
        {
            string c = NormalizarPasta(caminhoExe);
            if (c == null || pastasProtegidas == null) return false;
            string windir = null;
            try { windir = NormalizarPasta(Environment.GetEnvironmentVariable("WINDIR")); } catch { }
            foreach (string bruto in pastasProtegidas)
            {
                string p = NormalizarPasta(bruto);
                if (p == null || !c.StartsWith(p + "\\", StringComparison.Ordinal)) continue;
                bool ehWindir = (windir != null && p == windir) || p.EndsWith("\\windows", StringComparison.Ordinal);
                if (ehWindir)
                {
                    bool gravavel = false;
                    foreach (string sub in SubpastasGravaveisWindir)
                        if (c.StartsWith(p + "\\" + sub.ToLowerInvariant() + "\\", StringComparison.Ordinal)) { gravavel = true; break; }
                    if (gravavel) continue;
                }
                return true;
            }
            return false;
        }

        /// <summary>
        /// Alvos da configuração rodando, levando em conta ONDE está o executável:
        ///  - caminho sob pasta protegida → Confirmado (aciona a trava);
        ///  - caminho desconhecido → NÃO aciona (falha segura para o suporte), mas reporta "nome (?)";
        ///  - caminho fora das pastas protegidas (ex.: exe renomeado em Downloads) → ignorado (ForaDePastaProtegida).
        /// Reportados ≤ 10, cada um ≤ 60 caracteres (regras de diagnostico_processos).
        /// </summary>
        public static ResultadoDiagnostico Avaliar(IList<string> alvos, IEnumerable<ProcessoInfo> processos, IList<string> pastasProtegidas)
        {
            ResultadoDiagnostico r = new ResultadoDiagnostico();
            if (alvos == null || alvos.Count == 0 || processos == null) return r;
            // por nome normalizado: 2 = algum em pasta protegida, 1 = só caminho desconhecido, 0 = só fora
            Dictionary<string, int> melhor = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (ProcessoInfo p in processos)
            {
                if (p == null) continue;
                string n = Normalizar(p.Nome);
                if (n == null) continue;
                int nivel = p.Caminho == null ? 1 : (EmPastaProtegida(p.Caminho, pastasProtegidas) ? 2 : 0);
                int atual;
                if (!melhor.TryGetValue(n, out atual) || nivel > atual) melhor[n] = nivel;
            }
            foreach (string a in alvos)
            {
                int nivel;
                if (a == null || !melhor.TryGetValue(a, out nivel)) continue;
                if (nivel == 2)
                {
                    if (r.Confirmados.Contains(a)) continue;
                    r.Confirmados.Add(a);
                    if (r.Reportados.Count < MaxEncontrados) r.Reportados.Add(a);
                }
                else if (nivel == 1)
                {
                    string rot = a.Length + SufixoCaminhoDesconhecido.Length > MaxNomeConfig
                        ? a.Substring(0, MaxNomeConfig - SufixoCaminhoDesconhecido.Length).TrimEnd() + SufixoCaminhoDesconhecido
                        : a + SufixoCaminhoDesconhecido;
                    if (r.Reportados.Count < MaxEncontrados && !r.Reportados.Contains(rot)) r.Reportados.Add(rot);
                }
                else if (!r.ForaDePastaProtegida.Contains(a)) r.ForaDePastaProtegida.Add(a);
            }
            if (r.Confirmados.Count > MaxEncontrados) r.Confirmados.RemoveRange(MaxEncontrados, r.Confirmados.Count - MaxEncontrados);
            return r;
        }
    }
}
