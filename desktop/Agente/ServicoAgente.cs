// Casca ServiceBase: apenas liga/desliga o laço. Toda a lógica (testável) está em LogicaAgente.
// O laço roda em thread própria; o serviço nunca morre por exceção (cada ciclo é isolado).
using System;
using System.ServiceProcess;
using System.Threading;
using AcessoTI.Comum;

namespace AcessoTI.Agente
{
    public class ServicoAgente : ServiceBase
    {
        public const string Nome = "AgenteTI";
        public static readonly TimeSpan Passo = TimeSpan.FromSeconds(30);

        private readonly LogicaAgente _logica;
        private Thread _laco;
        private volatile bool _parar;
        private readonly ManualResetEvent _acordar = new ManualResetEvent(false);

        public ServicoAgente(LogicaAgente logica)
        {
            ServiceName = Nome;
            CanStop = true;
            CanShutdown = true;
            CanPauseAndContinue = false;
            AutoLog = false;
            _logica = logica;
        }

        protected override void OnStart(string[] args)
        {
            Log.Info("AgenteTI: iniciando serviço");
            _parar = false;
            _acordar.Reset();
            _laco = new Thread(Laco);
            _laco.IsBackground = true;
            _laco.Name = "AgenteTI.Laco";
            _laco.Start();
        }

        protected override void OnStop() { Encerrar(); }
        protected override void OnShutdown() { Encerrar(); }

        private void Encerrar()
        {
            Log.Info("AgenteTI: encerrando serviço");
            _parar = true;
            try { _acordar.Set(); } catch { }
            Thread l = _laco;
            if (l != null) { try { l.Join(TimeSpan.FromSeconds(10)); } catch { } }
        }

        private void Laco()
        {
            try { _logica.Preparar(); } catch (Exception ex) { Log.Erro("AgenteTI: preparar falhou", ex); }
            while (!_parar)
            {
                try
                {
                    _logica.Ciclo(false);
                    if (_logica.PrecisaReiniciar)
                    {
                        // Trocou o próprio AgenteTI.exe: sair com código 1 para o SCM reiniciar com o novo binário.
                        Log.Info("AgenteTI: novo binário instalado; saindo com código " + LogicaAgente.CodigoSairParaReiniciar + " para o SCM reiniciar");
                        Environment.Exit(LogicaAgente.CodigoSairParaReiniciar);
                        return;
                    }
                }
                catch (Exception ex) { Log.Erro("AgenteTI: ciclo falhou (continua rodando)", ex); }
                _acordar.WaitOne(Passo);
            }
        }
    }
}
