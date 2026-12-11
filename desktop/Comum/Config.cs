// Configuração fixa do AcessoTI v2 (contrato: ARQUITETURA_V2.md §1 e §3).
// A API key do Firebase é um identificador público (o mesmo do painel web), não segredo.
// Mesmo assim: nunca escrever ApiKey em log.
using System;
using System.IO;

namespace AcessoTI.Comum
{
    public static class Config
    {
        public const string ProjectId = "gestao-ti-bd";
        public const string ApiKey = "AIzaSyBgscAf7JfiiEwLNC2QC5HMLiWo_lKvMvI";

        /// <summary>Versão do quiosque (AcessoTI.exe). Incrementar a cada release.</summary>
        public const string VersaoQuiosque = "2.0.0";

        public const string UrlSignUp = "https://identitytoolkit.googleapis.com/v1/accounts:signUp";
        public const string UrlRefresh = "https://securetoken.googleapis.com/v1/token";
        public const string UrlFirestore = "https://firestore.googleapis.com/v1/";

        /// <summary>Entropia fixa do DPAPI (contrato §1).</summary>
        public const string EntropiaDpapi = "AcessoTI.v2";

        public const string MutexIdentidade = @"Global\AcessoTI_Identidade";
        public const string MutexFila = @"Global\AcessoTI_Fila";
        /// <summary>Instância única do quiosque por sessão de usuário (troca rápida de usuário = um quiosque por sessão).</summary>
        public const string MutexQuiosque = @"Local\AcessoTI_Quiosque";

        public const int LimiteFila = 1000;
        public const int TimeoutHttpMs = 8000;

        private static string _pastaBase;
        private static readonly object _trava = new object();

        /// <summary>
        /// Pasta de dados (padrão C:\ProgramData\AcessoTI). Pode ser trocada (testes) antes do primeiro uso,
        /// ou pela variável de ambiente ACESSOTI_PASTA_BASE.
        /// </summary>
        public static string PastaBase
        {
            get
            {
                lock (_trava)
                {
                    if (_pastaBase == null)
                    {
                        string env = null;
                        try { env = Environment.GetEnvironmentVariable("ACESSOTI_PASTA_BASE"); } catch { }
                        if (!string.IsNullOrEmpty(env)) _pastaBase = env;
                        else _pastaBase = Path.Combine(
                            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "AcessoTI");
                    }
                    return _pastaBase;
                }
            }
            set { lock (_trava) { _pastaBase = value; } }
        }

        public static string PastaFila { get { return Path.Combine(PastaBase, "fila"); } }
        public static string PastaLogs { get { return Path.Combine(PastaBase, "logs"); } }
        public static string ArquivoIdentidade { get { return Path.Combine(PastaBase, "identidade.dat"); } }
        /// <summary>Estado do agente (só SYSTEM/Administradores gravam; Usuários leem).</summary>
        public static string PastaAgente { get { return Path.Combine(PastaBase, "agente"); } }
        /// <summary>Offset do relógio aprendido pelo agente (o quiosque lê ao iniciar).</summary>
        public static string ArquivoRelogio { get { return Path.Combine(PastaAgente, "relogio.json"); } }

        /// <summary>Pasta de instalação (C:\Program Files\AcessoTI) = pasta do executável.</summary>
        public static string PastaPrograma
        {
            get { return AppDomain.CurrentDomain.BaseDirectory; }
        }

        public static string ArquivoChavePublica
        {
            get { return Path.Combine(PastaPrograma, "chave_publica.xml"); }
        }
    }
}
