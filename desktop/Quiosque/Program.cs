// AcessoTI.exe — quiosque de identificação (sessão do usuário).
// Regras de robustez: instância única por sessão, TLS 1.2, prioridade BELOW_NORMAL,
// qualquer exceção não tratada é logada e a tela entra em modo de emergência (libera offline).
using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Windows.Forms;
using AcessoTI.Comum;

// Versão nos metadados: o Atualizador do agente lê daqui (Versao.DoExecutavel) a versão instalada do quiosque.
[assembly: System.Reflection.AssemblyVersion(Config.VersaoQuiosque)]
[assembly: System.Reflection.AssemblyTitle("AcessoTI - quiosque")]

namespace AcessoTI.Quiosque
{
    public static class Program
    {
        private static TelaQuiosque _tela;

        [STAThread]
        public static int Main(string[] args)
        {
            Tls.Configurar();
            try { Process.GetCurrentProcess().PriorityClass = ProcessPriorityClass.BelowNormal; } catch { }
            Log.Iniciar(Path.Combine(Config.PastaLogs, "quiosque.log"), false);
            Log.Info("AcessoTI " + Config.VersaoQuiosque + " iniciando (usuário " + SistemaInfo.UsuarioAtual() + ")");

            Mutex instancia = null;
            try
            {
                bool criado;
                instancia = new Mutex(true, Config.MutexQuiosque, out criado);
                if (!criado)
                {
                    Log.Info("Já existe um quiosque nesta sessão; saindo");
                    return 0;
                }
            }
            catch (Exception ex) { Log.Aviso("Mutex de instância indisponível: " + ex.Message); }

            AppDomain.CurrentDomain.UnhandledException += delegate(object s, UnhandledExceptionEventArgs e)
            {
                // Thread de fundo morreu: o processo vai encerrar → o PC fica livre (nunca travado).
                Log.Erro("Exceção não tratada (fatal=" + e.IsTerminating + ")", e.ExceptionObject as Exception);
            };
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.ThreadException += delegate(object s, ThreadExceptionEventArgs e)
            {
                Log.Erro("Exceção na UI; entrando em modo de emergência", e.Exception);
                try { if (_tela != null) _tela.ModoEmergencia(); }
                catch (Exception ex) { Log.Erro("Modo de emergência falhou; encerrando para não travar o PC", ex); Environment.Exit(2); }
            };

            try
            {
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);

                LogicaQuiosque logica = null;
                try { logica = new LogicaQuiosque(DependenciasQuiosque.Reais()); }
                catch (Exception ex) { Log.Erro("Falha ao montar a lógica; tela em modo de emergência", ex); }

                _tela = new TelaQuiosque(logica);
                Application.Run(_tela);
                Log.Info("Quiosque encerrado");
                return 0;
            }
            catch (Exception ex)
            {
                // Se nem a tela sobe, sair: um quiosque quebrado não pode prender o usuário.
                Log.Erro("Erro fatal no quiosque; encerrando", ex);
                return 1;
            }
            finally
            {
                GC.KeepAlive(instancia);
            }
        }
    }
}
