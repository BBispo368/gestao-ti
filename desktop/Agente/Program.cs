// AgenteTI.exe — serviço Windows (LocalSystem). Também:
//   AgenteTI.exe --console    roda o laço no console (depuração), encerra com Ctrl+C
//   AgenteTI.exe --uma-vez    roda UM ciclo completo e sai (diagnóstico/instalação)
using System;
using System.IO;
using System.Reflection;
using System.ServiceProcess;
using System.Threading;
using AcessoTI.Comum;

// Versão do agente nos metadados do exe (o próprio atualizador lê a versão instalada daqui).
[assembly: AssemblyVersion(AcessoTI.Agente.Programa.Versao)]
[assembly: AssemblyTitle("AcessoTI - agente")]

namespace AcessoTI.Agente
{
    public static class Programa
    {
        /// <summary>Versão do agente (incrementar a cada release). Precisa ser const para o atributo de assembly.</summary>
        public const string Versao = "2.0.0";

        public static int Main(string[] args)
        {
            Tls.Configurar();
            bool console = TemFlag(args, "--console");
            bool umaVez = TemFlag(args, "--uma-vez");
            Log.Iniciar(Path.Combine(Config.PastaAgente, "agente.log"), console || umaVez);
            Log.Info("AgenteTI " + Versao + " iniciando" + (console ? " (console)" : umaVez ? " (uma-vez)" : " (serviço)"));

            try
            {
                if (umaVez)
                {
                    LogicaAgente logica = new LogicaAgente(DependenciasAgente.Reais(Versao));
                    logica.Preparar();
                    logica.Ciclo(true);
                    Log.Info("AgenteTI: ciclo único concluído");
                    return logica.PrecisaReiniciar ? LogicaAgente.CodigoSairParaReiniciar : 0;
                }
                if (console)
                {
                    LogicaAgente logica = new LogicaAgente(DependenciasAgente.Reais(Versao));
                    logica.Preparar();
                    ManualResetEvent sair = new ManualResetEvent(false);
                    Console.CancelKeyPress += delegate(object s, ConsoleCancelEventArgs e) { e.Cancel = true; sair.Set(); };
                    Console.Error.WriteLine("AgenteTI em modo console. Ctrl+C para sair.");
                    while (!sair.WaitOne(TimeSpan.FromSeconds(30)))
                    {
                        try
                        {
                            logica.Ciclo(false);
                            if (logica.PrecisaReiniciar) { Console.Error.WriteLine("Novo binário instalado; saindo."); return LogicaAgente.CodigoSairParaReiniciar; }
                        }
                        catch (Exception ex) { Log.Erro("AgenteTI console: ciclo falhou", ex); }
                    }
                    return 0;
                }

                // Aberto à mão (duplo clique ou cmd sem parâmetro): o Windows recusaria iniciar como
                // serviço com um popup confuso. Mostra a ajuda. O SCM nunca é interativo.
                if (Environment.UserInteractive)
                {
                    MostrarAjuda();
                    return 1;
                }

                // Serviço.
                LogicaAgente servicoLogica = new LogicaAgente(DependenciasAgente.Reais(Versao));
                ServiceBase.Run(new ServiceBase[] { new ServicoAgente(servicoLogica) });
                return 0;
            }
            catch (Exception ex)
            {
                Log.Erro("AgenteTI: erro fatal", ex);
                return 2;
            }
        }

        private static void MostrarAjuda()
        {
            string txt =
                "AgenteTI " + Versao + " - este programa roda como servico do Windows.\r\n\r\n" +
                "Para testar manualmente (cmd como administrador):\r\n" +
                "  AgenteTI.exe --uma-vez    roda um ciclo e sai\r\n" +
                "  AgenteTI.exe --console    roda em loop (Ctrl+C para sair)\r\n\r\n" +
                "Log: " + Path.Combine(Config.PastaAgente, "agente.log");
            Log.Info("AgenteTI aberto sem parâmetro fora do serviço: mostrando ajuda");
            try { Console.WriteLine(txt); } catch { }
            // Duplo clique: a janela do console fecha na hora; segura até apertar uma tecla.
            try { if (!Console.IsInputRedirected) { Console.WriteLine("\r\nPressione qualquer tecla para fechar."); Console.ReadKey(true); } } catch { }
        }

        private static bool TemFlag(string[] args, string flag)
        {
            if (args == null) return false;
            string semTracos = flag.TrimStart('-');
            foreach (string a in args)
            {
                if (a == null) continue;
                // aceita --uma-vez, -uma-vez e /uma-vez
                string v = a.Trim().TrimStart('-', '/');
                if (v.Equals(semTracos, StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }
    }
}
