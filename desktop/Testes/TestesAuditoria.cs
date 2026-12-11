// Testes dos itens da auditoria de segurança/robustez:
//  1 arquivo gigante na fila/estado; 2 quiosque (fechamento/minimizar); 3 mutex da fila retido;
//  4 RustDesk ID só do perfil de serviço; 5 diagnóstico só de pastas protegidas;
//  6 campo codigo no create; 7 heartbeat por status (aprovado 60 s / pendente 6 h / revogado nada).
// Parte da mesma classe Programa (usa Ok/Igual/Pasta/D/_tmp/ItemMov/NovoAmbiente do runner).
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using AcessoTI.Comum;
using AcessoTI.Quiosque;
using AcessoTI.Agente;

namespace AcessoTI.Testes
{
    public static partial class Programa
    {
        private static void ExecutarAuditoria()
        {
            Executar("Auditoria 1: arquivo gigante na fila/estado", TesteArquivoGigante);
            Executar("Auditoria 2: quiosque fechamento/minimizar", TesteQuiosqueFechamento);
            Executar("Auditoria 3: mutex da fila retido", TesteMutexRetido);
            Executar("Auditoria 4: RustDesk ID só do perfil de serviço", TesteRustDeskModo);
            Executar("Auditoria 5: diagnóstico só de pastas protegidas", TesteDiagnosticoCaminho);
            Executar("Auditoria 6: codigo no create do dispositivo", TesteCodigoCreate);
            Executar("Auditoria 7: heartbeat por status", TesteHeartbeatStatus);
        }

        private static byte[] Bytes(int n, byte b)
        {
            byte[] r = new byte[n];
            for (int i = 0; i < n; i++) r[i] = b;
            return r;
        }

        // ======================= 1 =======================
        private static void TesteArquivoGigante()
        {
            string p = Pasta("gigante");
            string pequeno = Path.Combine(p, "p.txt");
            File.WriteAllBytes(pequeno, new byte[] { 0xEF, 0xBB, 0xBF, (byte)'o', (byte)'i' });
            Igual("oi", Arquivos.LerTexto(pequeno, 1024), "LerTexto com limite lê arquivo pequeno (sem BOM)");
            Igual("oi", Arquivos.LerTexto(pequeno, 5), "limite exato (5 bytes) ainda lê");
            Ok(Arquivos.LerTexto(pequeno, 4) == null, "1 byte acima do limite → null");
            string mega = Path.Combine(p, "mega.txt");
            File.WriteAllBytes(mega, Bytes(1024 * 1024, (byte)'a'));
            Ok(Arquivos.LerTexto(mega, FilaOffline.TamanhoMaximoItem) == null, "1 MB com limite 256 KB → null");
            Ok(Arquivos.LerBytes(mega, 1000) == null, "LerBytes 1 MB com limite → null");
            Lanca<FileNotFoundException>(delegate() { Arquivos.LerTexto(Path.Combine(p, "nao.txt"), 10); }, "inexistente lança como LerTexto");

            // Fila: item de 1 MB (nome válido) vai para rejeitados sem ser lido; o item normal segue.
            Ambiente a = NovoAmbiente("aprovado", "EQ1");
            string pf = Pasta("fila-gigante");
            FilaOffline f = new FilaOffline(pf, 100, NomeMutex());
            string idOk = f.Enfileirar(ItemMov("g1", "login", DateTime.UtcNow));
            string nomeGigante = "0000000000000000001_m_" + Guid.NewGuid().ToString("N") + ".json";
            byte[] lixo = Bytes(1024 * 1024, (byte)' ');
            lixo[0] = (byte)'{'; lixo[lixo.Length - 1] = (byte)'}';
            File.WriteAllBytes(Path.Combine(pf, nomeGigante), lixo);
            Igual(1, f.Contar(), "Contar ignora o item gigante");
            Ok(File.Exists(Path.Combine(f.PastaRejeitados, nomeGigante)) && !File.Exists(Path.Combine(pf, nomeGigante)), "item gigante movido para rejeitados");
            File.WriteAllBytes(Path.Combine(pf, nomeGigante), lixo); // plantado de novo
            Igual(1, f.Listar().Count, "Listar só devolve o item normal");
            File.WriteAllBytes(Path.Combine(pf, nomeGigante), lixo);
            ResultadoDrenagem r = f.Drenar(a.Fs, a.Ctx, null);
            Ok(r.Enviados == 1 && r.IdsEnviados.Contains(idOk), "drenagem envia o item normal");
            Ok(!File.Exists(Path.Combine(pf, nomeGigante)), "drenagem tirou o gigante da fila");
            Ok(a.F.Ler("movimentacoes/g1") != null, "movimentação normal no servidor");

            // estado_enviado gigante: ignorado e regravado normalmente.
            string pe = Pasta("estado-gigante");
            FilaOffline fe = new FilaOffline(pe, 100, NomeMutex());
            File.WriteAllBytes(Path.Combine(pe, "estado_enviado.txt"), Bytes(1024 * 1024, (byte)'9'));
            Ok(!fe.EstadoEnviadoEm().HasValue, "estado_enviado de 1 MB → ignorado");
            DateTime t = new DateTime(2026, 11, 16, 10, 0, 0, DateTimeKind.Utc);
            fe.RegistrarEstadoEnviado(t);
            Ok(fe.EstadoEnviadoEm() == t, "estado_enviado regravado após o gigante");

            // relógio e chave pública
            string arqRel = Path.Combine(Pasta("rel-gigante"), "relogio.json");
            File.WriteAllBytes(arqRel, Bytes(1024 * 1024, (byte)' '));
            Ok(!new Relogio(delegate() { return DateTime.UtcNow; }).Carregar(arqRel), "relogio.json de 1 MB → não carrega");
            string arqPub = Path.Combine(Pasta("pub-gigante"), "chave_publica.xml");
            File.WriteAllText(arqPub, "<RSAKeyValue>" + new string('x', 1024 * 1024) + "</RSAKeyValue>");
            Ok(Atualizador.LerChavePublica(arqPub) == null, "chave_publica.xml de 1 MB → null");
            // .toml do RustDesk
            string toml = Path.Combine(Pasta("toml-gigante"), "RustDesk.toml");
            File.WriteAllText(toml, "id = \"ABC123\"\n" + new string('#', 2 * 1024 * 1024));
            Ok(new ArquivosRemotoReais().LerTexto(toml) == null, "RustDesk.toml de 2 MB → null");
        }

        // ======================= 2 =======================
        private static void TesteQuiosqueFechamento()
        {
            Igual(AcaoFechamento.Cancelar, LogicaQuiosque.DecidirFechamento(MotivoFechamento.Usuario, true, false), "Alt+F4 bloqueado → cancela");
            Igual(AcaoFechamento.Cancelar, LogicaQuiosque.DecidirFechamento(MotivoFechamento.Usuario, false, false), "Alt+F4 liberado → cancela");
            Igual(AcaoFechamento.Permitir, LogicaQuiosque.DecidirFechamento(MotivoFechamento.DesligamentoWindows, true, false), "desligamento do Windows passa sem registro");
            Igual(AcaoFechamento.Permitir, LogicaQuiosque.DecidirFechamento(MotivoFechamento.GerenciadorTarefas, true, true), "bypass/autorizado passa");
            Igual(AcaoFechamento.Permitir, LogicaQuiosque.DecidirFechamento(MotivoFechamento.Usuario, true, true), "autorizado passa mesmo como usuário");
            Igual(AcaoFechamento.Permitir, LogicaQuiosque.DecidirFechamento(MotivoFechamento.GerenciadorTarefas, false, false), "liberado + Gerenciador → passa");
            foreach (MotivoFechamento m in new MotivoFechamento[] { MotivoFechamento.GerenciadorTarefas, MotivoFechamento.ChamadaAplicacao,
                MotivoFechamento.Nenhum, MotivoFechamento.DonoFechou, MotivoFechamento.MdiPai, MotivoFechamento.Outro })
                Igual(AcaoFechamento.PermitirERegistrar, LogicaQuiosque.DecidirFechamento(m, true, false), "bloqueado + " + m + " → registra");

            Ok(LogicaQuiosque.DeveRestaurarJanela(true, true, true), "bloqueado e minimizado → restaura");
            Ok(!LogicaQuiosque.DeveRestaurarJanela(false, true, true), "liberado → não restaura");
            Ok(!LogicaQuiosque.DeveRestaurarJanela(true, false, true), "escondida → não restaura");
            Ok(!LogicaQuiosque.DeveRestaurarJanela(true, true, false), "não minimizada → nada");
            Ok(LogicaQuiosque.DeveReafirmarTopo(true, true) && !LogicaQuiosque.DeveReafirmarTopo(false, false), "TopMost só enquanto bloqueado");
            Igual("Quiosque encerrado por TaskManagerClosing sem liberação", LogicaQuiosque.ObservacaoEncerramento("TaskManagerClosing"), "texto da observação");
            Ok(LogicaQuiosque.ObservacaoEncerramento("\u0001" + new string('x', 300)).Length < 120, "motivo sanitizado/recortado");

            // Online: registra 'bypass' em ≤ ~2 s.
            Quiosque q = NovoQuiosque("aprovado", "EQ1", true);
            q.L.Inicializar();
            DateTime ini = DateTime.UtcNow;
            Ok(q.L.RegistrarEncerramentoSemLiberacao("TaskManagerClosing", LogicaQuiosque.PrazoEncerramentoMs), "encerramento registrado online");
            Ok(DateTime.UtcNow - ini < TimeSpan.FromSeconds(2.5), "registro ≤ 2 s");
            List<Dictionary<string, object>> b = Movimentacoes(q.A.F, "bypass");
            Ok(b.Count == 1 && (string)b[0]["observacoes"] == "Quiosque encerrado por TaskManagerClosing sem liberação", "movimentação bypass com o motivo");
            Igual(0, q.L.Fila.Contar(), "enviado saiu da fila");

            // Servidor travado: não segura o encerramento além do prazo; item fica na fila.
            Quiosque lento = NovoQuiosque("aprovado", "EQ1", true);
            lento.L.Inicializar();
            lento.A.F.Interceptar = delegate(Requisicao r) { if (r.Url.EndsWith(":commit")) { Thread.Sleep(5000); return Resposta.FalhaRede("timeout"); } return null; };
            ini = DateTime.UtcNow;
            Ok(!lento.L.RegistrarEncerramentoSemLiberacao("ApplicationExitCall", LogicaQuiosque.PrazoEncerramentoMs), "servidor lento: não confirmou");
            Ok(DateTime.UtcNow - ini < TimeSpan.FromSeconds(2.5), "servidor lento: respeita ~2 s");
            Igual(1, lento.L.Fila.Contar(), "servidor lento: fica na fila");

            // Offline: só enfileira (sem rede, sem espera).
            Quiosque off = NovoQuiosque("aprovado", "EQ1", false);
            off.L.Inicializar();
            ini = DateTime.UtcNow;
            Ok(!off.L.RegistrarEncerramentoSemLiberacao("TaskManagerClosing", LogicaQuiosque.PrazoEncerramentoMs), "offline: não envia");
            Ok(DateTime.UtcNow - ini < TimeSpan.FromSeconds(1), "offline: não espera");
            Ok(off.L.Fila.Contar() == 1 && ((string)off.L.Fila.Listar()[0].Movimentacoes[0].Campos["acao"]) == "bypass", "offline: 'bypass' na fila");
        }

        // ======================= 3 =======================
        /// <summary>Segura a trava em OUTRA thread (como outro processo) até Soltar().</summary>
        private class Segurador
        {
            private readonly ManualResetEvent _pegou = new ManualResetEvent(false), _soltar = new ManualResetEvent(false);
            private readonly Thread _t;
            public bool Pegou;
            public Segurador(string nome)
            {
                _t = new Thread(delegate()
                {
                    using (Trava t = Trava.Adquirir(nome, 0))
                    {
                        Pegou = t.Adquirida;
                        _pegou.Set();
                        _soltar.WaitOne(30000);
                    }
                });
                _t.IsBackground = true;
                _t.Start();
                _pegou.WaitOne(5000);
            }
            public void Soltar() { _soltar.Set(); _t.Join(5000); }
        }

        private static void TesteMutexRetido()
        {
            Ambiente a = NovoAmbiente("aprovado", "EQ1");
            string mutex = NomeMutex();
            FilaOffline f = new FilaOffline(Pasta("fila-retida"), 100, mutex);
            string id = f.Enfileirar(ItemMov("rt1", "login", DateTime.UtcNow));
            Segurador s = new Segurador(mutex);
            Ok(s.Pegou, "outro 'processo' segura a trava");
            ResultadoDrenagem r = f.Drenar(a.Fs, a.Ctx, null, null, false);
            Ok(r.Ocupada && f.Contem(id), "com a trava retida: Ocupada, item mantido");
            r = f.Drenar(a.Fs, a.Ctx, null, null, true);
            Ok(!r.Ocupada && r.Enviados == 1 && !f.Contem(id), "ignorarTrava: drena mesmo assim");
            s.Soltar();

            // Agente: 5 drenagens ocupadas mantêm; a 6ª seguida drena sem a trava; sem duplicata.
            AgenteAmbiente ag = NovoAgente(false);
            Ok(ag.Logica.GarantirIdentidadeERegistro(), "agente registrado");
            Aprovar(ag, "EQ1");
            FilaOffline fa = new FilaOffline(ag.PastaFila, 100, ag.MutexFila);
            string ida = fa.Enfileirar(ItemMov("rt2", "login", ag.Rel.Agora));
            Segurador s2 = new Segurador(ag.MutexFila);
            for (int i = 1; i < LogicaAgente.LimiteOcupadaSeguidas; i++)
            {
                r = ag.Logica.Drenar();
                if (!(r.Ocupada && fa.Contem(ida))) { Ok(false, "drenagem " + i + " deveria ficar ocupada"); break; }
            }
            Igual(LogicaAgente.LimiteOcupadaSeguidas - 1, ag.Logica.OcupadaSeguidas, "5 ocupadas seguidas contadas");
            r = ag.Logica.Drenar();
            Ok(r.Enviados == 1 && !fa.Contem(ida), "6ª ocupada seguida (~30 min): drenou sem a trava");
            Igual(1, ag.F.Caminhos("movimentacoes/").Count, "uma movimentação no servidor");
            // reenvio do mesmo item (outro drenador já tinha mandado): idempotente, sem duplicata
            ItemFila dup = ItemMov("rt2", "login", ag.Rel.Agora);
            dup.Tentativas = 1;
            fa.Enfileirar(dup);
            r = ag.Logica.Drenar();
            Ok(r.Enviados == 1 && fa.Contar() == 0, "item repetido sem trava → sucesso por 403+GET/409");
            Igual(1, ag.F.Caminhos("movimentacoes/").Count, "sem duplicata");
            s2.Soltar();
            ag.Logica.Drenar();
            Igual(0, ag.Logica.OcupadaSeguidas, "trava liberada → contador zera");
        }

        private static void Aprovar(AgenteAmbiente ag, string equip)
        {
            Dictionary<string, object> dv = ag.F.Ler("dispositivos/" + ag.Logica.Uid);
            dv["status_aprovacao"] = "aprovado";
            dv["equipamento_id"] = equip;
            ag.F.Definir("dispositivos/" + ag.Logica.Uid, dv);
            ag.F.Definir("equipamentos/" + equip, D("nome", "PC-X", "status", "Em Uso", "device_uid", ag.Logica.Uid));
        }

        // ======================= 4 =======================
        private static void TesteRustDeskModo()
        {
            string[] sis = { @"C:\Windows\ServiceProfiles\LocalService\AppData\Roaming\RustDesk\config\RustDesk2.toml" };
            string[] usu = { @"C:\Users\joao\AppData\Roaming\RustDesk\config\RustDesk2.toml" };
            ArquivosRemotoFalso arq = new ArquivosRemotoFalso();
            arq.Arquivos[usu[0]] = "id = \"PLANTADO9\"";

            LeituraId l = RustDesk.LerIdConformeModo(arq, EstadoServico.Rodando, sis, usu);
            Ok(l.Id == null && l.ServicoExiste && !l.Portatil, "serviço existe: ID de perfil de usuário é ignorado");
            l = RustDesk.LerIdConformeModo(arq, EstadoServico.Parado, sis, usu);
            Ok(l.Id == null, "serviço parado também ignora perfil de usuário");
            l = RustDesk.LerIdConformeModo(arq, EstadoServico.Desconhecido, sis, usu);
            Ok(l.Id == null, "estado desconhecido: trata como instalado (não lê perfil de usuário)");
            l = RustDesk.LerIdConformeModo(arq, EstadoServico.NaoExiste, sis, usu);
            Ok(l.Id == "PLANTADO9" && l.Portatil && l.Origem == OrigemId.PerfilUsuario, "sem serviço (portátil): lê perfil de usuário e marca");
            arq.Arquivos[sis[0]] = "id = \"SERVICO1\"";
            l = RustDesk.LerIdConformeModo(arq, EstadoServico.Rodando, sis, usu);
            Ok(l.Id == "SERVICO1" && l.Origem == OrigemId.PerfilSistema && !l.Portatil, "serviço: ID do perfil de serviço");
            l = RustDesk.LerIdConformeModo(arq, EstadoServico.NaoExiste, sis, usu);
            Ok(l.Id == "SERVICO1" && !l.Portatil, "portátil com perfil de sistema: sistema tem prioridade");

            List<string> cs = RustDesk.CaminhosSistema();
            bool soSistema = cs.Count > 0;
            foreach (string c in cs) if (c.IndexOf("Users", StringComparison.OrdinalIgnoreCase) >= 0) soSistema = false;
            Ok(soSistema, "CaminhosSistema não contém perfis de usuário");
            bool temLocalService = false;
            foreach (string c in cs) if (c.Replace('/', '\\').IndexOf(@"ServiceProfiles\LocalService", StringComparison.OrdinalIgnoreCase) >= 0) temLocalService = true;
            Ok(temLocalService, "CaminhosSistema inclui o perfil LocalService");

            // Pela lógica do agente
            AgenteAmbiente a = NovoAgente(false);
            a.ArqRemoto.Arquivos[RustUsuario] = "id = \"PLANTADO9\"";
            a.Servicos.Estados["RustDesk"] = EstadoServico.Rodando;
            ConfigAgente cfg = new ConfigAgente();
            Ok(a.Logica.AvaliarDiagnosticoERemoto(cfg).RustDeskId == null, "agente: serviço instalado → ID plantado não é publicado");
            a.ArqRemoto.Arquivos[RustSistema] = "id = \"REAL1234\"";
            Igual("REAL1234", a.Logica.AvaliarDiagnosticoERemoto(cfg).RustDeskId, "agente: ID do perfil de serviço");
            a.ArqRemoto.Arquivos.Remove(RustSistema);
            a.Servicos.Estados.Remove("RustDesk");
            Igual("PLANTADO9", a.Logica.AvaliarDiagnosticoERemoto(cfg).RustDeskId, "agente: portátil usa perfil de usuário");
        }

        // ======================= 5 =======================
        private static void TesteDiagnosticoCaminho()
        {
            List<string> pastas = new List<string>(new string[] { @"C:\Program Files", @"C:\Program Files (x86)\", @"C:\Windows" });
            Ok(Diagnostico.EmPastaProtegida(@"C:\Program Files\Fornecedor\diagprog.exe", pastas), "Program Files → protegido");
            Ok(Diagnostico.EmPastaProtegida(@"c:/program files (x86)/f/DIAGPROG.EXE", pastas), "x86, barras e caixa → protegido");
            Ok(Diagnostico.EmPastaProtegida(@"\\?\C:\Program Files\F\diagprog.exe", pastas), "prefixo \\\\?\\ → protegido");
            Ok(Diagnostico.EmPastaProtegida(@"C:\Windows\System32\diagprog.exe", pastas), "System32 → protegido");
            Ok(!Diagnostico.EmPastaProtegida(@"C:\Users\joao\Downloads\diagprog.exe", pastas), "Downloads → não");
            Ok(!Diagnostico.EmPastaProtegida(@"C:\Program FilesX\diagprog.exe", pastas), "prefixo parecido → não");
            Ok(!Diagnostico.EmPastaProtegida(@"C:\Program Files\..\Users\joao\diagprog.exe", pastas), "'..' → não");
            Ok(!Diagnostico.EmPastaProtegida(@"C:\Windows\Temp\diagprog.exe", pastas), "C:\\Windows\\Temp (gravável) → não");
            Ok(!Diagnostico.EmPastaProtegida(@"C:\Windows\Tasks\diagprog.exe", pastas), "C:\\Windows\\Tasks (gravável) → não");
            Ok(!Diagnostico.EmPastaProtegida(@"\\servidor\share\diagprog.exe", pastas), "UNC → não");
            Ok(!Diagnostico.EmPastaProtegida(@"C:\Program Files\x\a.exe:ads", pastas), "ADS → não");
            Ok(!Diagnostico.EmPastaProtegida(null, pastas) && !Diagnostico.EmPastaProtegida("", pastas), "vazio → não");
            Ok(!Diagnostico.EmPastaProtegida(@"C:\Program Files", pastas), "a própria pasta não é exe dentro dela");

            List<string> alvos = new List<string>(new string[] { "diagprog", "motortool", "outro" });
            List<ProcessoInfo> ps = new List<ProcessoInfo>();
            ps.Add(new ProcessoInfo("diagprog", @"C:\Users\joao\Downloads\diagprog.exe"));   // renomeado pelo usuário
            ps.Add(new ProcessoInfo("MotorTool", null));                                    // caminho desconhecido
            ps.Add(new ProcessoInfo("chrome", @"C:\Program Files\Google\chrome.exe"));
            ResultadoDiagnostico r = Diagnostico.Avaliar(alvos, ps, pastas);
            Ok(!r.Ativo && r.Confirmados.Count == 0, "renomeado/desconhecido não aciona a trava");
            Ok(r.Reportados.Count == 1 && r.Reportados[0] == "motortool (?)", "desconhecido reportado com ' (?)'");
            Ok(r.ForaDePastaProtegida.Contains("diagprog") && !r.Reportados.Contains("diagprog"), "fora de pasta protegida: ignorado (só log)");
            ps.Add(new ProcessoInfo("DiagProg", @"C:\Program Files\Fornecedor\DiagProg.exe"));
            r = Diagnostico.Avaliar(alvos, ps, pastas);
            Ok(r.Ativo && r.Confirmados.Count == 1 && r.Confirmados[0] == "diagprog" && r.Reportados.Contains("diagprog"), "legítimo em Program Files aciona (mesmo com um falso junto)");

            string longo = new string('a', Diagnostico.MaxNomeConfig);
            List<ProcessoInfo> pl = new List<ProcessoInfo>();
            pl.Add(new ProcessoInfo(longo, null));
            r = Diagnostico.Avaliar(new List<string>(new string[] { longo }), pl, pastas);
            Ok(r.Reportados.Count == 1 && r.Reportados[0].Length <= 60 && r.Reportados[0].EndsWith(" (?)"), "nome de 60 + ' (?)' respeita 60 caracteres");
            List<string> muitos = new List<string>();
            List<ProcessoInfo> pm = new List<ProcessoInfo>();
            for (int i = 0; i < 30; i++) { muitos.Add("p" + i); pm.Add(new ProcessoInfo("p" + i, i % 2 == 0 ? null : @"C:\Windows\p" + i + ".exe")); }
            r = Diagnostico.Avaliar(muitos, pm, pastas);
            Ok(r.Reportados.Count <= 10 && r.Confirmados.Count <= 10, "≤ 10 reportados/confirmados");

            // Pela lógica do agente: exe renomeado não para o RustDesk; desconhecido é publicado com " (?)".
            AgenteAmbiente a = NovoAgente(false);
            a.Servicos.Estados["RustDesk"] = EstadoServico.Rodando;
            ConfigAgente cfg = new ConfigAgente();
            cfg.ProcessosDiagnostico = new List<string>(new string[] { "diagprog" });
            a.Procs.ComCaminho.Add(new ProcessoInfo("diagprog", @"C:\Users\joao\AppData\Local\Temp\diagprog.exe"));
            LogicaAgente.EstadoDiagnostico ed = a.Logica.AvaliarDiagnosticoERemoto(cfg);
            Ok(!ed.Ativo && !ed.RemotoBloqueado, "agente: exe renomeado no perfil não bloqueia");
            Igual(EstadoServico.Rodando, a.Servicos.Estado("RustDesk"), "agente: RustDesk continua rodando");
            a.Procs.ComCaminho.Clear();
            a.Procs.ComCaminho.Add(new ProcessoInfo("diagprog", null));
            ed = a.Logica.AvaliarDiagnosticoERemoto(cfg);
            Ok(!ed.Ativo && !ed.RemotoBloqueado && ed.Processos.Contains("diagprog (?)"), "agente: caminho desconhecido → falha segura, reporta (?)");
            Igual(0, a.Servicos.Paradas, "agente: nenhuma parada do serviço");
            EntradaTelemetria et = new EntradaTelemetria();
            et.DiagnosticoProcessos = ed.Processos;
            IList pub = Telemetria.Montar(et)["diagnostico_processos"] as IList;
            Ok(pub != null && pub.Contains("diagprog (?)"), "telemetria publica 'diagprog (?)'");
            a.Procs.Lista.Add("DiagProg.exe"); // em C:\Program Files\Fornecedor
            ed = a.Logica.AvaliarDiagnosticoERemoto(cfg);
            Ok(ed.Ativo && ed.RemotoBloqueado, "agente: legítimo em Program Files bloqueia");
        }

        // ======================= 6 =======================
        private static void TesteCodigoCreate()
        {
            Ambiente a = NovoAmbiente(null, null);
            Dispositivo d = new Dispositivo(a.Fs, a.Id.Uid);
            d.Garantir(D("hostname", "PC-1"));
            Dictionary<string, object> doc = a.F.Ler("dispositivos/" + a.Id.Uid);
            Igual(FirestoreFalso.CodigoEsperado(a.Id.Uid), doc["codigo"], "create com codigo aceito pelas regras");
            Ok(((string)doc["codigo"]).Length == 6 && (string)doc["codigo"] == ((string)doc["codigo"]).ToUpperInvariant(), "6 caracteres maiúsculos");

            // Regras do falso: create sem codigo / com codigo errado → 403; update com codigo → 403.
            Ambiente b = NovoAmbiente(null, null);
            string uid = b.Id.Uid;
            Dictionary<string, object> semCodigo = D("status_aprovacao", "pendente", "ultimo_contato", HoraServidor.Valor);
            Lanca<ErroFirestore>(delegate() { b.Fs.Commit(new object[] { ClienteFirestore.WriteCriar("dispositivos/" + uid, semCodigo) }); }, "create sem codigo → 403");
            Dictionary<string, object> errado = D("status_aprovacao", "pendente", "ultimo_contato", HoraServidor.Valor, "codigo", "ZZZZZZ");
            Lanca<ErroFirestore>(delegate() { b.Fs.Commit(new object[] { ClienteFirestore.WriteCriar("dispositivos/" + uid, errado) }); }, "create com codigo errado → 403");
            Dictionary<string, object> minusc = D("status_aprovacao", "pendente", "ultimo_contato", HoraServidor.Valor, "codigo", uid.Substring(0, 6).ToLowerInvariant());
            if (uid.Substring(0, 6).ToLowerInvariant() != uid.Substring(0, 6).ToUpperInvariant())
                Lanca<ErroFirestore>(delegate() { b.Fs.Commit(new object[] { ClienteFirestore.WriteCriar("dispositivos/" + uid, minusc) }); }, "create com codigo minúsculo → 403");
            else Ok(true, "uid sem letras no prefixo");
            Ok(b.F.Ler("dispositivos/" + uid) == null, "nada criado pelos creates inválidos");
            Dictionary<string, object> upd = D("codigo", "AAAAAA", "ultimo_contato", HoraServidor.Valor);
            a.F.MinSegundosPendente = 0;
            Lanca<ErroFirestore>(delegate() { a.Fs.Commit(new object[] { ClienteFirestore.WriteAtualizar("dispositivos/" + a.Id.Uid, upd, true, false) }); }, "update de codigo → 403");
        }

        // ======================= 7 =======================
        private static void TesteHeartbeatStatus()
        {
            DateTime t0 = new DateTime(2026, 11, 16, 12, 0, 0, DateTimeKind.Utc);
            EstadoDispositivo pend = Dispositivo.Interpretar(DocDisp("pendente", t0));
            Ok(!RegraHeartbeat.PodeEscrever(pend, null, t0.AddHours(5)), "pendente, contato há 5 h → não");
            Ok(RegraHeartbeat.PodeEscrever(pend, null, t0.AddHours(6)), "pendente, contato há 6 h → sim");
            Ok(!RegraHeartbeat.PodeEscrever(pend, t0.AddHours(3), t0.AddHours(7)), "pendente, sucesso local há 4 h → não");
            Ok(!RegraHeartbeat.PodeEscrever(Dispositivo.Interpretar(DocDisp("revogado", t0.AddDays(-30))), null, t0), "revogado → nunca");
            Ok(RegraHeartbeat.PodeEscrever(Dispositivo.Interpretar(DocDisp("aprovado", t0)), null, t0), "aprovado → sim (60 s via intervalo/403)");
            Ok(!RegraHeartbeat.PodeEscrever(null, null, t0), "documento inexistente → não");

            RelogioFalso rl = new RelogioFalso();
            AvisoLimitado av = new AvisoLimitado(TimeSpan.FromHours(1), rl.Ler);
            Ok(av.Avisar("x") && !av.Avisar("x"), "aviso limitado: 1º passa, 2º não");
            rl.Avancar(TimeSpan.FromMinutes(59));
            Ok(!av.Avisar("x"), "59 min depois: não");
            rl.Avancar(TimeSpan.FromMinutes(2));
            Ok(av.Avisar("x") && av.Registrados == 2, "61 min depois: passa");

            // Falso simula as regras.
            Ambiente f = NovoAmbiente(null, null);
            Dispositivo d = new Dispositivo(f.Fs, f.Id.Uid);
            d.Garantir(D("hostname", "PC-1"));
            Lanca<ErroFirestore>(delegate() { d.Atualizar(D("versao_agente", "2.0.0")); }, "falso: pendente < 6 h → 403");
            Dictionary<string, object> dv = f.F.Ler("dispositivos/" + f.Id.Uid);
            dv["status_aprovacao"] = "revogado";
            f.F.Definir("dispositivos/" + f.Id.Uid, dv);
            f.F.MinSegundosPendente = 0;
            Lanca<ErroFirestore>(delegate() { d.Atualizar(D("versao_agente", "2.0.0")); }, "falso: revogado → 403 sempre");

            // Agente pendente: só tenta a cada 6 h; 403 não derruba e loga no máximo 1x/hora.
            AgenteAmbiente a = NovoAgente(false);
            a.Logica.GarantirIdentidadeERegistro();
            string uid = a.Logica.Uid;
            int commits = a.F.Commits.Count;
            for (int i = 0; i < 5; i++) { a.Rel.Avancar(TimeSpan.FromMinutes(10)); a.Logica.Heartbeat(null); }
            Igual(commits, a.F.Commits.Count, "pendente: 50 min de ciclos sem nenhuma escrita");
            a.Rel.Avancar(TimeSpan.FromHours(6));
            Ok(a.Logica.Heartbeat(null), "pendente: após 6 h escreve");
            a.Rel.Avancar(TimeSpan.FromMinutes(10));
            Ok(!a.Logica.Heartbeat(null), "pendente: 10 min depois não tenta de novo");
            Igual(commits + 1, a.F.Commits.Count, "pendente: exatamente 1 escrita");

            // ultimo_contato do documento mais novo (o quiosque escreveu): o agente respeita e não toma 403.
            a.Rel.Avancar(TimeSpan.FromHours(6));
            Dictionary<string, object> dq = a.F.Ler("dispositivos/" + uid);
            dq["ultimo_contato"] = a.Rel.Agora.AddMinutes(-5);
            a.F.Definir("dispositivos/" + uid, dq);
            int negadosAntes = a.F.HeartbeatsNegados;
            Ok(!a.Logica.Heartbeat(null), "contato recente no documento → não tenta");
            Igual(negadosAntes, a.F.HeartbeatsNegados, "nenhum 403 provocado");

            // 403 repetido (aprovado, regra de 60 s forçada no falso): tolerado, aviso ≤ 1 por hora.
            Aprovar(a, "EQ1");
            a.F.MinSegundosEntreHeartbeat = 100000;
            int avisos = a.Logica.Avisos403Registrados;
            for (int i = 0; i < 6; i++) { a.Rel.Avancar(TimeSpan.FromMinutes(5)); Ok(!a.Logica.Heartbeat(null), "403 tolerado " + i); }
            Igual(avisos + 1, a.Logica.Avisos403Registrados, "6 heartbeats negados em 30 min → 1 aviso");
            a.Rel.Avancar(TimeSpan.FromMinutes(61));
            a.Logica.Heartbeat(null);
            Igual(avisos + 2, a.Logica.Avisos403Registrados, "depois de 1 h → novo aviso");
            a.F.MinSegundosEntreHeartbeat = 60;
            try { a.Logica.Ciclo(true); Ok(true, "ciclo com 403 não lança"); }
            catch (Exception ex) { Ok(false, "ciclo lançou " + ex.GetType().Name); }
            Ok(a.F.Ler("dispositivos/" + uid) != null, "dispositivo intacto");

            // Revogado: agente não escreve nada no dispositivo; 403 nunca gera rejeitado na fila.
            Dictionary<string, object> drv = a.F.Ler("dispositivos/" + uid);
            drv["status_aprovacao"] = "revogado";
            a.F.Definir("dispositivos/" + uid, drv);
            commits = a.F.Commits.Count;
            negadosAntes = a.F.HeartbeatsNegados;
            for (int i = 0; i < 3; i++) { a.Rel.Avancar(TimeSpan.FromHours(7)); Ok(!a.Logica.Heartbeat(null), "revogado: heartbeat não enviado " + i); }
            Igual(commits, a.F.Commits.Count, "revogado: nenhuma escrita tentada");
            Igual(negadosAntes, a.F.HeartbeatsNegados, "revogado: nenhum 403 provocado");
            Igual("revogado", a.Logica.StatusAprovacao, "status revogado conhecido");

            // Quiosque revogado / pendente recente: não atualiza versao_quiosque.
            Quiosque qr = NovoQuiosque("revogado", null, true);
            int cq = qr.A.F.Commits.Count;
            qr.L.Inicializar();
            Igual(cq, qr.A.F.Commits.Count, "quiosque revogado: nenhuma escrita no dispositivo");
            Quiosque qp = NovoQuiosque("pendente", null, true);
            Dictionary<string, object> dp = qp.A.F.Ler("dispositivos/" + qp.A.Id.Uid);
            dp["ultimo_contato"] = qp.Rel.Agora.AddHours(-1);
            qp.A.F.Definir("dispositivos/" + qp.A.Id.Uid, dp);
            cq = qp.A.F.Commits.Count;
            qp.L.Inicializar();
            Igual(cq, qp.A.F.Commits.Count, "quiosque pendente com contato há 1 h: não escreve");
            Quiosque qp2 = NovoQuiosque("pendente", null, true);
            Dictionary<string, object> dp2 = qp2.A.F.Ler("dispositivos/" + qp2.A.Id.Uid);
            dp2["ultimo_contato"] = qp2.Rel.Agora.AddHours(-7);
            qp2.A.F.Definir("dispositivos/" + qp2.A.Id.Uid, dp2);
            qp2.L.Inicializar();
            Igual("2.0.0", qp2.A.F.Ler("dispositivos/" + qp2.A.Id.Uid)["versao_quiosque"], "quiosque pendente com contato há 7 h: atualiza versao_quiosque");
        }

        private static Documento DocDisp(string status, DateTime ultimoContato)
        {
            Documento d = new Documento();
            d.Campos["status_aprovacao"] = status;
            d.Campos["ultimo_contato"] = ultimoContato;
            if (status == "aprovado") d.Campos["equipamento_id"] = "EQ1";
            return d;
        }
    }
}
