// Runner próprio (sem framework). Saída: uma linha por verificação que falha + resumo.
// Exit code 0 = tudo passou; 1 = alguma falha.
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using AcessoTI.Comum;
using AcessoTI.Quiosque;

namespace AcessoTI.Testes
{
    public static partial class Programa
    {
        private static int _total, _falhas;
        private static string _teste;
        private static string _tmp;

        public static int Main(string[] args)
        {
            Tls.Configurar();
            try { Console.OutputEncoding = new UTF8Encoding(false); } catch { }
            _tmp = Path.Combine(Path.GetTempPath(), "acessoti-testes-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_tmp);
            Config.PastaBase = _tmp;
            Log.Iniciar(Path.Combine(_tmp, "testes.log"), false);

            Executar("Firestore: codificação/decodificação", TesteValoresFirestore);
            Executar("Firestore: erros tipados e writes", TesteErrosEWrites);
            Executar("Firestore: cliente Get/Patch/Create/401", TesteClienteFirestore);
            Executar("Versao", TesteVersao);
            Executar("Mac", TesteMac);
            Executar("Assinatura", TesteAssinatura);
            Executar("Log: sanitização e rotação", TesteLog);
            Executar("Fila: gravação atômica e limite", TesteFilaBasico);
            Executar("Fila: regras de erro", TesteFilaErros);
            Executar("Fila: montagem no envio e uso do equipamento", TesteFilaMarcadoresEstado);
            Executar("Fila: concorrência (2 threads)", TesteFilaConcorrencia);
            Executar("Identidade", TesteIdentidade);
            Executar("Dispositivo", TesteDispositivo);
            Executar("Quiosque: online", TesteLogicaOnline);
            Executar("Quiosque: monitor", TesteLogicaMonitor);
            Executar("Quiosque: offline e drenagem", TesteLogicaOffline);
            Executar("Quiosque: pendente", TesteLogicaPendente);
            Executar("Quiosque: bypass", TesteLogicaBypass);
            Executar("Quiosque: falhas no login", TesteLogicaFalhas);
            Executar("Quiosque: contador de cliques", TesteContador);
            Executar("Localização: regra 200 m / 60 min", TesteLocalizacao);
            Executar("Quiosque: localização", TesteLogicaLocalizacao);

            Executar("Relógio: offset do header Date", TesteRelogio);
            Executar("Agente: diagnóstico (lista não confiável)", TesteDiagnostico);
            Executar("Agente: RustDesk parse de ID", TesteRustDeskId);
            Executar("Agente: RustDesk bloqueio/religa", TesteRustDeskBloqueio);
            Executar("Agente: atualizador", TesteAtualizador);
            Executar("Agente: lógica (identidade/registro/heartbeat)", TesteLogicaAgente);
            Executar("Ferramentas: assinar atualização", TesteFerramentas);
            Executar("Auditoria: REQUEST_TIME, código, origem", TesteAuditoria);
            Executar("Fila: recusa junction/link (agente roda como SYSTEM)", TesteFilaJunction);
            ExecutarAuditoria();

            try { Directory.Delete(_tmp, true); } catch { }
            Console.WriteLine();
            Console.WriteLine(_falhas == 0
                ? "OK: " + _total + " verificações, 0 falhas"
                : "FALHOU: " + _falhas + " de " + _total + " verificações");
            return _falhas == 0 ? 0 : 1;
        }

        // ---------------- infraestrutura ----------------

        private static void Executar(string nome, Action teste)
        {
            _teste = nome;
            int antes = _falhas, totalAntes = _total;
            try { teste(); }
            catch (Exception ex)
            {
                _total++; _falhas++;
                Console.WriteLine("  [FALHA] " + nome + ": exceção " + ex.GetType().Name + ": " + ex.Message);
                Console.WriteLine(ex.StackTrace);
            }
            Console.WriteLine((_falhas == antes ? "[ ok ] " : "[FAIL] ") + nome + " (" + (_total - totalAntes) + ")");
        }

        private static void Ok(bool cond, string desc)
        {
            _total++;
            if (!cond) { _falhas++; Console.WriteLine("  [FALHA] " + _teste + ": " + desc); }
        }

        private static void Igual(object esperado, object obtido, string desc)
        {
            bool ok = esperado == null ? obtido == null : esperado.Equals(obtido);
            _total++;
            if (!ok)
            {
                _falhas++;
                Console.WriteLine("  [FALHA] " + _teste + ": " + desc + " — esperado <" + (esperado ?? "null") + "> obtido <" + (obtido ?? "null") + ">");
            }
        }

        private static void Lanca<T>(Action a, string desc) where T : Exception
        {
            try { a(); Ok(false, desc + " (não lançou)"); }
            catch (T) { Ok(true, desc); }
            catch (Exception ex) { Ok(false, desc + " (lançou " + ex.GetType().Name + ")"); }
        }

        private static string Pasta(string nome)
        {
            string p = Path.Combine(_tmp, nome + "-" + Guid.NewGuid().ToString("N").Substring(0, 8));
            Directory.CreateDirectory(p);
            return p;
        }

        private static Dictionary<string, object> D(params object[] kv)
        {
            Dictionary<string, object> d = new Dictionary<string, object>();
            for (int i = 0; i < kv.Length; i += 2) d[(string)kv[i]] = kv[i + 1];
            return d;
        }

        private static string NomeMutex() { return @"Global\AcessoTI_Fila_Teste_" + Guid.NewGuid().ToString("N"); }

        /// <summary>Lista de writes de um commit registrado (IList de Dictionary).</summary>
        private static Dictionary<string, object> WriteDe(IList writes, string prefixoCaminho, string acao)
        {
            foreach (object o in writes)
            {
                Dictionary<string, object> w = Json.Obj(o);
                Dictionary<string, object> up = Json.Obj(w, "update");
                string nome = Json.Str(up, "name") ?? "";
                if (nome.IndexOf("/documents/" + prefixoCaminho, StringComparison.Ordinal) < 0) continue;
                if (acao == null) return w;
                if (Json.Str(Json.Obj(Json.Obj(up, "fields"), "acao"), "stringValue") == acao) return w;
            }
            return null;
        }

        private static List<string> Mascara(Dictionary<string, object> w)
        {
            List<string> r = new List<string>();
            IList l = Json.Lista(Json.Obj(w, "updateMask"), "fieldPaths");
            if (l != null) foreach (object o in l) r.Add((string)o);
            return r;
        }

        private static string CampoStr(Dictionary<string, object> w, string campo)
        {
            return Json.Str(Json.Obj(Json.Obj(Json.Obj(w, "update"), "fields"), campo), "stringValue");
        }

        private static List<Dictionary<string, object>> Movimentacoes(FirestoreFalso f, string acao)
        {
            List<Dictionary<string, object>> r = new List<Dictionary<string, object>>();
            foreach (string c in f.Caminhos("movimentacoes/"))
            {
                Dictionary<string, object> m = f.Ler(c);
                if (acao == null || (m["acao"] as string) == acao) r.Add(m);
            }
            return r;
        }

        // ---------------- Firestore ----------------

        private static void TesteValoresFirestore()
        {
            DateTime ts = new DateTime(2026, 1, 2, 3, 4, 5, 123, DateTimeKind.Utc);
            Dictionary<string, object> campos = D(
                "s", "olá \"aspas\" <b>",
                "i", 42,
                "l", 12345678901L,
                "d", 1.5,
                "b", true,
                "t", ts,
                "n", null,
                "m", D("x", "y", "z", 7),
                "a", new object[] { "um", 2, false });
            Dictionary<string, object> enc = ValorFirestore.CodificarCampos(campos);
            Igual("olá \"aspas\" <b>", Json.Str(Json.Obj(enc, "s"), "stringValue"), "stringValue");
            Igual("42", Json.Str(Json.Obj(enc, "i"), "integerValue"), "integerValue é string");
            Igual("12345678901", Json.Str(Json.Obj(enc, "l"), "integerValue"), "long");
            Igual("2026-01-02T03:04:05.123Z", Json.Str(Json.Obj(enc, "t"), "timestampValue"), "timestampValue");
            Ok(Json.Obj(enc, "n").ContainsKey("nullValue"), "nullValue");
            Ok(Json.Obj(Json.Obj(enc, "m"), "mapValue") != null, "mapValue");
            Ok(Json.Obj(Json.Obj(enc, "a"), "arrayValue") != null, "arrayValue");

            // ida e volta pelo JSON (como no servidor)
            Dictionary<string, object> volta = ValorFirestore.DecodificarCampos(Json.DesserializarObjeto(Json.Serializar(enc)));
            Igual("olá \"aspas\" <b>", volta["s"], "string volta");
            Igual(42L, volta["i"], "integer volta como long");
            Igual(12345678901L, volta["l"], "long volta");
            Igual(1.5, volta["d"], "double volta");
            Igual(true, volta["b"], "bool volta");
            Igual(ts, volta["t"], "timestamp volta");
            Ok(volta.ContainsKey("n") && volta["n"] == null, "null volta");
            Dictionary<string, object> m = volta["m"] as Dictionary<string, object>;
            Ok(m != null && (string)m["x"] == "y" && (long)m["z"] == 7, "map volta");
            IList<object> a = volta["a"] as IList<object>;
            Ok(a != null && a.Count == 3 && (string)a[0] == "um" && (long)a[1] == 2 && (bool)a[2] == false, "array volta");

            // valores do servidor com tipos inesperados
            Igual(3.0, ValorFirestore.Decodificar(Json.Desserializar("{\"doubleValue\":3}")), "doubleValue inteiro no JSON");
            Igual(new DateTime(2026, 5, 6, 7, 8, 9, DateTimeKind.Utc).AddTicks(1234560),
                ValorFirestore.Decodificar(Json.Desserializar("{\"timestampValue\":\"2026-05-06T07:08:09.123456Z\"}")), "timestamp com micros");
            Lanca<FormatException>(delegate() { ValorFirestore.Decodificar(Json.Desserializar("{\"stringValue\":5}")); }, "stringValue numérico rejeitado");
            Lanca<FormatException>(delegate() { ValorFirestore.Decodificar(Json.Desserializar("{\"integerValue\":\"abc\"}")); }, "integerValue não numérico");
            Lanca<FormatException>(delegate() { ValorFirestore.Decodificar(Json.Desserializar("{\"xValue\":1}")); }, "tipo desconhecido");
            Lanca<FormatException>(delegate() { ValorFirestore.Decodificar("texto"); }, "valor não-objeto");
            Dictionary<string, object> mist = ValorFirestore.DecodificarCampos(Json.DesserializarObjeto(
                "{\"ok\":{\"stringValue\":\"a\"},\"ruim\":{\"booleanValue\":\"sim\"}}"));
            Ok(mist.ContainsKey("ok") && !mist.ContainsKey("ruim"), "campo inválido é descartado sem derrubar o doc");
            Lanca<ArgumentException>(delegate() { ValorFirestore.Codificar(double.NaN); }, "NaN não é codificado");
        }

        private static void TesteErrosEWrites()
        {
            Igual(TipoErro.Rede, ClienteFirestore.Erro(Resposta.FalhaRede("x")).Tipo, "0 → Rede");
            Igual(TipoErro.NaoAutorizado, ClienteFirestore.Erro(FirestoreFalso.ErroJson(401, "UNAUTHENTICATED", "x")).Tipo, "401");
            Igual(TipoErro.Negado, ClienteFirestore.Erro(FirestoreFalso.ErroJson(403, "PERMISSION_DENIED", "x")).Tipo, "403");
            Igual(TipoErro.Invalido, ClienteFirestore.Erro(FirestoreFalso.ErroJson(400, "INVALID_ARGUMENT", "x")).Tipo, "400");
            Igual(TipoErro.NaoEncontrado, ClienteFirestore.Erro(FirestoreFalso.ErroJson(404, "NOT_FOUND", "x")).Tipo, "404");
            Igual(TipoErro.JaExiste, ClienteFirestore.Erro(FirestoreFalso.ErroJson(409, "ALREADY_EXISTS", "x")).Tipo, "409 ALREADY_EXISTS");
            Igual(TipoErro.Servidor, ClienteFirestore.Erro(FirestoreFalso.ErroJson(409, "ABORTED", "x")).Tipo, "409 ABORTED é transitório");
            Igual(TipoErro.Servidor, ClienteFirestore.Erro(new Resposta(503, "<html>")).Tipo, "5xx sem JSON");
            Igual(TipoErro.Servidor, ClienteFirestore.Erro(FirestoreFalso.ErroJson(429, "RESOURCE_EXHAUSTED", "x")).Tipo, "429 cota");
            Igual("ALREADY_EXISTS", ClienteFirestore.Erro(new Resposta(409,
                "[{\"error\":{\"code\":409,\"status\":\"ALREADY_EXISTS\"}}]")).StatusApi, "erro em lista");

            Dictionary<string, object> c = ClienteFirestore.WriteCriar("movimentacoes/abc",
                D("acao", "login", "registrado_em", HoraServidor.Valor));
            Igual(false, Json.Bool(Json.Obj(c, "currentDocument"), "exists"), "create: exists=false");
            Ok(!Json.Obj(Json.Obj(c, "update"), "fields").ContainsKey("registrado_em"), "HoraServidor fora de fields");
            IList tr = Json.Lista(c, "updateTransforms");
            Ok(tr != null && tr.Count == 1 && Json.Str(Json.Obj(tr[0]), "setToServerValue") == "REQUEST_TIME", "transform REQUEST_TIME");
            Dictionary<string, object> u = ClienteFirestore.WriteAtualizar("equipamentos/x",
                D("status", "Em Uso", "data_atualizacao", HoraServidor.Valor), true, false);
            List<string> mk = Mascara(u);
            Ok(mk.Count == 1 && mk[0] == "status", "máscara sem o campo de transform");
            Igual(true, Json.Bool(Json.Obj(u, "currentDocument"), "exists"), "update: exists=true");

            Ok(ClienteFirestore.CaminhoValido("equipamentos/abc123"), "caminho válido");
            Ok(!ClienteFirestore.CaminhoValido("equipamentos/../usuarios/x"), "caminho com .. rejeitado");
            Ok(!ClienteFirestore.CaminhoValido("equipamentos/a b"), "caminho com espaço rejeitado");
            Ok(!ClienteFirestore.CaminhoValido("equipamentos"), "caminho de coleção rejeitado");
        }

        private static void TesteClienteFirestore()
        {
            FirestoreFalso f = new FirestoreFalso();
            f.Regras = false;
            string arq = Path.Combine(Pasta("cli"), "id.dat");
            GerenciadorIdentidade id = new GerenciadorIdentidade(f, new ProtetorFalso(), arq, null);
            Ok(id.Garantir(true), "identidade criada");
            ClienteFirestore fs = new ClienteFirestore(f, id, Config.ProjectId, 1000);
            Ok(fs.Get("equipamentos/nao_existe") == null, "Get 404 → null");
            f.Definir("equipamentos/E1", D("status", "Em Uso", "nome", "PC-1"));
            Documento d = fs.Get("equipamentos/E1");
            Igual("E1", d.Id, "Id do documento");
            Igual("Em Uso", d.Texto("status"), "Texto");
            Ok(d.Numero("status") == null, "tipo errado → null");
            fs.Patch("equipamentos/E1", D("status", "Em Estoque"), new List<string> { "status" }, true);
            Igual("Em Estoque", f.Ler("equipamentos/E1")["status"], "Patch com máscara");
            Igual("PC-1", f.Ler("equipamentos/E1")["nome"], "Patch não apaga campo fora da máscara");
            fs.CriarDocumento("dispositivos", id.Uid, D("hostname", "X"));
            try { fs.CriarDocumento("dispositivos", id.Uid, D("hostname", "X")); Ok(false, "create duplicado deveria falhar"); }
            catch (ErroFirestore e) { Igual(TipoErro.JaExiste, e.Tipo, "create duplicado → JaExiste"); }
            // 401 → descarta token, renova e repete uma vez
            f.InvalidarTokens();
            int antes = f.Refreshes;
            Ok(fs.Get("equipamentos/E1") != null, "401 → refresh → sucesso");
            Igual(antes + 1, f.Refreshes, "um refresh após 401");
            f.SemRede = true;
            try { fs.Get("equipamentos/E1"); Ok(false, "sem rede deveria lançar"); }
            catch (ErroFirestore e) { Igual(TipoErro.Rede, e.Tipo, "sem rede → Rede"); }
            Lanca<ArgumentException>(delegate() { fs.NomeCompleto("equipamentos/x/../y"); }, "NomeCompleto valida caminho");
        }

        // ---------------- utilitários ----------------

        private static void TesteVersao()
        {
            Ok(Versao.Maior("1.0.10", "1.0.9"), "1.0.10 > 1.0.9");
            Ok(!Versao.Maior("1.0.9", "1.0.10"), "1.0.9 !> 1.0.10");
            Ok(Versao.Comparar("1.0", "1.0.0") == 0, "1.0 == 1.0.0");
            Ok(Versao.Maior("2.0.0", "1.99.99"), "2.0.0 > 1.99.99");
            Ok(Versao.Maior("v2.1", "2.0.5"), "prefixo v");
            Ok(!Versao.Maior(null, "1.0"), "null nunca é maior");
            Ok(!Versao.Maior("1.0.1", "1.0.1"), "igual não é maior");
            Ok(Versao.Maior("1.0.1", ""), "qualquer > vazio");
            Ok(Versao.Comparar("1.0.x", "1.0.0") == 0, "parte não numérica vale 0");
        }

        private static void TesteMac()
        {
            List<InfoInterface> l = new List<InfoInterface>();
            l.Add(new InfoInterface("VMware Network Adapter VMnet8", "VMware Virtual Ethernet Adapter", System.Net.NetworkInformation.NetworkInterfaceType.Ethernet, true, true, "00:50:56:C0:00:08"));
            l.Add(new InfoInterface("vEthernet (Default Switch)", "Hyper-V Virtual Ethernet Adapter", System.Net.NetworkInformation.NetworkInterfaceType.Ethernet, true, true, "00:15:5D:01:02:03"));
            l.Add(new InfoInterface("Conexão de Rede Bluetooth", "Bluetooth Device (Personal Area Network)", System.Net.NetworkInformation.NetworkInterfaceType.Ethernet, true, false, "11:22:33:44:55:66"));
            l.Add(new InfoInterface("Loopback", "Software Loopback Interface 1", System.Net.NetworkInformation.NetworkInterfaceType.Loopback, true, false, "00:00:00:00:00:00"));
            l.Add(new InfoInterface("Ethernet 2", "TAP-Windows Adapter V9", System.Net.NetworkInformation.NetworkInterfaceType.Ethernet, true, true, "00:FF:AA:BB:CC:DD"));
            l.Add(new InfoInterface("VirtualBox Host-Only", "VirtualBox Host-Only Ethernet Adapter", System.Net.NetworkInformation.NetworkInterfaceType.Ethernet, true, true, "0A:00:27:00:00:05"));
            l.Add(new InfoInterface("Ethernet", "Realtek PCIe GbE Family Controller", System.Net.NetworkInformation.NetworkInterfaceType.Ethernet, false, false, "B4:2E:99:AA:BB:01"));
            l.Add(new InfoInterface("Wi-Fi", "Intel(R) Wi-Fi 6 AX201 160MHz", System.Net.NetworkInformation.NetworkInterfaceType.Wireless80211, true, true, "F8:E4:E3:11:22:33"));
            Igual("F8:E4:E3:11:22:33", Mac.Escolher(l), "Wi-Fi Up+gateway vence cabo desligado e virtuais");

            l[7].TemGateway = false;
            l[6].Ativa = true; l[6].TemGateway = true;
            Igual("B4:2E:99:AA:BB:01", Mac.Escolher(l), "cabo Up+gateway vence Wi-Fi sem gateway");

            List<InfoInterface> s = new List<InfoInterface>();
            s.Add(new InfoInterface("Wi-Fi", "Intel Wireless", System.Net.NetworkInformation.NetworkInterfaceType.Wireless80211, true, true, "02:11:22:33:44:55")); // administrado localmente (aleatório)
            s.Add(new InfoInterface("Wi-Fi 2", "Intel Wireless", System.Net.NetworkInformation.NetworkInterfaceType.Wireless80211, true, true, "F8:E4:E3:11:22:34"));
            Igual("F8:E4:E3:11:22:34", Mac.Escolher(s), "MAC de fabricante vence MAC aleatório");

            List<InfoInterface> v = new List<InfoInterface>();
            v.Add(new InfoInterface("Loopback", "Loopback", System.Net.NetworkInformation.NetworkInterfaceType.Loopback, true, false, "00:00:00:00:00:00"));
            Igual(Mac.Desconhecido, Mac.Escolher(v), "só virtual → MAC-DESCONHECIDO");
            Igual(Mac.Desconhecido, Mac.Escolher(null), "lista nula");
            Igual("AA:BB:CC:DD:EE:FF".Replace("FF", "FE"), Mac.Normalizar("aa-bb-cc-dd-ee-fe"), "normaliza hífen/minúsculas");
            Ok(!Mac.Valido("00:00:00:00:00:00") && !Mac.Valido("FF:FF:FF:FF:FF:FF") && !Mac.Valido("xx"), "inválidos");
            Ok(!Mac.Valido("01:00:5E:00:00:01"), "multicast inválido");
        }

        private static void TesteAssinatura()
        {
            string priv, pub;
            Assinatura.GerarChaves(2048, out priv, out pub);
            byte[] dados = Encoding.UTF8.GetBytes("MZ conteúdo do executável de teste " + new string('x', 5000));
            byte[] sig = Assinatura.Assinar(dados, priv);
            Ok(Assinatura.Verificar(dados, sig, pub), "assinatura válida");
            Ok(Assinatura.VerificarBase64(dados, Convert.ToBase64String(sig), pub), "assinatura base64 válida");
            byte[] adult = (byte[])dados.Clone();
            adult[100] ^= 0x01;
            Ok(!Assinatura.Verificar(adult, sig, pub), "dados adulterados (1 byte) → falha");
            byte[] sigAdult = (byte[])sig.Clone();
            sigAdult[10] ^= 0x80;
            Ok(!Assinatura.Verificar(dados, sigAdult, pub), "assinatura adulterada → falha");
            string priv2, pub2;
            Assinatura.GerarChaves(2048, out priv2, out pub2);
            Ok(!Assinatura.Verificar(dados, sig, pub2), "outra chave → falha");
            Ok(!Assinatura.VerificarBase64(dados, "@@não-base64@@", pub), "base64 inválido → falha");
            Ok(!Assinatura.Verificar(dados, sig, "<lixo/>"), "chave inválida → falha");
            string pq, pubq;
            Assinatura.GerarChaves(1024, out pq, out pubq);
            Ok(!Assinatura.Verificar(dados, Assinatura.Assinar(dados, pq), pubq), "chave < 2048 bits recusada");
            Igual("ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad", Assinatura.Sha256Hex(Encoding.ASCII.GetBytes("abc")), "SHA-256 de 'abc'");
            Ok(Assinatura.HexIgual("ABcd", "abCD") && !Assinatura.HexIgual("ab", "abc") && !Assinatura.HexIgual(null, "a"), "HexIgual");
            string arq = Path.Combine(Pasta("sha"), "a.bin");
            File.WriteAllBytes(arq, Encoding.ASCII.GetBytes("abc"));
            Igual("ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad", Assinatura.Sha256HexArquivo(arq), "SHA-256 de arquivo");
        }

        private static void TesteLog()
        {
            string s = Log.Sanitizar("Authorization: Bearer abc.def-ghi refresh_token=SEGREDO123&x=1 {\"idToken\":\"eyJhbGciOiJSUzI1NiJ9.eyJzdWIiOiIxMjMifQ.sig\"} key=AIzaSyBgscAf7JfiiEwLNC2QC5HMLiWo_lKvMvI");
            Ok(!s.Contains("abc.def"), "Bearer oculto");
            Ok(!s.Contains("SEGREDO123"), "refresh_token oculto");
            Ok(!s.Contains("eyJhbGci"), "JWT oculto");
            Ok(!s.Contains("AIzaSy"), "api key oculta");
            Ok(Log.Sanitizar("monkey=banana").Contains("banana"), "não oculta palavras que só contêm 'key'");

            string dir = Pasta("log");
            string arq = Path.Combine(dir, "r.log");
            Log.Iniciar(arq, false);
            string linha = new string('a', 2000);
            for (int i = 0; i < 2200; i++) Log.Info(linha); // ~4,4 MB
            Log.Iniciar(Path.Combine(_tmp, "testes.log"), false);
            Ok(File.Exists(arq + ".1") && File.Exists(arq + ".3") && !File.Exists(arq + ".4"), "rotação em 3 arquivos antigos");
            Ok(new FileInfo(arq).Length <= Log.TamanhoMaximo + 4096, "arquivo atual ≤ 1 MB");
        }

        // ---------------- fila ----------------

        private static ItemFila ItemMov(string idMov, string acao, DateTime quando)
        {
            ItemFila i = new ItemFila();
            i.CriadoEmUtc = quando;
            i.Movimentacoes.Add(new MovimentacaoFila(idMov, D("acao", acao, "timestamp", quando, "usuario_nome", "Teste")));
            return i;
        }

        private class Ambiente
        {
            public FirestoreFalso F;
            public GerenciadorIdentidade Id;
            public ClienteFirestore Fs;
            public string ArqIdentidade;
            public ContextoEnvio Ctx;
            public int LeiturasDispositivo;
            public void Status(string st, string equip)
            {
                Dictionary<string, object> d = D("status_aprovacao", st, "hostname", "PC-TESTE");
                if (equip != null) d["equipamento_id"] = equip;
                F.Definir("dispositivos/" + Id.Uid, d);
            }
        }

        private static Ambiente NovoAmbiente(string statusDisp, string equip)
        {
            Ambiente a = new Ambiente();
            a.F = new FirestoreFalso();
            a.ArqIdentidade = Path.Combine(Pasta("amb"), "identidade.dat");
            a.Id = new GerenciadorIdentidade(a.F, new ProtetorFalso(), a.ArqIdentidade, null);
            a.Id.Garantir(true);
            a.Fs = new ClienteFirestore(a.F, a.Id, Config.ProjectId, 1000);
            if (statusDisp != null)
            {
                Dictionary<string, object> d = D("status_aprovacao", statusDisp, "hostname", "PC-TESTE");
                if (equip != null) d["equipamento_id"] = equip;
                a.F.Definir("dispositivos/" + a.Id.Uid, d);
            }
            a.F.Definir("equipamentos/EQ1", D("status", "Em Uso", "usuario_atual", "Maria", "setor_atual", "RH", "nome", "PC-RH-01",
                "device_uid", a.Id.Uid));
            Ambiente amb = a;
            a.Ctx = new ContextoEnvio();
            a.Ctx.Uid = delegate() { return amb.Id.Uid; };
            a.Ctx.LerDispositivo = delegate() { amb.LeiturasDispositivo++; return new Dispositivo(amb.Fs, amb.Id.Uid).Ler(); };
            return a;
        }

        private static void TesteFilaJunction()
        {
            if (Environment.OSVersion.Platform != PlatformID.Unix) { Ok(true, "teste de link só no Linux (ln -s)"); return; }
            string real = Pasta("alvo-real");
            string link = Path.Combine(_tmp, "fila-link");
            System.Diagnostics.Process.Start("ln", "-sfn \"" + real + "\" \"" + link + "\"").WaitForExit();
            Ok(!Arquivos.PastaSegura(link), "pasta link detectada como insegura");
            Ok(Arquivos.PastaSegura(real), "pasta comum é segura");
            FilaOffline f = new FilaOffline(link, 5, NomeMutex());
            bool recusou = false;
            try { f.Enfileirar(ItemMov("mj", "login", DateTime.UtcNow)); } catch (IOException) { recusou = true; }
            Ok(recusou, "enfileirar em pasta link é recusado");
            Igual(0, Directory.GetFiles(real, "*.json").Length, "nada gravado no destino do link");
            // arquivo .json que é link dentro de pasta comum é ignorado
            string p = Pasta("fila-arqlink");
            File.WriteAllText(Path.Combine(real, "alvo.txt"), "x");
            System.Diagnostics.Process.Start("ln", "-sf \"" + Path.Combine(real, "alvo.txt") + "\" \"" + Path.Combine(p, "0_m_x.json") + "\"").WaitForExit();
            FilaOffline f2 = new FilaOffline(p, 5, NomeMutex());
            Igual(0, f2.Contar(), "arquivo-link na fila é ignorado");
        }

        private static void TesteFilaBasico()
        {
            string p = Pasta("fila");
            FilaOffline fila = new FilaOffline(p, 5, NomeMutex());
            DateTime t0 = new DateTime(2026, 1, 1, 8, 0, 0, DateTimeKind.Utc);
            string id = fila.Enfileirar(ItemMov("m1", "login", t0));
            Ok(File.Exists(Path.Combine(p, id + ".json")), "um arquivo <id>.json por item");
            Igual(0, Directory.GetFiles(p, "*.tmp-*").Length, "sem temporários após gravar");
            ItemFila lido = ItemFila.DeJson(File.ReadAllText(Path.Combine(p, id + ".json")));
            Ok(lido != null && lido.Id == id && lido.CriadoEmUtc == t0 && lido.Movimentacoes.Count == 1 &&
               lido.Movimentacoes[0].Id == "m1" && (DateTime)lido.Movimentacoes[0].Campos["timestamp"] == t0, "item relido igual (dados, não payload)");
            Ok(!File.ReadAllText(Path.Combine(p, id + ".json")).Contains("equipamento_id"), "fila não guarda equipamento_id");
            Ok(ItemFila.DeJson("{lixo") == null && ItemFila.DeJson("{\"id\":\"x\",\"tipo\":\"outro\"}") == null, "JSON inválido → null");

            // limite 5: 3 localizações + 4 commits → descarta localizações antigas primeiro
            string p2 = Pasta("fila-limite");
            FilaOffline f2 = new FilaOffline(p2, 5, NomeMutex());
            List<string> locs = new List<string>(), coms = new List<string>();
            for (int i = 0; i < 3; i++)
                locs.Add(f2.Enfileirar(LocalizacaoFirestore.MontarItem(new Posicao(-19.7, -45.2, 10, t0.AddMinutes(i)))));
            for (int i = 0; i < 4; i++) coms.Add(f2.Enfileirar(ItemMov("c" + i, "login", t0.AddMinutes(10 + i))));
            Igual(5, f2.Contar(), "limite respeitado");
            bool todosCommits = true;
            foreach (string c in coms) if (!f2.Contem(c)) todosCommits = false;
            Ok(todosCommits, "commits preservados");
            Ok(!f2.Contem(locs[0]) && !f2.Contem(locs[1]) && f2.Contem(locs[2]), "localizações mais antigas descartadas primeiro");
            for (int i = 0; i < 3; i++) f2.Enfileirar(ItemMov("d" + i, "login", t0.AddMinutes(20 + i)));
            Igual(5, f2.Contar(), "sem localizações, descarta os mais antigos");
            Ok(!f2.Contem(coms[0]), "commit mais antigo descartado");

            // arquivo corrompido vai para rejeitados
            Ambiente a = NovoAmbiente("aprovado", "EQ1");
            string p3 = Pasta("fila-corr");
            FilaOffline f3 = new FilaOffline(p3, 100, NomeMutex());
            File.WriteAllText(Path.Combine(p3, "0000000000000000001_m_x.json"), "{ corrompido");
            ResultadoDrenagem r = f3.Drenar(a.Fs, a.Ctx, null);
            Igual(1, r.Rejeitados, "corrompido → rejeitados");
            Ok(File.Exists(Path.Combine(f3.PastaRejeitados, "0000000000000000001_m_x.json")), "arquivo movido para rejeitados");
        }

        private static void TesteFilaErros()
        {
            DateTime t0 = DateTime.UtcNow;
            ResultadoDrenagem r;
            // 409 ALREADY_EXISTS = sucesso
            Ambiente a = NovoAmbiente("aprovado", "EQ1");
            a.F.ReenvioCreate403 = false;
            FilaOffline fila = new FilaOffline(Pasta("f409"), 100, NomeMutex());
            a.F.Definir("movimentacoes/ja1", D("acao", "login", "dispositivo_uid", a.Id.Uid));
            string id = fila.Enfileirar(ItemMov("ja1", "login", t0));
            r = fila.Drenar(a.Fs, a.Ctx, null);
            Ok(r.Enviados == 1 && !fila.Contem(id) && !fila.Rejeitado(id), "409 ALREADY_EXISTS → removido como sucesso");

            // resposta perdida → reenvio volta 403 (create vira update) → GET confirma → sucesso
            Ambiente rp = NovoAmbiente("aprovado", "EQ1");
            FilaOffline fr = new FilaOffline(Pasta("f403dup"), 100, NomeMutex());
            bool perder = true;
            FirestoreFalso ff = rp.F;
            ff.Interceptar = delegate(Requisicao q)
            {
                if (!q.Url.EndsWith(":commit") || !perder) return null;
                perder = false;
                Func<Requisicao, Resposta> salvo = ff.Interceptar;
                ff.Interceptar = null;
                ff.Enviar(q);               // servidor grava...
                ff.Interceptar = salvo;
                return Resposta.FalhaRede("conexão caiu antes da resposta"); // ...mas a resposta se perde
            };
            string idr = fr.Enfileirar(ItemMov("dup1", "login", t0));
            r = fr.Drenar(rp.Fs, rp.Ctx, null);
            Ok(fr.Contem(idr) && r.Interrompida, "resposta perdida → mantém");
            Igual(1, fr.Listar()[0].Tentativas, "tentativa registrada antes do envio");
            int gets = rp.F.Contar("GET", "movimentacoes/dup1");
            r = fr.Drenar(rp.Fs, rp.Ctx, null);
            Ok(r.Enviados == 1 && fr.Contar() == 0 && !fr.Rejeitado(idr), "reenvio 403 + GET confirma → sucesso");
            Igual(gets + 1, rp.F.Contar("GET", "movimentacoes/dup1"), "conferiu por GET movimentacoes/{id}");
            Igual(1, rp.F.Caminhos("movimentacoes/").Count, "sem duplicata no servidor");

            // pendente → mantém sem tentar commit
            Ambiente p = NovoAmbiente("pendente", null);
            FilaOffline fp = new FilaOffline(Pasta("fpend"), 100, NomeMutex());
            string idp = fp.Enfileirar(ItemMov("p1", "login", t0));
            int commits = p.F.Commits.Count;
            r = fp.Drenar(p.Fs, p.Ctx, null);
            Ok(fp.Contem(idp) && r.Aguardando == 1 && p.F.Commits.Count == commits, "pendente → mantém, sem commit");
            Igual(1, p.LeiturasDispositivo, "uma leitura do dispositivo por drenagem");

            // revogado → rejeitados
            Ambiente rv = NovoAmbiente("revogado", null);
            FilaOffline fv = new FilaOffline(Pasta("frev"), 100, NomeMutex());
            string idv = fv.Enfileirar(ItemMov("v1", "login", t0));
            fv.Drenar(rv.Fs, rv.Ctx, null);
            Ok(!fv.Contem(idv) && fv.Rejeitado(idv), "revogado → rejeitados");

            // 403 (1ª tentativa) com aprovado → rejeitados; se virou pendente no meio → mantém
            Ambiente ap = NovoAmbiente("aprovado", "EQ1");
            ap.F.Interceptar = delegate(Requisicao q) { return q.Url.EndsWith(":commit") ? FirestoreFalso.ErroJson(403, "PERMISSION_DENIED", "x") : null; };
            FilaOffline fa = new FilaOffline(Pasta("f403a"), 100, NomeMutex());
            string ida = fa.Enfileirar(ItemMov("a1", "login", t0));
            fa.Drenar(ap.Fs, ap.Ctx, null);
            Ok(!fa.Contem(ida) && fa.Rejeitado(ida), "403 + aprovado → rejeitados");
            Ambiente ap2 = NovoAmbiente("aprovado", "EQ1");
            Ambiente ap2r = ap2;
            ap2.F.Interceptar = delegate(Requisicao q)
            {
                if (!q.Url.EndsWith(":commit")) return null;
                ap2r.Status("pendente", null); // TI voltou o dispositivo para pendente
                return FirestoreFalso.ErroJson(403, "PERMISSION_DENIED", "x");
            };
            FilaOffline fa2 = new FilaOffline(Pasta("f403p"), 100, NomeMutex());
            string ida2 = fa2.Enfileirar(ItemMov("a2", "login", t0));
            fa2.Drenar(ap2.Fs, ap2.Ctx, null);
            Ok(fa2.Contem(ida2), "403 + dispositivo pendente → mantém");

            // dados fora das regras (ex.: 'nome' no uso) → rejeitados sem enviar
            Ambiente nm = NovoAmbiente("aprovado", "EQ1");
            FilaOffline fn = new FilaOffline(Pasta("fnome"), 100, NomeMutex());
            ItemFila comNome = ItemMov("n1", "login", t0);
            comNome.Uso = D("status", "Em Uso", "nome", "NOVO: PC");
            string idn = fn.Enfileirar(comNome);
            commits = nm.F.Commits.Count;
            fn.Drenar(nm.Fs, nm.Ctx, null);
            Ok(fn.Rejeitado(idn) && nm.F.Commits.Count == commits, "campo 'nome' no uso → rejeitado sem enviar");
            ItemFila acaoRuim = ItemMov("n2", "ativacao", t0);
            string idar = fn.Enfileirar(acaoRuim);
            fn.Drenar(nm.Fs, nm.Ctx, null);
            Ok(fn.Rejeitado(idar), "acao fora da lista → rejeitado");

            // 400 → rejeitados
            Ambiente b = NovoAmbiente("aprovado", "EQ1");
            b.F.Interceptar = delegate(Requisicao q) { return q.Url.EndsWith(":commit") ? FirestoreFalso.ErroJson(400, "INVALID_ARGUMENT", "x") : null; };
            FilaOffline fb = new FilaOffline(Pasta("f400"), 100, NomeMutex());
            string idb = fb.Enfileirar(ItemMov("b1", "login", t0));
            fb.Drenar(b.Fs, b.Ctx, null);
            Ok(!fb.Contem(idb) && fb.Rejeitado(idb), "400 → rejeitados");

            // rede / 5xx / 401 → mantém
            Ambiente c = NovoAmbiente("aprovado", "EQ1");
            FilaOffline fc = new FilaOffline(Pasta("frede"), 100, NomeMutex());
            string idc = fc.Enfileirar(ItemMov("c1", "login", t0));
            fc.Enfileirar(ItemMov("c2", "login", t0.AddSeconds(1)));
            c.F.SemRede = true;
            r = fc.Drenar(c.Fs, c.Ctx, null);
            Ok(fc.Contar() == 2 && r.Interrompida, "rede → mantém e interrompe");
            c.F.SemRede = false;
            c.F.Interceptar = delegate(Requisicao q) { return q.Url.EndsWith(":commit") ? new Resposta(503, "") : null; };
            fc.Drenar(c.Fs, c.Ctx, null);
            Ok(fc.Contem(idc), "5xx → mantém");
            c.F.Interceptar = delegate(Requisicao q) { return q.Url.EndsWith(":commit") ? FirestoreFalso.ErroJson(401, "UNAUTHENTICATED", "x") : null; };
            fc.Drenar(c.Fs, c.Ctx, null);
            Ok(fc.Contem(idc), "401 → mantém");
            c.F.Interceptar = null;
            r = fc.Drenar(c.Fs, c.Ctx, null);
            Ok(fc.Contar() == 0 && r.Enviados == 2, "rede voltou → drena tudo");

            // somenteId + prazo
            FilaOffline fs = new FilaOffline(Pasta("fsom"), 100, NomeMutex());
            fs.Enfileirar(ItemMov("s1", "login", t0));
            string alvo = fs.Enfileirar(ItemMov("s2", "bypass", t0.AddSeconds(1)));
            r = fs.Drenar(c.Fs, c.Ctx, DateTime.UtcNow.AddSeconds(4), alvo);
            Ok(r.IdsEnviados.Count == 1 && r.IdsEnviados[0] == alvo && fs.Contar() == 1, "somenteId envia só o item pedido");
        }

        private static void TesteFilaMarcadoresEstado()
        {
            DateTime t0 = DateTime.UtcNow.AddHours(-2);
            Ambiente a = NovoAmbiente("pendente", null);
            FilaOffline fila = new FilaOffline(Pasta("fmont"), 100, NomeMutex());
            ItemFila i1 = ItemMov("mk1", "login_offline", t0);
            i1.Uso = D("status", "Em Uso", "usuario_atual", "Antigo", "setor_atual", "X");
            ItemFila i2 = ItemMov("mk2", "login_offline", t0.AddMinutes(30));
            i2.Uso = D("status", "Em Uso", "usuario_atual", "Novo", "setor_atual", "Y");
            fila.Enfileirar(i1);
            fila.Enfileirar(i2);
            int commitsAntes = a.F.Commits.Count;
            ResultadoDrenagem r = fila.Drenar(a.Fs, a.Ctx, null);
            Ok(r.Aguardando == 2 && a.F.Commits.Count == commitsAntes, "pendente: aguarda sem gastar escrita");

            a.Status("aprovado", "EQ1");
            r = fila.Drenar(a.Fs, a.Ctx, null);
            Igual(2, r.Enviados, "aprovado: commits montados no envio e enviados");
            Dictionary<string, object> m = a.F.Ler("movimentacoes/mk1");
            Ok(m != null && (string)m["equipamento_id"] == "EQ1" && (string)m["dispositivo_uid"] == a.Id.Uid && m["registrado_em"] is DateTime,
               "equipamento_id/dispositivo_uid/registrado_em preenchidos no envio");
            Igual("Novo", a.F.Ler("equipamentos/EQ1")["usuario_atual"], "só o uso mais novo atualiza o equipamento");
            Igual("PC-RH-01", a.F.Ler("equipamentos/EQ1")["nome"], "nome do equipamento intacto");
            Igual(a.Id.Uid, a.F.Ler("equipamentos/EQ1")["device_uid"], "device_uid intacto");

            // uso mais antigo que o último enviado online não sobrescreve
            FilaOffline f2 = new FilaOffline(Pasta("fest"), 100, NomeMutex());
            f2.RegistrarEstadoEnviado(DateTime.UtcNow);
            ItemFila velho = ItemMov("velho1", "login", DateTime.UtcNow.AddMinutes(-10));
            velho.Uso = D("usuario_atual", "Velho");
            f2.Enfileirar(velho);
            f2.Drenar(a.Fs, a.Ctx, null);
            Ok(a.F.Ler("movimentacoes/velho1") != null, "movimentação antiga enviada");
            Igual("Novo", a.F.Ler("equipamentos/EQ1")["usuario_atual"], "uso antigo não sobrescreve o atual");

            // vínculo trocado pela TI entre o enfileiramento e o envio: vale o equipamento atual do dispositivo
            a.F.Definir("equipamentos/EQ2", D("status", "Em Estoque", "device_uid", a.Id.Uid));
            a.Status("aprovado", "EQ2");
            FilaOffline f3 = new FilaOffline(Pasta("ftroca"), 100, NomeMutex());
            f3.Enfileirar(ItemMov("troca1", "login_offline", DateTime.UtcNow));
            f3.Drenar(a.Fs, a.Ctx, null);
            Igual("EQ2", a.F.Ler("movimentacoes/troca1")["equipamento_id"], "equipamento lido no envio");
        }

        private static void TesteFilaConcorrencia()
        {
            Ambiente a = NovoAmbiente("aprovado", "EQ1");
            string p = Pasta("fconc");
            string mutex = NomeMutex();
            FilaOffline f1 = new FilaOffline(p, 1000, mutex);
            FilaOffline f2 = new FilaOffline(p, 1000, mutex);
            int ocupada = 0;
            bool fim = false;
            List<Exception> erros = new List<Exception>();
            ThreadStart produtor1 = delegate()
            {
                try { for (int i = 0; i < 50; i++) f1.Enfileirar(ItemMov("t1_" + i, "login", DateTime.UtcNow)); }
                catch (Exception ex) { lock (erros) erros.Add(ex); }
            };
            ThreadStart produtor2 = delegate()
            {
                try { for (int i = 0; i < 50; i++) f2.Enfileirar(ItemMov("t2_" + i, "login", DateTime.UtcNow)); }
                catch (Exception ex) { lock (erros) erros.Add(ex); }
            };
            ThreadStart dren1 = delegate()
            {
                try { while (!fim) { if (f1.Drenar(a.Fs, a.Ctx, null).Ocupada) Interlocked.Increment(ref ocupada); Thread.Sleep(1); } }
                catch (Exception ex) { lock (erros) erros.Add(ex); }
            };
            ThreadStart dren2 = delegate()
            {
                try { while (!fim) { if (f2.Drenar(a.Fs, a.Ctx, null).Ocupada) Interlocked.Increment(ref ocupada); Thread.Sleep(1); } }
                catch (Exception ex) { lock (erros) erros.Add(ex); }
            };
            Thread[] ts = new Thread[] { new Thread(produtor1), new Thread(produtor2), new Thread(dren1), new Thread(dren2) };
            foreach (Thread t in ts) t.Start();
            ts[0].Join(); ts[1].Join();
            Thread.Sleep(200);
            fim = true;
            ts[2].Join(); ts[3].Join();
            f1.Drenar(a.Fs, a.Ctx, null);
            Igual(0, erros.Count, "sem exceções nas threads" + (erros.Count > 0 ? " (" + erros[0].Message + ")" : ""));
            Igual(0, f1.Contar(), "fila vazia no fim");
            Igual(100, a.F.Caminhos("movimentacoes/").Count, "100 movimentações, nenhuma perdida");
            int commitsMov = 0;
            foreach (IList c in a.F.Commits) commitsMov += c.Count;
            Igual(100, commitsMov, "cada item enviado exatamente uma vez");
            Ok(Directory.GetFiles(p, "*.tmp-*").Length == 0, "sem temporários");
        }

        // ---------------- identidade / dispositivo ----------------

        private static void TesteIdentidade()
        {
            FirestoreFalso f = new FirestoreFalso();
            RelogioFalso rel = new RelogioFalso();
            string arq = Path.Combine(Pasta("ident"), "identidade.dat");
            GerenciadorIdentidade g = new GerenciadorIdentidade(f, new ProtetorFalso(), arq, rel.Ler);
            Ok(!g.Garantir(false), "sem arquivo e sem permissão de criar → false");
            Igual(0, f.SignUps, "não chamou signUp");
            Ok(g.Garantir(true), "cria identidade");
            Ok(g.CriadaAgora && File.Exists(arq), "arquivo salvo");
            string uid = g.Uid;
            string bruto = Encoding.UTF8.GetString(File.ReadAllBytes(arq));
            Ok(!bruto.Contains("rt-"), "refreshToken não fica em claro no disco");
            string t1 = g.ObterToken();
            Ok(t1 != null && f.Refreshes == 0, "token do signUp usado sem refresh");

            GerenciadorIdentidade g2 = new GerenciadorIdentidade(f, new ProtetorFalso(), arq, rel.Ler);
            Ok(g2.Garantir(true) && g2.Uid == uid && !g2.CriadaAgora, "recarrega a mesma identidade");
            Igual(1, f.SignUps, "sem novo signUp ao recarregar");
            string t2 = g2.ObterToken();
            Ok(t2 != null && f.Refreshes == 1, "recarregada: primeiro token via refresh");

            rel.Avancar(TimeSpan.FromMinutes(50));
            Igual(t2, g2.ObterToken(), "token ainda válido (faltam 10 min)");
            rel.Avancar(TimeSpan.FromMinutes(6));
            string t3 = g2.ObterToken();
            Ok(t3 != null && t3 != t2 && f.Refreshes == 2, "faltando < 5 min → refresh");

            File.WriteAllBytes(arq, new byte[] { 1, 2, 3, 4, 5 });
            GerenciadorIdentidade g3 = new GerenciadorIdentidade(f, new ProtetorFalso(), arq, rel.Ler);
            Ok(g3.Garantir(true) && g3.Uid != uid && g3.CriadaAgora, "arquivo corrompido → identidade nova");

            File.WriteAllBytes(arq, new ProtetorFalso().Proteger(Encoding.UTF8.GetBytes("{\"uid\":\"../x\",\"refreshToken\":\"a\"}")));
            GerenciadorIdentidade g4 = new GerenciadorIdentidade(f, new ProtetorFalso(), arq, rel.Ler);
            Ok(g4.Garantir(true) && GerenciadorIdentidade.UidValido(g4.Uid) && g4.Uid != "../x", "uid inválido no arquivo → nova");

            // refresh token inválido no servidor → identidade descartada
            File.WriteAllBytes(arq, new ProtetorFalso().Proteger(Encoding.UTF8.GetBytes("{\"uid\":\"uidMorto\",\"refreshToken\":\"rt-desconhecido\"}")));
            GerenciadorIdentidade g5 = new GerenciadorIdentidade(f, new ProtetorFalso(), arq, rel.Ler);
            Ok(g5.Garantir(true) && g5.Uid == "uidMorto", "carrega uid do arquivo");
            Ok(g5.ObterToken() == null && !g5.Carregada, "INVALID_REFRESH_TOKEN → identidade descartada");
            Ok(g5.Garantir(true) && g5.Uid != "uidMorto", "recria depois");

            f.SemRede = true;
            string arqN = Path.Combine(Pasta("ident2"), "identidade.dat");
            GerenciadorIdentidade g6 = new GerenciadorIdentidade(f, new ProtetorFalso(), arqN, rel.Ler);
            Ok(!g6.Garantir(true) && !File.Exists(arqN), "sem rede → sem identidade, sem arquivo");
        }

        private static void TesteDispositivo()
        {
            Ambiente a = NovoAmbiente(null, null);
            Dispositivo d = new Dispositivo(a.Fs, a.Id.Uid);
            EstadoDispositivo e = d.Garantir(D("hostname", "PC-TESTE", "tipo", "notebook", "status_aprovacao", "aprovado",
                "equipamento_id", "EQ1", "campo_estranho", "x", "hostname_x", 1, "bateria_pct", -1));
            Ok(e.Criado && e.StatusAprovacao == "pendente" && !e.EstaAprovado, "cria como pendente");
            Dictionary<string, object> doc = a.F.Ler("dispositivos/" + a.Id.Uid);
            Ok(!doc.ContainsKey("equipamento_id") && !doc.ContainsKey("campo_estranho"), "campos da TI/estranhos filtrados no create");
            Igual(a.Id.Uid.Substring(0, 6).ToUpperInvariant(), doc["codigo"], "create envia codigo = 6 primeiros do uid em maiúsculas");
            Igual(LogicaQuiosque.CodigoDe(a.Id.Uid), doc["codigo"], "codigo igual ao exibido no quiosque");
            Igual("AB12CD", Dispositivo.CodigoDe("ab12cdXYZ"), "CodigoDe");
            Ok(Dispositivo.CodigoDe(null) == null && Dispositivo.CodigoDe("") == null, "CodigoDe sem uid → null");
            Igual("pendente", doc["status_aprovacao"], "status pendente no servidor");
            EstadoDispositivo e2 = d.Garantir(D("hostname", "PC-TESTE"));
            Ok(!e2.Criado, "segunda vez não recria");
            a.F.Definir("dispositivos/" + a.Id.Uid, D("status_aprovacao", "aprovado", "equipamento_id", "EQ1"));
            Ok(d.Ler().EstaAprovado && d.Ler().EquipamentoId == "EQ1", "lê aprovação e equipamento");
            a.F.Definir("dispositivos/" + a.Id.Uid, D("status_aprovacao", "aprovado", "equipamento_id", "../usuarios/x"));
            Ok(!d.Ler().EstaAprovado, "equipamento_id inválido do servidor é ignorado");
            a.F.Definir("dispositivos/" + a.Id.Uid, D("status_aprovacao", 5));
            Igual("pendente", d.Ler().StatusAprovacao, "status com tipo errado → pendente");
            a.F.Definir("dispositivos/" + a.Id.Uid, D("status_aprovacao", "aprovado", "equipamento_id", "EQ1"));
            a.F.MinSegundosEntreHeartbeat = 0; // o create acabou de gravar ultimo_contato; aqui testa só o filtro
            d.Atualizar(D("versao_quiosque", "2.0.0", "status_aprovacao", "aprovado", "hostname", new string('h', 200)));
            Dictionary<string, object> doc2 = a.F.Ler("dispositivos/" + a.Id.Uid);
            Ok((string)doc2["versao_quiosque"] == "2.0.0" && ((string)doc2["hostname"]).Length == 80, "update só campos do dispositivo, recortados");
        }

        // ---------------- lógica do quiosque ----------------

        private class Quiosque
        {
            public Ambiente A;
            public LogicaQuiosque L;
            public RelogioFalso Rel = new RelogioFalso();
            public bool Internet = true;
            public LeitorLocalizacaoFalso Gps = new LeitorLocalizacaoFalso();
            public int Bloqueios;
        }

        private static Quiosque NovoQuiosque(string statusDisp, string equip, bool internet)
        {
            Quiosque q = new Quiosque();
            q.A = NovoAmbiente(statusDisp, equip);
            q.Internet = internet;
            q.A.F.Agora = q.Rel.Ler;
            DependenciasQuiosque d = new DependenciasQuiosque();
            d.Http = q.A.F;
            d.Protetor = new ProtetorFalso();
            d.ArquivoIdentidade = q.A.ArqIdentidade;
            d.PastaFila = Pasta("qfila");
            d.NomeMutexFila = NomeMutex();
            d.TimeoutHttpMs = 1000;
            d.AgoraUtc = q.Rel.Ler;
            Quiosque qq = q;
            d.TemInternet = delegate() { return qq.Internet; };
            d.Hostname = "PC-TESTE";
            d.Mac = "B4:2E:99:AA:BB:01";
            d.Localizacao = q.Gps;
            q.L = new LogicaQuiosque(d);
            q.L.BloqueioSolicitado += delegate() { qq.Bloqueios++; };
            return q;
        }

        private static void TesteLogicaOnline()
        {
            Quiosque q = NovoQuiosque("aprovado", "EQ1", true);
            q.L.Inicializar();
            Igual(ModoQuiosque.Online, q.L.Modo, "aprovado + rede → online");
            int commits = q.A.F.Commits.Count;
            ResultadoLogin r = q.L.Login("  João   da Silva ", "TI");
            Ok(r.Liberado && r.EnviadoOnline && !r.Enfileirado, "login online liberado e enviado");
            Igual(commits + 1, q.A.F.Commits.Count, "um único commit atômico");
            IList w = q.A.F.Commits[q.A.F.Commits.Count - 1];
            Igual(3, w.Count, "commit = estado + auto_logoff + login");
            Dictionary<string, object> eq = WriteDe(w, "equipamentos/EQ1", null);
            List<string> mk = Mascara(eq);
            Ok(eq != null && !mk.Contains("nome"), "update do equipamento SEM 'nome'");
            Ok(mk.Contains("status") && mk.Contains("usuario_atual") && mk.Contains("setor_atual") &&
               mk.Contains("data_ultima_ativacao") && mk.Contains("mac_address"), "máscara com os campos de uso");
            Igual(true, Json.Bool(Json.Obj(eq, "currentDocument"), "exists"), "equipamento precisa existir (não cria)");
            Dictionary<string, object> login = WriteDe(w, "movimentacoes/", "login");
            Igual("João da Silva", CampoStr(login, "usuario_nome"), "nome normalizado (espaços)");
            Igual("EQ1", CampoStr(login, "equipamento_id"), "equipamento_id");
            Igual(q.L.Uid, CampoStr(login, "dispositivo_uid"), "dispositivo_uid");
            Igual("quiosque_v2", CampoStr(login, "origem"), "origem");
            Ok(Json.Bool(Json.Obj(login, "currentDocument"), "exists") == false, "movimentação é create");
            Dictionary<string, object> lo = WriteDe(w, "movimentacoes/", "logoff");
            Ok(lo != null && CampoStr(lo, "usuario_nome") == "Maria" && CampoStr(lo, "origem") == "auto_logoff_on_login"
               && CampoStr(lo, "usuario_setor") == "RH", "auto_logoff da Maria");

            Dictionary<string, object> eqDoc = q.A.F.Ler("equipamentos/EQ1");
            Igual("João da Silva", eqDoc["usuario_atual"], "equipamento com usuário novo");
            Igual("PC-RH-01", eqDoc["nome"], "nome do equipamento preservado");
            Ok(eqDoc["data_atualizacao"] is DateTime, "data_atualizacao = REQUEST_TIME");
            List<Dictionary<string, object>> movs = Movimentacoes(q.A.F, "login");
            Ok(movs.Count == 1 && movs[0]["registrado_em"] is DateTime, "registrado_em gravado pelo servidor");
            Ok(q.L.MonitorAtivo && q.L.Logado, "monitor ativo após login online");

            // mesmo usuário de novo (maiúsculas diferentes) → sem auto_logoff
            q.L.Login("joão da silva", "TI");
            Igual(2, q.A.F.Commits[q.A.F.Commits.Count - 1].Count, "mesmo usuário: sem auto_logoff");
            Igual(0, q.L.Fila.Contar(), "nada na fila");
        }

        private static void TesteLogicaMonitor()
        {
            Quiosque q = NovoQuiosque("aprovado", "EQ1", true);
            q.L.Inicializar();
            Ok(!q.L.CicloMonitor(), "sem login: monitor não lê");
            int gets = q.A.F.Contar("GET", "equipamentos/EQ1");
            q.L.Login("Ana", "Compras");
            Ok(!q.L.CicloMonitor(), "Em Uso → continua liberado");
            Igual(gets + 1, q.A.F.Contar("GET", "equipamentos/EQ1"), "uma leitura por ciclo");
            q.A.F.SemRede = true;
            Ok(!q.L.CicloMonitor(), "falha de rede não bloqueia");
            q.A.F.SemRede = false;
            Dictionary<string, object> e = q.A.F.Ler("equipamentos/EQ1");
            e["status"] = "Em Estoque";
            q.A.F.Definir("equipamentos/EQ1", e);
            Ok(q.L.CicloMonitor(), "status != Em Uso → bloqueia");
            Ok(q.Bloqueios == 1 && !q.L.Logado && !q.L.MonitorAtivo, "evento de bloqueio e estado deslogado");
            Ok(LogicaQuiosque.IntervaloMonitor == TimeSpan.FromSeconds(120), "intervalo do monitor = 120 s");
            // próximo login: equipamento estava Em Estoque → sem auto_logoff
            q.L.Login("Bruno", "Fiscal");
            Igual(2, q.A.F.Commits[q.A.F.Commits.Count - 1].Count, "após bloqueio por 'Em Estoque', sem auto_logoff");
        }

        private static void TesteLogicaOffline()
        {
            Quiosque q = NovoQuiosque("aprovado", "EQ1", false);
            q.L.Inicializar();
            Igual(ModoQuiosque.Offline, q.L.Modo, "sem internet → offline");
            int reqs = q.A.F.Requisicoes.Count;
            ResultadoLogin r = q.L.Login("Carla", "Vendas");
            Ok(r.Liberado && r.Enfileirado && !r.EnviadoOnline, "offline: libera e enfileira");
            Igual(reqs, q.A.F.Requisicoes.Count, "offline: nenhuma chamada de rede");
            Igual(1, q.L.Fila.Contar(), "1 item na fila");
            ItemFila it = q.L.Fila.Listar()[0];
            Ok(it.Uso != null && !it.Uso.ContainsKey("nome") && (string)it.Movimentacoes[0].Campos["acao"] == "login_offline", "item com uso + login_offline");
            Ok(q.L.Logado && !q.L.MonitorAtivo, "logado sem monitor (login ainda não chegou)");

            q.Internet = true;
            ResultadoDrenagem d = q.L.CicloDrenagem();
            Igual(ModoQuiosque.Online, q.L.Modo, "rede voltou → online");
            Ok(d.Enviados == 1 && q.L.Fila.Contar() == 0, "drenagem enviou o login offline");
            Igual(1, Movimentacoes(q.A.F, "login_offline").Count, "movimentação login_offline no servidor");
            Igual("Carla", q.A.F.Ler("equipamentos/EQ1")["usuario_atual"], "equipamento atualizado pela fila");
            Ok(q.L.MonitorAtivo, "monitor liga depois que o login da sessão chegou");
        }

        private static void TesteLogicaPendente()
        {
            Quiosque q = NovoQuiosque(null, null, true); // identidade existe, dispositivo não registrado
            q.L.Inicializar();
            Igual(ModoQuiosque.Pendente, q.L.Modo, "dispositivo novo → pendente");
            Ok(q.L.Aviso != null && q.L.Aviso.Contains("aguardando aprovação"), "aviso de aprovação");
            Igual("pendente", q.A.F.Ler("dispositivos/" + q.L.Uid)["status_aprovacao"], "registrado como pendente");
            ResultadoLogin r = q.L.Login("Davi", "Expedição");
            Ok(r.Liberado && r.Enfileirado, "pendente: libera e enfileira");
            int commits = q.A.F.Commits.Count;
            q.L.CicloDrenagem();
            Ok(q.L.Fila.Contar() == 1 && q.A.F.Commits.Count == commits, "pendente: fila aguarda sem tentar commit");

            Dictionary<string, object> dv = q.A.F.Ler("dispositivos/" + q.L.Uid);
            dv["status_aprovacao"] = "aprovado";
            dv["equipamento_id"] = "EQ1";
            q.A.F.Definir("dispositivos/" + q.L.Uid, dv);
            q.L.CicloDrenagem();
            Igual(ModoQuiosque.Online, q.L.Modo, "aprovado → online no próximo ciclo");
            Igual(0, q.L.Fila.Contar(), "fila drenada após aprovação");
            List<Dictionary<string, object>> m = Movimentacoes(q.A.F, "login_offline");
            Ok(m.Count == 1 && (string)m[0]["equipamento_id"] == "EQ1" && (string)m[0]["usuario_nome"] == "Davi", "movimentação com equipamento resolvido");

            Quiosque rv = NovoQuiosque("revogado", null, true);
            rv.L.Inicializar();
            Ok(rv.L.Modo == ModoQuiosque.Pendente && rv.L.Aviso.Contains("revogado"), "revogado → comportamento pendente");
        }

        private static void TesteLogicaBypass()
        {
            Quiosque q = NovoQuiosque("aprovado", "EQ1", true);
            q.L.Inicializar();
            DateTime ini = DateTime.UtcNow;
            bool enviado = q.L.Bypass(LogicaQuiosque.PrazoBypassMs);
            Ok(enviado, "bypass online enviado");
            Ok(DateTime.UtcNow - ini < TimeSpan.FromSeconds(4.5), "bypass ≤ 4 s");
            List<Dictionary<string, object>> b = Movimentacoes(q.A.F, "bypass");
            Ok(b.Count == 1 && (string)b[0]["usuario_nome"] == "Bypass" && ((string)b[0]["observacoes"]).Contains("10 cliques"), "movimentação bypass");
            Igual(0, q.L.Fila.Contar(), "bypass enviado saiu da fila");

            // servidor travado: volta em ~4 s e o item fica na fila
            Quiosque lento = NovoQuiosque("aprovado", "EQ1", true);
            lento.L.Inicializar();
            lento.A.F.Interceptar = delegate(Requisicao r) { if (r.Url.EndsWith(":commit")) { Thread.Sleep(6000); return Resposta.FalhaRede("timeout"); } return null; };
            ini = DateTime.UtcNow;
            Ok(!lento.L.Bypass(1500), "servidor lento: não confirmou");
            Ok(DateTime.UtcNow - ini < TimeSpan.FromSeconds(3), "respeita o prazo");

            Quiosque off = NovoQuiosque("aprovado", "EQ1", false);
            off.L.Inicializar();
            Ok(!off.L.Bypass(LogicaQuiosque.PrazoBypassMs), "bypass offline não envia");
            Igual(1, off.L.Fila.Contar(), "bypass offline fica na fila");
            Ok(((string)off.L.Fila.Listar()[0].Movimentacoes[0].Campos["observacoes"]).Contains("offline"), "observação menciona offline");
        }

        private static void TesteLogicaFalhas()
        {
            Quiosque q = NovoQuiosque("aprovado", "EQ1", true);
            q.L.Inicializar();
            ResultadoLogin vazio = q.L.Login("   ", "TI");
            Ok(!vazio.Liberado, "nome vazio não libera");
            q.A.F.Interceptar = delegate(Requisicao r) { return r.Url.EndsWith(":commit") ? new Resposta(503, "") : null; };
            ResultadoLogin r1 = q.L.Login("Eva", "RH");
            q.Rel.Avancar(TimeSpan.FromSeconds(30));
            Ok(r1.Liberado && r1.Enfileirado && !r1.EnviadoOnline, "commit 503 → libera e enfileira");
            q.A.F.Interceptar = null;
            q.A.F.SemRede = true;
            ResultadoLogin r2 = q.L.Login("Fabio", "RH");
            Ok(r2.Liberado && r2.Enfileirado, "rede caiu no commit → libera e enfileira");
            Igual(ModoQuiosque.Offline, q.L.Modo, "rede caiu → modo offline");
            Igual(2, q.L.Fila.Contar(), "2 itens na fila");
            q.A.F.SemRede = false;
            q.L.CicloDrenagem();
            Igual(0, q.L.Fila.Contar(), "drenados quando voltou");
            Igual("Fabio", q.A.F.Ler("equipamentos/EQ1")["usuario_atual"], "último login vale no equipamento");
            string longo = new string('x', 300);
            q.L.Login(longo, "a\tb\nc");
            IList w = q.A.F.Commits[q.A.F.Commits.Count - 1];
            Dictionary<string, object> lg = WriteDe(w, "movimentacoes/", "login");
            Ok(CampoStr(lg, "usuario_nome").Length == 100 && CampoStr(lg, "usuario_setor") == "a b c", "entrada recortada e sem caracteres de controle");
        }

        private static void TesteContador()
        {
            RelogioFalso r = new RelogioFalso();
            ContadorCliques c = new ContadorCliques(10, TimeSpan.FromSeconds(2), r.Ler);
            bool disparou = false;
            for (int i = 0; i < 9; i++) { disparou |= c.Clicar(); r.Avancar(TimeSpan.FromSeconds(1.9)); }
            Ok(!disparou, "9 cliques não disparam");
            Ok(c.Clicar(), "10º clique (cada um ≤ 2 s) dispara");
            for (int i = 0; i < 9; i++) { c.Clicar(); r.Avancar(TimeSpan.FromMilliseconds(100)); }
            r.Avancar(TimeSpan.FromSeconds(2.5));
            Ok(!c.Clicar() && c.Cliques == 1, "pausa > 2 s zera a contagem");
        }

        private static void TesteLocalizacao()
        {
            double d = Geo.DistanciaM(0, 0, 0, 1);
            Ok(Math.Abs(d - 111195) < 50, "haversine 1° no equador ≈ 111,2 km (" + Math.Round(d) + ")");
            double bd = Geo.DistanciaM(-19.7362, -45.2522, -19.9167, -43.9345); // Bom Despacho → BH
            Ok(bd > 130000 && bd < 150000, "Bom Despacho–BH ≈ 140 km (" + Math.Round(bd / 1000) + " km)");

            RelogioFalso r = new RelogioFalso();
            RegraLocalizacao g = new RegraLocalizacao(r.Ler);
            Posicao p0 = new Posicao(-19.7362, -45.2522, 20, r.Agora);
            Ok(g.Avaliar(p0), "primeiro ponto grava");
            r.Avancar(TimeSpan.FromMinutes(10));
            Ok(!g.Avaliar(new Posicao(-19.7362 + 0.0009, -45.2522, 20, r.Agora)), "~100 m em 10 min não grava");
            Ok(g.Avaliar(new Posicao(-19.7362 + 0.0023, -45.2522, 20, r.Agora)), "~255 m grava");
            r.Avancar(TimeSpan.FromMinutes(59));
            Ok(!g.Avaliar(new Posicao(-19.7362 + 0.0023, -45.2522, 20, r.Agora)), "parado 59 min não grava");
            r.Avancar(TimeSpan.FromMinutes(1));
            Ok(g.Avaliar(new Posicao(-19.7362 + 0.0023, -45.2522, 20, r.Agora)), "parado 60 min grava");
            Ok(!g.Avaliar(new Posicao(91, 0, 1, r.Agora)) && !g.Avaliar(new Posicao(0, 181, 1, r.Agora)) &&
               !g.Avaliar(new Posicao(double.NaN, 0, 1, r.Agora)) && !g.Avaliar(new Posicao(0, 0, -1, r.Agora)), "posições inválidas ignoradas");
            Ok(!new LeitorLocalizacaoWindows().Iniciar() || true, "leitor por reflexão não lança sem System.Device");

            ItemFila it = LocalizacaoFirestore.MontarItem(p0);
            it.Id = FilaOffline.NovoId(it.CriadoEmUtc, it.Tipo);
            ItemFila relido = ItemFila.DeJson(it.ParaJson());
            Ok(relido != null && relido.Localizacao != null && Math.Abs(relido.Localizacao.Lat - p0.Lat) < 1e-9, "item de localização relido");
            List<object> ws = FilaOffline.MontarWrites(relido, "uidX", null, false);
            Ok(it.Tipo == ItemFila.TipoLocalizacao && ws.Count == 2, "item de localização: histórico + atual");
            Dictionary<string, object> h = Json.Obj(ws[0]);
            Ok(Json.Str(Json.Obj(h, "update"), "name").StartsWith("dispositivos/uidX/localizacoes/") &&
               Json.Bool(Json.Obj(h, "currentDocument"), "exists") == false, "histórico é create-only");
            Igual(5, Json.Obj(Json.Obj(h, "update"), "fields").Count, "só os 5 campos do contrato");
        }

        private static void TesteLogicaLocalizacao()
        {
            Quiosque pend = NovoQuiosque("pendente", null, true);
            pend.L.Inicializar();
            pend.Gps.Atual = new Posicao(-19.7362, -45.2522, 15, pend.Rel.Agora);
            Ok(!pend.L.CicloLocalizacao() && pend.L.Fila.Contar() == 0, "pendente não grava localização");

            Quiosque q = NovoQuiosque("aprovado", "EQ1", true);
            q.L.Inicializar();
            q.Gps.Atual = new Posicao(-19.7362, -45.2522, 15, q.Rel.Agora);
            Ok(q.L.CicloLocalizacao(), "aprovado: primeiro ponto gravado");
            // versao_quiosque acabou de ser gravada: regra dos 60 s nega; o aviso é repetido no próximo ciclo.
            Ok(!q.A.F.Ler("dispositivos/" + q.L.Uid).ContainsKey("localizacao_disponivel"), "localizacao_disponivel adiada (< 60 s)");
            q.Rel.Avancar(TimeSpan.FromSeconds(61));
            q.L.CicloLocalizacao();
            Igual(true, q.A.F.Ler("dispositivos/" + q.L.Uid)["localizacao_disponivel"], "localizacao_disponivel = true (repetido após 403)");
            Ok(q.A.F.Ler("dispositivos/" + q.L.Uid + "/localizacoes/atual") != null, "localizacoes/atual gravada");
            Igual(2, q.A.F.Caminhos("dispositivos/" + q.L.Uid + "/localizacoes/").Count, "atual + 1 histórico");
            q.Rel.Avancar(TimeSpan.FromMinutes(10));
            Ok(!q.L.CicloLocalizacao(), "mesmo lugar 10 min depois: não grava");
            q.Rel.Avancar(TimeSpan.FromMinutes(51));
            q.Gps.Atual = new Posicao(-19.7362, -45.2522, 15, q.Rel.Agora);
            Ok(q.L.CicloLocalizacao(), "61 min depois: grava");
            Igual(3, q.A.F.Caminhos("dispositivos/" + q.L.Uid + "/localizacoes/").Count, "histórico cresce");

            Quiosque sem = NovoQuiosque("aprovado", "EQ1", true);
            sem.Gps.Disponivel = false;
            sem.L.Inicializar();
            Ok(!sem.L.CicloLocalizacao(), "sem serviço de localização: silencioso");
            sem.Rel.Avancar(TimeSpan.FromSeconds(61));
            Ok(!sem.L.CicloLocalizacao(), "sem serviço: continua silencioso");
            Igual(false, sem.A.F.Ler("dispositivos/" + sem.L.Uid)["localizacao_disponivel"], "localizacao_disponivel = false");
        }
    
        private static void TesteAuditoria()
        {
            Igual("UIDTES", LogicaQuiosque.CodigoDe("uidTeste1"), "código = 6 primeiros do uid em maiúsculas");
            Ok(LogicaQuiosque.CodigoDe(null) == null && LogicaQuiosque.CodigoDe("ab") == "AB", "código com uid curto/nulo");

            // Pendente: o código fica disponível para a tela.
            Quiosque p = NovoQuiosque(null, null, true);
            p.L.Inicializar();
            Igual(ModoQuiosque.Pendente, p.L.Modo, "dispositivo novo → pendente");
            Igual(LogicaQuiosque.CodigoDe(p.L.Uid), p.L.CodigoDispositivo, "CodigoDispositivo exposto no pendente");
            Dictionary<string, object> dv = p.A.F.Ler("dispositivos/" + p.L.Uid);
            Ok(dv != null && dv["ultimo_contato"] is DateTime && dv["criado_em"] is DateTime, "registro pelo quiosque com REQUEST_TIME");

            // origem: login/bypass = quiosque_v2; auto logoff = auto_logoff_on_login; offline = quiosque_v2.
            Quiosque q = NovoQuiosque("aprovado", "EQ1", true);
            q.L.Inicializar();
            q.L.Login("Joao", "TI");
            foreach (Dictionary<string, object> m in Movimentacoes(q.A.F, null))
            {
                string esperado = (string)m["acao"] == "logoff" ? "auto_logoff_on_login" : "quiosque_v2";
                Igual(esperado, m["origem"], "origem de " + m["acao"]);
            }
            q.L.Bypass(2000);
            List<Dictionary<string, object>> bp = Movimentacoes(q.A.F, "bypass");
            Ok(bp.Count == 1 && (string)bp[0]["origem"] == "quiosque_v2", "origem do bypass = quiosque_v2");
            Quiosque off = NovoQuiosque("aprovado", "EQ1", false);
            off.L.Inicializar();
            off.L.Login("Ana", "RH");
            ItemFila it = off.L.Fila.Listar()[0];
            Igual("quiosque_v2", it.Movimentacoes[0].Campos["origem"], "origem do login_offline = quiosque_v2");

            // 60 s: atualização de versao_quiosque logo após um heartbeat é negada e tolerada (segue online).
            Quiosque v = NovoQuiosque("aprovado", "EQ1", true);
            v.A.F.Definir("dispositivos/" + v.A.Id.Uid, D("status_aprovacao", "aprovado", "equipamento_id", "EQ1", "versao_quiosque", "1.0.0"));
            v.A.F.MinSegundosEntreHeartbeat = 60;
            new Dispositivo(v.A.Fs, v.A.Id.Uid).Atualizar(D("hostname", "PC-TESTE"));   // "heartbeat do agente"
            v.L.Inicializar();
            Igual(ModoQuiosque.Online, v.L.Modo, "403 dos 60 s não tira o quiosque do online");
            Igual("1.0.0", v.A.F.Ler("dispositivos/" + v.A.Id.Uid)["versao_quiosque"], "versão adiada (próximo ciclo)");
            Lanca<ErroFirestore>(delegate() { new Dispositivo(v.A.Fs, v.A.Id.Uid).Atualizar(D("hostname", "X")); }, "update < 60 s → 403");
            v.Rel.Avancar(TimeSpan.FromSeconds(61));
            new Dispositivo(v.A.Fs, v.A.Id.Uid).Atualizar(D("versao_quiosque", "2.0.0"));
            Igual("2.0.0", v.A.F.Ler("dispositivos/" + v.A.Id.Uid)["versao_quiosque"], "após 60 s grava");

            // Nenhuma escrita do dispositivo manda ultimo_contato com hora do cliente: vai em updateTransforms.
            bool tudoTransform = true;
            foreach (IList w in v.A.F.Commits)
                foreach (object o in w)
                {
                    Dictionary<string, object> wd = Json.Obj(o);
                    Dictionary<string, object> f = Json.Obj(Json.Obj(wd, "update"), "fields");
                    if (f != null && (f.ContainsKey("ultimo_contato") || f.ContainsKey("criado_em"))) tudoTransform = false;
                }
            Ok(tudoTransform, "ultimo_contato/criado_em nunca em fields (só REQUEST_TIME)");
        }
    }
}
