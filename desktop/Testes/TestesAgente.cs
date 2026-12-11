// Testes dos grupos novos: Relogio, Diagnostico, RustDesk (parse + bloqueio), Atualizador, LogicaAgente, Ferramentas.
// Parte da mesma classe Programa (usa Ok/Igual/Pasta/D/_tmp do runner).
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Text;
using AcessoTI.Comum;
using AcessoTI.Agente;

namespace AcessoTI.Testes
{
    // ---------------- dublês do agente ----------------

    public class ProcessosFalso : IProcessos
    {
        public const string PastaPadrao = @"C:\Program Files\Fornecedor";
        /// <summary>Nomes simples: viram processos em C:\Program Files\Fornecedor\nome(.exe).</summary>
        public List<string> Lista = new List<string>();
        /// <summary>Processos com caminho explícito (null = desconhecido).</summary>
        public List<ProcessoInfo> ComCaminho = new List<ProcessoInfo>();
        public bool Lanca;
        public IList<ProcessoInfo> Listar()
        {
            if (Lanca) throw new Exception("boom");
            List<ProcessoInfo> r = new List<ProcessoInfo>();
            foreach (string n in Lista)
            {
                string nome = n.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? n.Substring(0, n.Length - 4) : n;
                r.Add(new ProcessoInfo(nome, PastaPadrao + "\\" + nome + ".exe"));
            }
            r.AddRange(ComCaminho);
            return r;
        }
    }

    public class ServicosFalso : IServicos
    {
        public Dictionary<string, EstadoServico> Estados = new Dictionary<string, EstadoServico>();
        public int Paradas, Inicios;
        public bool FalharParar, FalharIniciar;

        public EstadoServico Estado(string nome)
        {
            EstadoServico e;
            return Estados.TryGetValue(nome, out e) ? e : EstadoServico.NaoExiste;
        }
        public bool Parar(string nome, TimeSpan espera)
        {
            Paradas++;
            if (FalharParar) return false;
            Estados[nome] = EstadoServico.Parado;
            return true;
        }
        public bool Iniciar(string nome, TimeSpan espera)
        {
            Inicios++;
            if (FalharIniciar) return false;
            Estados[nome] = EstadoServico.Rodando;
            return true;
        }
    }

    public class ArquivosRemotoFalso : IArquivosRemoto
    {
        public Dictionary<string, string> Arquivos = new Dictionary<string, string>();
        public string LerTexto(string caminho) { string v; return Arquivos.TryGetValue(caminho, out v) ? v : null; }
        public bool Existe(string caminho) { return Arquivos.ContainsKey(caminho); }
        public void GravarTexto(string caminho, string texto) { Arquivos[caminho] = texto; }
        public void Apagar(string caminho) { Arquivos.Remove(caminho); }
    }

    public class BaixadorFalso : IBaixador
    {
        public ResultadoDownload Resposta = new ResultadoDownload();
        public string UltimaUrl;
        public long UltimoMax;
        public int Chamadas;
        public ResultadoDownload Baixar(string url, long maxBytes, int timeoutMs)
        {
            Chamadas++; UltimaUrl = url; UltimoMax = maxBytes;
            return Resposta;
        }
    }

    public static partial class Programa
    {
        // ======================= Relógio =======================
        private static void TesteRelogio()
        {
            DateTime baseLocal = new DateTime(2026, 11, 16, 12, 0, 0, DateTimeKind.Utc);
            DateTime[] agora = { baseLocal };
            Relogio r = new Relogio(delegate() { return agora[0]; });
            Ok(!r.Sincronizado, "começa não sincronizado");
            Igual(baseLocal, r.AgoraUtc(), "sem offset = relógio local");

            // Servidor 90 s à frente do local.
            r.Aprender(baseLocal.AddSeconds(90));
            Ok(r.Sincronizado, "sincronizado após aprender");
            Ok(Math.Abs((r.AgoraUtc() - baseLocal.AddSeconds(90)).TotalSeconds) < 1, "AgoraUtc reflete offset +90s");
            Ok(Math.Abs((r.Corrigir(baseLocal) - baseLocal.AddSeconds(90)).TotalSeconds) < 1, "Corrigir aplica offset");

            // Offset absurdo é recusado (não vira "relógio"): mantém o offset anterior.
            Ok(!r.Aprender(baseLocal.AddDays(100000)), "offset absurdo recusado");
            Ok(Math.Abs(r.Offset.TotalSeconds - 90) < 1, "offset mantido após valor absurdo");

            // Header Date RFC 1123.
            DateTime? d = Relogio.LerDataHttp("Mon, 16 Nov 2026 12:00:00 GMT");
            Ok(d.HasValue && d.Value == new DateTime(2026, 11, 16, 12, 0, 0, DateTimeKind.Utc), "LerDataHttp parse");
            Ok(!Relogio.LerDataHttp("lixo").HasValue && !Relogio.LerDataHttp(null).HasValue, "LerDataHttp inválido → null");

            Ok(Relogio.HostConfiavel("https://firestore.googleapis.com/v1/x") &&
               Relogio.HostConfiavel("https://identitytoolkit.googleapis.com/") , "googleapis é confiável");
            Ok(!Relogio.HostConfiavel("http://firestore.googleapis.com/") , "http não é confiável");
            Ok(!Relogio.HostConfiavel("https://evil.com/googleapis.com") , "outro host não é confiável");

            // Salvar/Carregar o offset.
            string arq = Path.Combine(Pasta("relogio"), "relogio.json");
            r.Salvar(arq);
            Relogio r2 = new Relogio(delegate() { return agora[0]; });
            Ok(r2.Carregar(arq) && r2.Sincronizado, "carrega offset salvo");
            Ok(Math.Abs(r2.Offset.TotalSeconds - 90) < 1, "offset carregado = 90s");
            // Arquivo velho (local muito à frente) não é usado.
            agora[0] = baseLocal.AddDays(30);
            Relogio r3 = new Relogio(delegate() { return agora[0]; });
            Ok(!r3.Carregar(arq), "offset salvo expira após 7 dias");

            // HttpComRelogio aprende do header de resposta do Google.
            agora[0] = baseLocal;
            Relogio r4 = new Relogio(delegate() { return agora[0]; });
            IHttp fake = new HttpDataFixa(baseLocal.AddSeconds(45));
            HttpComRelogio hc = new HttpComRelogio(fake, r4);
            hc.Enviar(new Requisicao("GET", "https://firestore.googleapis.com/v1/x"));
            Ok(r4.Sincronizado && Math.Abs(r4.Offset.TotalSeconds - 45) < 1, "HttpComRelogio aprende do Date do Google");
            Relogio r5 = new Relogio(delegate() { return agora[0]; });
            new HttpComRelogio(new HttpDataFixa(baseLocal.AddSeconds(45)), r5).Enviar(new Requisicao("GET", "https://evil.com/x"));
            Ok(!r5.Sincronizado, "não aprende de host não confiável");
        }

        // ======================= Diagnóstico =======================
        private static void TesteDiagnostico()
        {
            Igual("foo", Diagnostico.Normalizar("Foo.EXE"), "tira .exe e minúsculo");
            Igual("bar", Diagnostico.Normalizar("  BAR  "), "tira espaços");
            Ok(Diagnostico.Normalizar("") == null && Diagnostico.Normalizar("   ") == null, "vazio → null");
            Ok(Diagnostico.Normalizar(null) == null, "null → null");
            Ok(Diagnostico.Normalizar(new string('x', 200)) == null, "nome gigante → null");
            Ok(Diagnostico.Normalizar("..\\evil") == null, "barra invertida → null");
            Ok(Diagnostico.Normalizar("a/b") == null, "barra → null");
            Ok(Diagnostico.Normalizar("..") == null, ".. → null");
            Ok(Diagnostico.Normalizar("my..app") == null, "'..' no meio → null");
            Igual("diag-tool_2", Diagnostico.Normalizar("Diag-Tool_2.exe"), "hífen/underscore/dígito ok");

            // Lista maliciosa: gigantes, caminhos, vazios, 1000 itens → ≤50, válidos e sem repetição.
            List<object> bruto = new List<object>();
            bruto.Add("App1.exe");
            bruto.Add("app1");           // duplicata após normalizar
            bruto.Add("../../etc/passwd");
            bruto.Add("");
            bruto.Add(new string('z', 500));
            bruto.Add(123);              // não-string
            for (int i = 0; i < 1000; i++) bruto.Add("proc" + i + ".exe");
            List<string> norm = Diagnostico.NormalizarLista(bruto);
            Ok(norm.Count <= Diagnostico.MaxEntradasConfig, "lista normalizada ≤ 50");
            Ok(norm.Contains("app1"), "mantém app1");
            Ok(!norm.Contains("") && !norm.Contains("../../etc/passwd"), "descarta vazio/caminho");
            Ok(SemRepetidos(norm), "sem repetição");

            Ok(Diagnostico.NormalizarLista("string solta").Count == 0, "string (não lista) → vazio");
            Ok(Diagnostico.NormalizarLista(null).Count == 0, "null → vazio");

            // Encontrar: nomes da config que estão rodando, ≤10, casando por normalização.
            List<string> alvos = new List<string>(new string[] { "diagprog", "outro", "motortool" });
            string[] rodando = { "DiagProg.exe", "chrome", "MotorTool", "DIAGPROG" };
            List<string> achados = Diagnostico.Encontrar(alvos, rodando);
            Ok(achados.Contains("diagprog") && achados.Contains("motortool") && !achados.Contains("outro"), "casa ignorando caixa e .exe");
            Igual(2, achados.Count, "sem duplicar");

            List<string> muitos = new List<string>();
            for (int i = 0; i < 30; i++) muitos.Add("p" + i);
            List<string> rod2 = new List<string>();
            for (int i = 0; i < 30; i++) rod2.Add("p" + i);
            Ok(Diagnostico.Encontrar(muitos, rod2).Count <= Diagnostico.MaxEncontrados, "máx 10 encontrados");
        }

        // ======================= RustDesk: parse =======================
        private static void TesteRustDeskId()
        {
            Igual("123456789", RustDesk.ExtrairId("id = \"123456789\"\nrelay = 'x'"), "id entre aspas");
            Igual("abcDEF12", RustDesk.ExtrairId("rendezvous = 1\nid=abcDEF12\n"), "id sem aspas");
            Ok(RustDesk.ExtrairId("# id = 999\nnada = 1") == null, "comentário não vale");
            Ok(RustDesk.ExtrairId("id = \"\"") == null, "id vazio → null");
            Ok(RustDesk.ExtrairId("id = \"../etc\"") == null, "id com caracteres inválidos → null");
            Ok(RustDesk.ExtrairId("id = \"" + new string('9', 40) + "\"") == null, "id longo demais → null");
            Ok(RustDesk.ExtrairId("id = \"12 34; rm -rf\"") == null, "injeção → null");
            Ok(RustDesk.ExtrairId("semid = 1") == null, "sem chave id → null");
            Ok(RustDesk.ExtrairId(null) == null && RustDesk.ExtrairId("") == null, "vazio → null");
            Ok(RustDesk.IdValido("A1b2") && !RustDesk.IdValido("a b") && !RustDesk.IdValido(null), "IdValido");

            // LerId percorre caminhos até achar um válido.
            ArquivosRemotoFalso arq = new ArquivosRemotoFalso();
            arq.Arquivos["/x/RustDesk2.toml"] = "id = \"invål!d\"";       // inválido
            arq.Arquivos["/y/RustDesk.toml"] = "id = \"BOA12345\"";        // válido
            Igual("BOA12345", RustDesk.LerId(arq, new string[] { "/x/RustDesk2.toml", "/y/RustDesk.toml" }), "LerId pega o 1º válido");
            Ok(RustDesk.LerId(arq, new string[] { "/nao/existe.toml" }) == null, "sem arquivo → null");
        }

        // ======================= RustDesk: bloqueio/religa =======================
        private static void TesteRustDeskBloqueio()
        {
            string est = Path.Combine(Pasta("remoto"), "remoto_parado.json");
            ServicosFalso sv = new ServicosFalso();
            ArquivosRemotoFalso arq = new ArquivosRemotoFalso();
            TravaRemoto trava = new TravaRemoto(sv, arq, est, "RustDesk", TimeSpan.FromSeconds(1));

            // Serviço rodando + diagnóstico ativo + config true → para e marca que foi o agente.
            sv.Estados["RustDesk"] = EstadoServico.Rodando;
            bool bloq = trava.Avaliar(true, true, "DiagProg");
            Ok(bloq, "bloqueado durante diagnóstico");
            Igual(1, sv.Paradas, "parou o serviço uma vez");
            Igual(EstadoServico.Parado, sv.Estado("RustDesk"), "serviço parado");
            Ok(arq.Existe(est), "estado 'o agente parou' persistido");

            // Chamar de novo durante o diagnóstico não para outra vez.
            trava.Avaliar(true, true, "DiagProg");
            Igual(1, sv.Paradas, "não para duas vezes");

            // Diagnóstico acabou → religa (porque foi o agente) e limpa o estado.
            bool bloq2 = trava.Avaliar(false, true, "");
            Ok(!bloq2, "desbloqueado ao fim do diagnóstico");
            Igual(1, sv.Inicios, "religou o serviço");
            Igual(EstadoServico.Rodando, sv.Estado("RustDesk"), "serviço rodando de novo");
            Ok(!arq.Existe(est), "estado limpo após religar");

            // Serviço parado por OUTRA pessoa (sem estado) e diagnóstico acaba → NÃO religa.
            ServicosFalso sv2 = new ServicosFalso();
            ArquivosRemotoFalso arq2 = new ArquivosRemotoFalso();
            TravaRemoto t2 = new TravaRemoto(sv2, arq2, est + "2", "RustDesk", TimeSpan.FromSeconds(1));
            sv2.Estados["RustDesk"] = EstadoServico.Parado;
            t2.Avaliar(false, true, "");
            Igual(0, sv2.Inicios, "não religa o que não foi o agente que parou");

            // Já parado pelo outro E diagnóstico ativo: não reivindica (não religará depois).
            sv2.Estados["RustDesk"] = EstadoServico.Parado;
            Ok(!t2.Avaliar(true, true, "x"), "parado por outro: não reivindica o bloqueio");
            Igual(0, sv2.Paradas, "não tenta parar o que já está parado por outro");

            // Config desligada: não bloqueia mesmo com diagnóstico.
            ServicosFalso sv3 = new ServicosFalso();
            sv3.Estados["RustDesk"] = EstadoServico.Rodando;
            TravaRemoto t3 = new TravaRemoto(sv3, new ArquivosRemotoFalso(), est + "3", "RustDesk", TimeSpan.FromSeconds(1));
            Ok(!t3.Avaliar(true, false, "x"), "config desligada → não bloqueia");
            Igual(0, sv3.Paradas, "config desligada → não para");

            // Serviço não instalado: não faz nada.
            ServicosFalso sv4 = new ServicosFalso();
            TravaRemoto t4 = new TravaRemoto(sv4, new ArquivosRemotoFalso(), est + "4", "RustDesk", TimeSpan.FromSeconds(1));
            Ok(!t4.Avaliar(true, true, "x"), "serviço inexistente → não bloqueia");
            Igual(0, sv4.Paradas, "serviço inexistente → nada a parar");
        }

        // ======================= Atualizador =======================
        private static void TesteAtualizador()
        {
            string priv, pub, priv2, pub2;
            Assinatura.GerarChaves(2048, out priv, out pub);
            Assinatura.GerarChaves(2048, out priv2, out pub2);

            byte[] novo = ComMz(new string('n', 2000));
            string sha = Assinatura.Sha256Hex(novo);
            string sig = Convert.ToBase64String(Assinatura.Assinar(novo, priv));

            string pasta = Pasta("atu");
            string exe = Path.Combine(pasta, "AgenteTI.exe");
            byte[] antigo = ComMz("antigo");
            File.WriteAllBytes(exe, antigo);

            ConfigAtualizacao cfg = Cfg("2.1.0", "https://srv.local/AgenteTI.exe", sha, sig);

            // http (não https) → ConfigInvalida.
            Igual(ResultadoAtualizar.ConfigInvalida,
                NovoAtualizador(pub, novo).Atualizar(Cfg("2.1.0", "http://srv/x", sha, sig), "2.0.0", exe), "url http → ConfigInvalida");

            // versão igual/menor → SemNovidade.
            Igual(ResultadoAtualizar.SemNovidade, NovoAtualizador(pub, novo).Atualizar(Cfg("2.0.0", "https://s/x", sha, sig), "2.0.0", exe), "versão igual → SemNovidade");
            Igual(ResultadoAtualizar.SemNovidade, NovoAtualizador(pub, novo).Atualizar(Cfg("1.9.0", "https://s/x", sha, sig), "2.0.0", exe), "versão menor → SemNovidade");

            // sem chave → SemChave, não atualiza.
            Igual(ResultadoAtualizar.SemChave, NovoAtualizador(null, novo).Atualizar(cfg, "2.0.0", exe), "sem chave → SemChave");

            // hash errado → FalhaVerificacao.
            Igual(ResultadoAtualizar.FalhaVerificacao,
                NovoAtualizador(pub, novo).Atualizar(Cfg("2.1.0", "https://s/x", Assinatura.Sha256Hex(ComMz("outro")), sig), "2.0.0", exe), "hash errado → FalhaVerificacao");

            // assinatura errada (outra chave) → FalhaVerificacao.
            Igual(ResultadoAtualizar.FalhaVerificacao,
                NovoAtualizador(pub2, novo).Atualizar(cfg, "2.0.0", exe), "assinatura de outra chave → FalhaVerificacao");

            // sem MZ → FalhaVerificacao.
            byte[] semMz = Encoding.ASCII.GetBytes("ZM não é exe " + new string('a', 100));
            Igual(ResultadoAtualizar.FalhaVerificacao,
                NovoAtualizador(pub, semMz).Atualizar(Cfg("2.1.0", "https://s/x", Assinatura.Sha256Hex(semMz),
                    Convert.ToBase64String(Assinatura.Assinar(semMz, priv))), "2.0.0", exe), "sem MZ → FalhaVerificacao");

            // arquivo grande demais (download não entrega bytes) → FalhaDownload.
            BaixadorFalso grande = new BaixadorFalso();
            grande.Resposta = new ResultadoDownload();
            grande.Resposta.Status = 200; grande.Resposta.Dados = null; grande.Resposta.Erro = "excedeu";
            Igual(ResultadoAtualizar.FalhaDownload, new Atualizador(grande, pub, Atualizador.TamanhoMaximo, 1000).Atualizar(cfg, "2.0.0", exe), "download vazio → FalhaDownload");
            Igual(Atualizador.TamanhoMaximo, grande.UltimoMax, "passou o teto de 50 MB ao baixador");

            // nada disso trocou o exe.
            Ok(IguaisBytes(File.ReadAllBytes(exe), antigo), "exe intacto após as falhas");
            Ok(!File.Exists(exe + ".old"), "sem .old após as falhas");

            // sucesso: troca renomeando o antigo para .old e grava o novo.
            Igual(ResultadoAtualizar.Atualizado, NovoAtualizador(pub, novo).Atualizar(cfg, "2.0.0", exe), "versão maior válida → Atualizado");
            Ok(IguaisBytes(File.ReadAllBytes(exe), novo), "exe agora é o novo");
            Ok(File.Exists(exe + ".old") && IguaisBytes(File.ReadAllBytes(exe + ".old"), antigo), ".old = binário anterior");

            // LimparOld apaga só .old.
            File.WriteAllBytes(Path.Combine(pasta, "x.old"), new byte[] { 1 });
            Atualizador.LimparOld(pasta);
            Ok(!File.Exists(exe + ".old") && !File.Exists(Path.Combine(pasta, "x.old")), "LimparOld apagou os .old");
            Ok(File.Exists(exe), "LimparOld não apagou o exe");
        }

        // ======================= LogicaAgente =======================
        private static void TesteLogicaAgente()
        {
            // ConfigAgente: intervalo mínimo e padrão.
            Igual(10, ConfigAgente.De(null).IntervaloHeartbeatMin, "sem doc → 10 min");
            Igual(5, ConfigAgente.De(DocCfg(2.0, null, null)).IntervaloHeartbeatMin, "intervalo 2 → mínimo 5");
            Igual(20, ConfigAgente.De(DocCfg(20.0, null, null)).IntervaloHeartbeatMin, "intervalo 20 respeitado");
            Ok(ConfigAgente.De(DocCfg(null, null, null)).BloquearRemoto, "bloquear_remoto ausente → true");
            Ok(!ConfigAgente.De(DocCfg(null, false, null)).BloquearRemoto, "bloquear_remoto false respeitado");

            // Login anônimo desligado no Firebase (signUp 400): ciclo roda inteiro, sem heartbeat e sem exceção.
            AgenteAmbiente sem = NovoAgente(false);
            sem.F.Interceptar = delegate(Requisicao r)
            {
                return r.Url.StartsWith(Config.UrlSignUp) ? FirestoreFalso.ErroJson(400, "INVALID_ARGUMENT", "ADMIN_ONLY_OPERATION") : null;
            };
            bool lancou = false;
            try { sem.Logica.Ciclo(true); } catch { lancou = true; }
            Ok(!lancou, "sem identidade: ciclo não lança");
            Ok(!sem.Logica.Heartbeat(null), "sem identidade: heartbeat não tenta");
            Igual(0, sem.F.Contar("POST", ":commit"), "sem identidade: nenhuma escrita no Firestore");

            AgenteAmbiente a = NovoAgente(pubNulo: false);

            // Identidade criada + registro do dispositivo (via commit, pendente, REQUEST_TIME).
            Ok(a.Logica.GarantirIdentidadeERegistro(), "registro ok");
            string uid = a.Logica.Uid;
            Ok(uid != null && a.F.SignUps == 1, "identidade anônima criada");
            Dictionary<string, object> disp = a.F.Ler("dispositivos/" + uid);
            Ok(disp != null, "dispositivos/{uid} criado");
            Igual("pendente", disp["status_aprovacao"], "nasce pendente");
            Ok(disp.ContainsKey("criado_em") && disp["criado_em"] is DateTime, "criado_em = REQUEST_TIME");
            Ok(disp.ContainsKey("ultimo_contato") && disp["ultimo_contato"] is DateTime, "ultimo_contato = REQUEST_TIME");

            // Heartbeat: só campos permitidos, tipos certos.
            LogicaAgente.EstadoDiagnostico diag = new LogicaAgente.EstadoDiagnostico();
            diag.Ativo = true;
            diag.Processos = new List<string>(new string[] { "diagprog" });
            diag.RustDeskId = "ABC12345";
            diag.RemotoBloqueado = true;
            int commitsAntes = a.F.Commits.Count;
            Ok(!a.Logica.Heartbeat(diag), "pendente recém-registrado: heartbeat só depois de 6 h");
            Igual(commitsAntes, a.F.Commits.Count, "pendente < 6 h: nenhuma escrita tentada");
            Igual("pendente", a.Logica.StatusAprovacao, "status lido antes do heartbeat");
            a.Rel.Avancar(TimeSpan.FromHours(6));
            Ok(a.Logica.Heartbeat(diag), "pendente após 6 h: heartbeat enviado");
            Dictionary<string, object> hb = a.F.Ler("dispositivos/" + uid);
            Ok(hb["diagnostico_ativo"] is bool && (bool)hb["diagnostico_ativo"], "diagnostico_ativo bool");
            Ok(hb["remoto_bloqueado"] is bool && (bool)hb["remoto_bloqueado"], "remoto_bloqueado bool");
            Ok(hb["diagnostico_processos"] is IList && ((IList)hb["diagnostico_processos"]).Count == 1, "diagnostico_processos lista");
            Igual("ABC12345", hb["rustdesk_id"], "rustdesk_id string");
            Ok(hb["versao_agente"] is string, "versao_agente string");
            Igual("pendente", hb["status_aprovacao"], "heartbeat NÃO altera status_aprovacao");

            Ok(!a.Logica.Heartbeat(diag), "pendente: segundo heartbeat logo em seguida não é tentado");

            // Aprovado: regra dos 60 s; heartbeat imediato é negado (403) e tolerado (não lança, retorna false).
            Dictionary<string, object> dv = a.F.Ler("dispositivos/" + uid);
            dv["status_aprovacao"] = "aprovado"; dv["equipamento_id"] = "EQ1";
            a.F.Definir("dispositivos/" + uid, dv);
            a.F.MinSegundosEntreHeartbeat = 60;
            Ok(!a.Logica.Heartbeat(diag), "aprovado: heartbeat < 60 s → 403 adiado (false) sem lançar");
            a.Rel.Avancar(TimeSpan.FromSeconds(61));
            Ok(a.Logica.Heartbeat(diag), "aprovado: após 61 s o heartbeat passa");
            a.F.MinSegundosEntreHeartbeat = 0;

            // Falha de rede não derruba o ciclo.
            a.F.SemRede = true;
            try { a.Logica.Ciclo(true); Ok(true, "Ciclo sem rede não lança"); }
            catch (Exception ex) { Ok(false, "Ciclo sem rede lançou " + ex.GetType().Name); }
            a.F.SemRede = false;

            // AvaliarDiagnosticoERemoto: processo configurado rodando → diagnóstico ativo e serviço parado.
            a.Servicos.Estados["RustDesk"] = EstadoServico.Rodando;
            a.Procs.Lista = new List<string>(new string[] { "DiagProg.exe", "chrome" });
            ConfigAgente cfg = new ConfigAgente();
            cfg.ProcessosDiagnostico = new List<string>(new string[] { "diagprog" });
            cfg.BloquearRemoto = true;
            LogicaAgente.EstadoDiagnostico ed = a.Logica.AvaliarDiagnosticoERemoto(cfg);
            Ok(ed.Ativo && ed.RemotoBloqueado, "diagnóstico ativo bloqueia o remoto");
            Igual(EstadoServico.Parado, a.Servicos.Estado("RustDesk"), "RustDesk parado no diagnóstico");
            // Diagnóstico some → religa.
            a.Procs.Lista = new List<string>(new string[] { "chrome" });
            LogicaAgente.EstadoDiagnostico ed2 = a.Logica.AvaliarDiagnosticoERemoto(cfg);
            Ok(!ed2.Ativo && !ed2.RemotoBloqueado, "sem diagnóstico, remoto liberado");
            Igual(EstadoServico.Rodando, a.Servicos.Estado("RustDesk"), "RustDesk religado");
        }

        // ======================= Ferramentas (fluxo de assinatura) =======================
        private static void TesteFerramentas()
        {
            string pasta = Pasta("ferr");
            string chaves = Path.Combine(pasta, "chaves");
            string exe = Path.Combine(pasta, "AcessoTI.exe");
            byte[] bytes = ComMz("conteudo " + new string('k', 1000));
            File.WriteAllBytes(exe, bytes);

            string saida;
            Igual(0, Ferramenta(out saida, "gerar-chaves", chaves), "gerar-chaves → 0");
            string arqPriv = Path.Combine(chaves, "chave_privada.xml"), arqPub = Path.Combine(chaves, "chave_publica.xml");
            Ok(File.Exists(arqPriv) && File.Exists(arqPub), "gravou as duas chaves");
            Ok(saida.Contains("FORA da rede"), "avisa para guardar a privada fora da rede");
            Ok(File.ReadAllText(arqPub).IndexOf("<D>", StringComparison.Ordinal) < 0, "pública não contém parte privada");
            Igual(1, Ferramenta(out saida, "gerar-chaves", chaves), "não sobrescreve chaves existentes");

            Igual(0, Ferramenta(out saida, "assinar", exe, arqPriv), "assinar → 0");
            string sha = Assinatura.Sha256Hex(bytes);
            Ok(saida.Contains(sha), "imprime o sha256");
            Ok(saida.Contains("\"url_download\"") && saida.Contains("\"assinatura\""), "imprime o JSON");
            string sig = ValorDe(saida, "assinatura:");
            Ok(!string.IsNullOrEmpty(sig), "imprime a assinatura base64");

            Igual(0, Ferramenta(out saida, "verificar", exe, sig, arqPub), "verificar original → 0");
            byte[] adult = (byte[])bytes.Clone();
            adult[50] ^= 0x01;
            File.WriteAllBytes(exe, adult);
            Igual(1, Ferramenta(out saida, "verificar", exe, sig, arqPub), "verificar adulterado → 1");
            Ok(Atualizador.LerChavePublica(arqPub) != null, "agente lê a chave pública gerada");
            Igual(2, Ferramenta(out saida), "sem argumentos → uso (2)");
        }

        private static int Ferramenta(out string saida, params string[] args)
        {
            TextWriter o = Console.Out, e = Console.Error;
            StringWriter sw = new StringWriter();
            Console.SetOut(sw); Console.SetError(sw);
            try { return AcessoTI.Ferramentas.AssinarAtualizacao.Main(args); }
            finally { Console.SetOut(o); Console.SetError(e); saida = sw.ToString(); }
        }

        private static string ValorDe(string texto, string rotulo)
        {
            foreach (string l in texto.Split('\n'))
                if (l.StartsWith(rotulo, StringComparison.Ordinal)) return l.Substring(rotulo.Length).Trim();
            return null;
        }

        // ---------------- auxiliares ----------------

        private const string RustSistema = @"C:\Windows\ServiceProfiles\LocalService\AppData\Roaming\RustDesk\config\RustDesk.toml";
        private const string RustUsuario = @"C:\Users\joao\AppData\Roaming\RustDesk\config\RustDesk.toml";

        private class AgenteAmbiente
        {
            public FirestoreFalso F;
            public RelogioFalso Rel;
            public ProcessosFalso Procs;
            public ServicosFalso Servicos;
            public ArquivosRemotoFalso ArqRemoto;
            public BaixadorFalso Baixador;
            public LogicaAgente Logica;
            public string PastaFila;
            public string MutexFila;
        }

        private static AgenteAmbiente NovoAgente(bool pubNulo)
        {
            AgenteAmbiente a = new AgenteAmbiente();
            a.F = new FirestoreFalso();
            a.Rel = new RelogioFalso();
            a.F.Agora = a.Rel.Ler;
            a.Procs = new ProcessosFalso();
            a.Servicos = new ServicosFalso();
            a.ArqRemoto = new ArquivosRemotoFalso();
            a.Baixador = new BaixadorFalso();

            DependenciasAgente d = new DependenciasAgente();
            d.Http = a.F;
            d.Protetor = new ProtetorFalso();
            d.Relogio = new Relogio(a.Rel.Ler);
            d.AgoraLocal = a.Rel.Ler;
            d.TemInternet = delegate() { return !a.F.SemRede; };
            d.ArquivoIdentidade = Path.Combine(Pasta("agid"), "identidade.dat");
            d.PastaFila = Pasta("agfila");
            d.ArquivoRelogio = Path.Combine(Pasta("agrel"), "relogio.json");
            d.ArquivoEstadoRemoto = Path.Combine(Pasta("agrem"), "remoto_parado.json");
            d.VersaoAgente = "2.0.0";
            d.CaminhoExeAgente = Path.Combine(Pasta("agexe"), "AgenteTI.exe");
            d.CaminhoExeQuiosque = Path.Combine(Pasta("agexe2"), "AcessoTI.exe");
            d.ChavePublicaXml = pubNulo ? null : "<RSAKeyValue></RSAKeyValue>";
            d.Processos = a.Procs;
            d.PastasProtegidas = new List<string>(new string[] { @"C:\Program Files", @"C:\Program Files (x86)", @"C:\Windows" });
            d.CaminhosRustDeskSistema = new List<string>(new string[] { RustSistema });
            d.CaminhosRustDeskUsuarios = new List<string>(new string[] { RustUsuario });
            d.NomeMutexFila = NomeMutex();
            d.Servicos = a.Servicos;
            d.ArquivosRemoto = a.ArqRemoto;
            d.Baixador = a.Baixador;
            d.TimeoutHttpMs = 1000;
            a.PastaFila = d.PastaFila;
            a.MutexFila = d.NomeMutexFila;
            a.Logica = new LogicaAgente(d);
            return a;
        }

        private static Atualizador NovoAtualizador(string chavePublicaXml, byte[] bytesDownload)
        {
            BaixadorFalso b = new BaixadorFalso();
            b.Resposta = new ResultadoDownload();
            b.Resposta.Status = 200;
            b.Resposta.Dados = bytesDownload;
            return new Atualizador(b, chavePublicaXml, Atualizador.TamanhoMaximo, 1000);
        }

        private static ConfigAtualizacao Cfg(string versao, string url, string sha, string sig)
        {
            ConfigAtualizacao c = new ConfigAtualizacao();
            c.Versao = versao; c.UrlDownload = url; c.Sha256Hex = sha; c.AssinaturaBase64 = sig;
            return c;
        }

        private static Documento DocCfg(double? intervalo, bool? bloquear, List<object> procs)
        {
            Documento d = new Documento();
            if (intervalo.HasValue) d.Campos["intervalo_heartbeat_min"] = intervalo.Value;
            if (bloquear.HasValue) d.Campos["bloquear_remoto_em_diagnostico"] = bloquear.Value;
            if (procs != null) d.Campos["processos_diagnostico"] = procs;
            return d;
        }

        private static byte[] ComMz(string resto)
        {
            byte[] r = Encoding.ASCII.GetBytes("MZ" + resto);
            return r;
        }

        private static bool IguaisBytes(byte[] a, byte[] b)
        {
            if (a == null || b == null || a.Length != b.Length) return false;
            for (int i = 0; i < a.Length; i++) if (a[i] != b[i]) return false;
            return true;
        }

        private static bool SemRepetidos(List<string> l)
        {
            Dictionary<string, bool> v = new Dictionary<string, bool>();
            foreach (string s in l) { if (v.ContainsKey(s)) return false; v[s] = true; }
            return true;
        }
    }

    /// <summary>IHttp que responde 200 com um header Date fixo (para testar o aprendizado do relógio).</summary>
    public class HttpDataFixa : IHttp
    {
        private readonly DateTime _data;
        public HttpDataFixa(DateTime dataUtc) { _data = dataUtc; }
        public Resposta Enviar(Requisicao req)
        {
            Resposta r = new Resposta(200, "{}");
            r.DataServidorUtc = _data;
            return r;
        }
    }
}
