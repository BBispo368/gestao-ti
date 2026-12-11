// Monta os campos do heartbeat do dispositivo (dispositivos/{uid}). Só campos permitidos pelas regras
// (camposDispositivoUpdate), com tipos e tamanhos corretos. usuario_windows = usuário do console (o agente
// roda como SYSTEM, então usa WTS). A whitelist final é garantida por Dispositivo.Filtrar.
using System;
using System.Collections.Generic;
using AcessoTI.Comum;

namespace AcessoTI.Agente
{
    public class EntradaTelemetria
    {
        public string VersaoAgente;
        public bool DiagnosticoAtivo;
        public List<string> DiagnosticoProcessos;   // já normalizados (≤10, ≤60), podem ser null/vazio
        public string RustDeskId;                    // já validado ^[A-Za-z0-9]{1,32}$ ou null
        public bool RemotoBloqueado;
    }

    public static class Telemetria
    {
        /// <summary>
        /// Coleta do sistema (usuário do console) + campos específicos do agente. Devolve só o que as regras
        /// aceitam, com ultimo_contato marcado para o servidor (REQUEST_TIME via HoraServidor no PATCH).
        /// </summary>
        public static Dictionary<string, object> Montar(EntradaTelemetria e)
        {
            Dictionary<string, object> c;
            try { c = SistemaInfo.Coletar(Config.VersaoQuiosque, e != null ? e.VersaoAgente : null, true); }
            catch { c = new Dictionary<string, object>(); }

            // versao_quiosque real da instalação (não a constante da Comum): lê dos metadados do exe do quiosque.
            try
            {
                string vq = Versao.DoExecutavel(System.IO.Path.Combine(Config.PastaPrograma, "AcessoTI.exe"));
                if (vq != null) c["versao_quiosque"] = SistemaInfo.Recortar(vq, 20);
            }
            catch { }

            c["ultimo_contato"] = HoraServidor.Valor;

            if (e != null)
            {
                c["diagnostico_ativo"] = e.DiagnosticoAtivo;
                c["remoto_bloqueado"] = e.RemotoBloqueado;
                List<object> procs = new List<object>();
                if (e.DiagnosticoProcessos != null)
                    foreach (string p in e.DiagnosticoProcessos)
                    {
                        if (procs.Count >= 10) break;
                        string n = SistemaInfo.Recortar(p, 60);
                        if (!string.IsNullOrEmpty(n)) procs.Add(n);
                    }
                c["diagnostico_processos"] = procs;
                if (RustDesk.IdValido(e.RustDeskId)) c["rustdesk_id"] = e.RustDeskId;
            }

            // Garantia final: só os campos do dispositivo, recortados. diagnostico_processos é lista de string.
            Dictionary<string, object> filtrado = Dispositivo.Filtrar(ParaFiltro(c), false);
            // ultimo_contato/HoraServidor são preservados por Filtrar (bool/DateTime/HoraServidor passam).
            return filtrado;
        }

        /// <summary>Dispositivo.Filtrar espera IEnumerable&lt;string&gt; em diagnostico_processos; converte List&lt;object&gt;.</summary>
        private static Dictionary<string, object> ParaFiltro(Dictionary<string, object> c)
        {
            object procs;
            if (c.TryGetValue("diagnostico_processos", out procs))
            {
                List<string> l = new List<string>();
                System.Collections.IEnumerable en = procs as System.Collections.IEnumerable;
                if (en != null && !(procs is string))
                    foreach (object o in en) { string s = o as string; if (s != null) l.Add(s); }
                c["diagnostico_processos"] = l;
            }
            return c;
        }
    }
}
