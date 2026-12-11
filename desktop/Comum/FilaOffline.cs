// Fila offline compartilhada (quiosque + agente). Contrato §3 "Fila offline" + firestore.rules.
// - Um arquivo JSON por item (<id>.json), escrita atômica. Arquivo corrompido afeta só ele (vai para rejeitados).
// - id = <ticks UTC 19 dígitos>_<m|l>_<guid> → ordem cronológica pelo nome e tipo visível sem abrir o arquivo.
// - Limite (padrão 1000): descarta primeiro as localizações mais antigas, depois os itens mais antigos.
// - A fila guarda os DADOS (movimentações, uso do equipamento, localização) e NÃO o payload final:
//   o commit é montado no envio com equipamento_id e status_aprovacao lidos de dispositivos/{uid}
//   (itens criados com o dispositivo pendente não têm equipamento_id).
//     pendente → mantém | revogado → rejeitados | aprovado → envia.
// - Erros no envio: rede/5xx/401 → mantém; 409 ALREADY_EXISTS → sucesso; 400/404 → rejeitados;
//   403 → se o item já foi tentado antes, confere por GET movimentacoes/{id} se já está gravado
//   (reenvio de create com o mesmo id vira "update" nas regras e volta 403); se sim → sucesso;
//   senão relê o dispositivo: pendente → mantém, revogado/aprovado → rejeitados.
// - Drenagem com Mutex Global\AcessoTI_Fila (um drenador por vez na máquina). Enfileirar não pega o mutex,
//   para nunca esperar a rede (o bypass precisa gravar na hora).
// - "Uso" do equipamento: só o item mais novo da fila, e só se nenhum uso mais novo já foi enviado online,
//   atualiza o equipamento; os mais antigos mandam só as movimentações (não sobrescreve o usuário atual
//   com um login velho).
using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;

namespace AcessoTI.Comum
{
    /// <summary>Movimentação pendente: id do documento + campos (valores .NET) SEM equipamento_id,
    /// dispositivo_uid e registrado_em, que são acrescentados no envio.</summary>
    public class MovimentacaoFila
    {
        public string Id;
        public Dictionary<string, object> Campos = new Dictionary<string, object>();

        public MovimentacaoFila() { }
        public MovimentacaoFila(string id, Dictionary<string, object> campos) { Id = id; Campos = campos; }
    }

    public class ItemFila
    {
        public const string TipoMovimentacao = "movimentacao";
        public const string TipoLocalizacao = "localizacao";

        public string Id;
        public string Tipo = TipoMovimentacao;
        public DateTime CriadoEmUtc;
        /// <summary>Quantas vezes o envio já foi tentado (inclui a tentativa online antes de enfileirar).</summary>
        public int Tentativas;
        public List<MovimentacaoFila> Movimentacoes = new List<MovimentacaoFila>();
        /// <summary>Campos de uso do equipamento (camposUso sem data_atualizacao, que vira REQUEST_TIME) ou null.</summary>
        public Dictionary<string, object> Uso;
        /// <summary>Tipo localização: posição + id do documento de histórico.</summary>
        public Posicao Localizacao;
        public string IdHistorico;

        public string ParaJson()
        {
            Dictionary<string, object> d = new Dictionary<string, object>();
            d["id"] = Id;
            d["tipo"] = Tipo;
            d["criado_em"] = ValorFirestore.FormatarTimestamp(CriadoEmUtc);
            d["criado_em_ticks"] = CriadoEmUtc.Ticks.ToString(CultureInfo.InvariantCulture);
            d["tentativas"] = Tentativas;
            Dictionary<string, object> dados = new Dictionary<string, object>();
            List<object> movs = new List<object>();
            foreach (MovimentacaoFila m in Movimentacoes)
            {
                Dictionary<string, object> x = new Dictionary<string, object>();
                x["id"] = m.Id;
                x["campos"] = ValorFirestore.CodificarCampos(m.Campos);
                movs.Add(x);
            }
            dados["movimentacoes"] = movs;
            if (Uso != null) dados["uso"] = ValorFirestore.CodificarCampos(Uso);
            if (Localizacao != null)
            {
                Dictionary<string, object> l = new Dictionary<string, object>();
                l["id"] = IdHistorico;
                l["campos"] = ValorFirestore.CodificarCampos(LocalizacaoFirestore.Campos(Localizacao));
                dados["localizacao"] = l;
            }
            d["dados"] = dados;
            return Json.Serializar(d);
        }

        /// <summary>null se o conteúdo não tiver a forma esperada.</summary>
        public static ItemFila DeJson(string texto)
        {
            Dictionary<string, object> d = Json.DesserializarObjeto(texto);
            if (d == null) return null;
            ItemFila i = new ItemFila();
            i.Id = Json.Str(d, "id");
            i.Tipo = Json.Str(d, "tipo");
            if (i.Id == null || !ClienteFirestore.IdValido(i.Id) || (i.Tipo != TipoMovimentacao && i.Tipo != TipoLocalizacao)) return null;
            long ticks;
            string t = Json.Str(d, "criado_em_ticks");
            if (t == null || !long.TryParse(t, NumberStyles.None, CultureInfo.InvariantCulture, out ticks)
                || ticks < DateTime.MinValue.Ticks || ticks > DateTime.MaxValue.Ticks) return null;
            i.CriadoEmUtc = new DateTime(ticks, DateTimeKind.Utc);
            double? tent = Json.Num(d, "tentativas");
            i.Tentativas = tent.HasValue && tent.Value >= 0 && tent.Value < 1e6 ? (int)tent.Value : 0;
            Dictionary<string, object> dados = Json.Obj(d, "dados");
            if (dados == null) return null;
            IList movs = Json.Lista(dados, "movimentacoes");
            if (movs == null) return null;
            foreach (object o in movs)
            {
                Dictionary<string, object> m = Json.Obj(o);
                string id = Json.Str(m, "id");
                Dictionary<string, object> campos = Json.Obj(m, "campos");
                if (id == null || !ClienteFirestore.IdValido(id) || campos == null) return null;
                i.Movimentacoes.Add(new MovimentacaoFila(id, ValorFirestore.DecodificarCampos(campos)));
            }
            Dictionary<string, object> uso = Json.Obj(dados, "uso");
            if (uso != null) i.Uso = ValorFirestore.DecodificarCampos(uso);
            Dictionary<string, object> loc = Json.Obj(dados, "localizacao");
            if (loc != null)
            {
                i.IdHistorico = Json.Str(loc, "id");
                Dictionary<string, object> c = ValorFirestore.DecodificarCampos(Json.Obj(loc, "campos"));
                Posicao p = new Posicao();
                object v;
                p.Lat = c.TryGetValue("lat", out v) && v is double ? (double)v : double.NaN;
                p.Lon = c.TryGetValue("lon", out v) && v is double ? (double)v : double.NaN;
                p.PrecisaoM = c.TryGetValue("precisao_m", out v) && v is double ? (double)v : double.NaN;
                p.Fonte = c.TryGetValue("fonte", out v) ? v as string : null;
                if (!c.TryGetValue("quando", out v) || !(v is DateTime)) return null;
                p.QuandoUtc = (DateTime)v;
                if (i.IdHistorico == null || !ClienteFirestore.IdValido(i.IdHistorico) || !p.Valida) return null;
                i.Localizacao = p;
            }
            if (i.Tipo == TipoLocalizacao && i.Localizacao == null) return null;
            return i;
        }
    }

    public class ResultadoDrenagem
    {
        public int Enviados;
        public int Mantidos;
        public int Rejeitados;
        public int Aguardando;          // dispositivo pendente / sem identidade
        public bool Ocupada;            // outro drenador estava trabalhando
        public bool Interrompida;       // parou por rede/servidor/prazo
        public List<string> IdsEnviados = new List<string>();
    }

    /// <summary>O que a drenagem precisa saber do dispositivo, consultado sob demanda.</summary>
    public class ContextoEnvio
    {
        public Func<string> Uid;
        /// <summary>Leitura FRESCA de dispositivos/{uid} (null = não existe). Pode lançar ErroFirestore.</summary>
        public Func<EstadoDispositivo> LerDispositivo;
    }

    public class FilaOffline
    {
        public const int LimiteRejeitados = 500;
        /// <summary>Tamanho máximo de um item da fila (um item real tem poucos KB). Maior → rejeitados, sem ler.</summary>
        public const long TamanhoMaximoItem = 256 * 1024;
        /// <summary>estado_enviado.txt guarda só um número (ticks).</summary>
        public const long TamanhoMaximoEstado = 64;

        /// <summary>Campos de uso que o dispositivo pode alterar no equipamento (firestore.rules camposUso, menos
        /// data_atualizacao, que é sempre REQUEST_TIME). Nunca 'nome' nem 'device_uid'.</summary>
        public static readonly string[] CamposUso = new string[] { "status", "usuario_atual", "setor_atual", "data_ultima_ativacao", "mac_address" };

        /// <summary>camposMovDispositivo() das regras, menos os 3 que a fila injeta.</summary>
        public static readonly string[] CamposMovimentacao = new string[]
        {
            "equipamento_nome", "usuario_nome", "usuario_setor", "nome_pc", "mac_address", "acao", "timestamp", "origem", "observacoes"
        };

        public static readonly string[] AcoesDispositivo = new string[] { "login", "logoff", "login_offline", "bypass", "auto_logoff" };

        private readonly string _pasta;
        private readonly int _limite;
        private readonly string _nomeMutex;

        public FilaOffline(string pasta, int limite)
            : this(pasta, limite, Config.MutexFila) { }

        public FilaOffline(string pasta, int limite, string nomeMutex)
        {
            _pasta = pasta;
            _limite = limite > 0 ? limite : Config.LimiteFila;
            _nomeMutex = nomeMutex;
        }

        public string Pasta { get { return _pasta; } }
        public string PastaRejeitados { get { return Path.Combine(_pasta, "rejeitados"); } }
        private string ArquivoEstado { get { return Path.Combine(_pasta, "estado_enviado.txt"); } }

        public static string NovoId(DateTime criadoEmUtc, string tipo)
        {
            return criadoEmUtc.Ticks.ToString("D19", CultureInfo.InvariantCulture) + "_" +
                   (tipo == ItemFila.TipoLocalizacao ? "l" : "m") + "_" + Guid.NewGuid().ToString("N");
        }

        // ---------------- montagem do commit (no envio) ----------------

        private static void Validar(Dictionary<string, object> campos, string[] permitidos, string oque)
        {
            foreach (string k in campos.Keys)
                if (Array.IndexOf(permitidos, k) < 0) throw new ArgumentException(oque + ": campo não permitido '" + k + "'");
        }

        private static void Texto(Dictionary<string, object> c, string campo, int max, bool obrigatorio)
        {
            object v;
            if (!c.TryGetValue(campo, out v)) { if (obrigatorio) throw new ArgumentException("falta " + campo); return; }
            string s = v as string;
            if (s == null || s.Length > max) throw new ArgumentException("campo inválido: " + campo);
        }

        /// <summary>Monta os writes do commit para um dispositivo aprovado (uid + equipamento vinculado).
        /// Lança ArgumentException se os dados não casam com as regras (item vai para rejeitados).</summary>
        public static List<object> MontarWrites(ItemFila item, string uid, string equipamentoId, bool incluirUso)
        {
            if (!ClienteFirestore.IdValido(uid)) throw new ArgumentException("uid inválido");
            List<object> w = new List<object>();
            if (item.Tipo == ItemFila.TipoLocalizacao)
            {
                if (item.Localizacao == null || !item.Localizacao.Valida || !ClienteFirestore.IdValido(item.IdHistorico) || item.IdHistorico == "atual")
                    throw new ArgumentException("localização inválida");
                Dictionary<string, object> c = LocalizacaoFirestore.Campos(item.Localizacao);
                w.Add(ClienteFirestore.WriteCriar("dispositivos/" + uid + "/localizacoes/" + item.IdHistorico, c));
                w.Add(ClienteFirestore.WriteAtualizar("dispositivos/" + uid + "/localizacoes/atual", c, false, true));
                return w;
            }
            if (!ClienteFirestore.IdValido(equipamentoId) || equipamentoId.Length > 64) throw new ArgumentException("equipamento_id inválido");
            if (incluirUso && item.Uso != null && item.Uso.Count > 0)
            {
                Validar(item.Uso, CamposUso, "uso");
                object st;
                if (item.Uso.TryGetValue("status", out st) && (string)(st as string) != "Em Uso" && (st as string) != "Em Estoque")
                    throw new ArgumentException("status inválido");
                Texto(item.Uso, "usuario_atual", 100, false);
                Texto(item.Uso, "setor_atual", 100, false);
                Texto(item.Uso, "mac_address", 64, false);
                Dictionary<string, object> u = new Dictionary<string, object>(item.Uso);
                u["data_atualizacao"] = HoraServidor.Valor;
                w.Add(ClienteFirestore.WriteAtualizar("equipamentos/" + equipamentoId, u, true, false));
            }
            foreach (MovimentacaoFila m in item.Movimentacoes)
            {
                if (!ClienteFirestore.IdValido(m.Id) || m.Id.Length > 64) throw new ArgumentException("id de movimentação inválido");
                Validar(m.Campos, CamposMovimentacao, "movimentação");
                Texto(m.Campos, "acao", 40, true);
                if (Array.IndexOf(AcoesDispositivo, (string)m.Campos["acao"]) < 0) throw new ArgumentException("acao inválida");
                object ts;
                if (!m.Campos.TryGetValue("timestamp", out ts) || !(ts is DateTime)) throw new ArgumentException("timestamp inválido");
                Texto(m.Campos, "usuario_nome", 100, false);
                Texto(m.Campos, "usuario_setor", 100, false);
                Texto(m.Campos, "nome_pc", 80, false);
                Texto(m.Campos, "mac_address", 64, false);
                Texto(m.Campos, "origem", 40, false);
                Texto(m.Campos, "observacoes", 500, false);
                Texto(m.Campos, "equipamento_nome", 120, false);
                Dictionary<string, object> c = new Dictionary<string, object>(m.Campos);
                c["equipamento_id"] = equipamentoId;
                c["dispositivo_uid"] = uid;
                c["registrado_em"] = HoraServidor.Valor;
                w.Add(ClienteFirestore.WriteCriar("movimentacoes/" + m.Id, c));
            }
            if (w.Count == 0) throw new ArgumentException("item vazio");
            return w;
        }

        // ---------------- gravação / leitura ----------------

        /// <summary>Grava o item (atômico) e aplica o limite. Devolve o id. Lança IOException se o disco falhar.</summary>
        public string Enfileirar(ItemFila item)
        {
            if (item.CriadoEmUtc == default(DateTime)) item.CriadoEmUtc = DateTime.UtcNow;
            if (string.IsNullOrEmpty(item.Id)) item.Id = NovoId(item.CriadoEmUtc, item.Tipo);
            if (!ClienteFirestore.IdValido(item.Id)) throw new ArgumentException("id de item inválido");
            Directory.CreateDirectory(_pasta);
            if (!Arquivos.PastaSegura(_pasta)) throw new IOException("pasta da fila é um link/junction; recusado");
            AplicarLimite(1);
            Arquivos.GravarTextoAtomico(Caminho(item.Id), item.ParaJson());
            return item.Id;
        }

        private string Caminho(string id) { return Path.Combine(_pasta, id + ".json"); }

        private List<string> ArquivosOrdenados()
        {
            List<string> l = new List<string>();
            if (!Directory.Exists(_pasta)) return l;
            if (!Arquivos.PastaSegura(_pasta))
            {
                Log.Erro("Fila: a pasta é um link/junction (possível ataque). Fila ignorada.");
                return l;
            }
            foreach (string f in Directory.GetFiles(_pasta, "*.json"))
            {
                if (!Arquivos.ArquivoComum(f)) continue;
                long tam = Arquivos.Tamanho(f);
                if (tam > TamanhoMaximoItem)
                {
                    // A pasta é gravável por usuários: um arquivo gigante não pode ser lido para a memória do serviço.
                    Log.Aviso("Fila: item " + Path.GetFileName(f) + " com " + tam + " bytes (> " + TamanhoMaximoItem + ") → rejeitados sem ler");
                    Rejeitar(f);
                    continue;
                }
                if (tam < 0) continue; // sumiu entre a listagem e a consulta
                l.Add(f);
            }
            l.Sort(StringComparer.Ordinal); // nome começa com ticks → ordem cronológica
            return l;
        }

        public int Contar() { return ArquivosOrdenados().Count; }

        public bool Contem(string id) { return File.Exists(Caminho(id)); }

        public bool Rejeitado(string id) { return File.Exists(Path.Combine(PastaRejeitados, id + ".json")); }

        public List<ItemFila> Listar()
        {
            List<ItemFila> r = new List<ItemFila>();
            foreach (string f in ArquivosOrdenados())
            {
                try
                {
                    string txt = Arquivos.LerTexto(f, TamanhoMaximoItem);
                    ItemFila i = txt == null ? null : ItemFila.DeJson(txt);
                    if (i != null) r.Add(i);
                }
                catch (IOException) { }
            }
            return r;
        }

        private void AplicarLimite(int vagas)
        {
            try
            {
                List<string> arqs = ArquivosOrdenados();
                int excesso = arqs.Count + vagas - _limite;
                if (excesso <= 0) return;
                foreach (string f in arqs.ToArray())
                {
                    if (excesso <= 0) break;
                    if (Path.GetFileName(f).IndexOf("_l_", StringComparison.Ordinal) == 19)
                    {
                        if (Apagar(f)) { excesso--; arqs.Remove(f); }
                    }
                }
                foreach (string f in arqs)
                {
                    if (excesso <= 0) break;
                    if (Apagar(f)) excesso--;
                }
                Log.Aviso("Fila: limite de " + _limite + " itens atingido; itens antigos descartados");
            }
            catch (Exception ex) { Log.Erro("Fila: falha ao aplicar limite", ex); }
        }

        private static bool Apagar(string f)
        {
            try { File.Delete(f); return true; } catch { return false; }
        }

        public DateTime? EstadoEnviadoEm()
        {
            try
            {
                if (!File.Exists(ArquivoEstado)) return null;
                long t;
                string txt = Arquivos.LerTexto(ArquivoEstado, TamanhoMaximoEstado);
                if (txt == null) { Log.Aviso("Fila: estado_enviado grande demais; ignorado"); return null; }
                if (long.TryParse(txt.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out t)
                    && t >= DateTime.MinValue.Ticks && t <= DateTime.MaxValue.Ticks)
                    return new DateTime(t, DateTimeKind.Utc);
            }
            catch { }
            return null;
        }

        /// <summary>Registra que o uso do equipamento vigente em quandoUtc já está no servidor (só avança).</summary>
        public void RegistrarEstadoEnviado(DateTime quandoUtc)
        {
            try
            {
                DateTime? atual = EstadoEnviadoEm();
                if (atual.HasValue && atual.Value >= quandoUtc) return;
                Arquivos.GravarTextoAtomico(ArquivoEstado, quandoUtc.Ticks.ToString(CultureInfo.InvariantCulture));
            }
            catch (Exception ex) { Log.Aviso("Fila: não gravou estado_enviado (" + ex.GetType().Name + ")"); }
        }

        // ---------------- drenagem ----------------

        public ResultadoDrenagem Drenar(ClienteFirestore fs, ContextoEnvio ctx, DateTime? prazoUtc)
        {
            return Drenar(fs, ctx, prazoUtc, null);
        }

        /// <summary>Envia os itens em ordem (mais antigo primeiro). prazoUtc (opcional): não começa item novo depois dele.
        /// somenteId != null: envia só esse item (ex.: bypass com 4 s de prazo).</summary>
        public ResultadoDrenagem Drenar(ClienteFirestore fs, ContextoEnvio ctx, DateTime? prazoUtc, string somenteId)
        {
            return Drenar(fs, ctx, prazoUtc, somenteId, false);
        }

        /// <summary>
        /// ignorarTrava=true: drena SEM o mutex Global\AcessoTI_Fila. Uso exclusivo do agente quando o mutex
        /// fica ocupado por muito tempo (um usuário comum pode abrir e segurar o mutex = DoS da fila).
        /// Seguro contra duplicata: o id do documento é fixo e o reenvio cai em 409 ou no GET de conferência.
        /// </summary>
        public ResultadoDrenagem Drenar(ClienteFirestore fs, ContextoEnvio ctx, DateTime? prazoUtc, string somenteId, bool ignorarTrava)
        {
            ResultadoDrenagem res = new ResultadoDrenagem();
            if (ignorarTrava) Log.Aviso("Fila: drenando SEM a trava " + _nomeMutex + " (ocupada há muito tempo; possível retenção indevida)");
            using (Trava t = ignorarTrava ? null : Trava.Adquirir(_nomeMutex, 0))
            {
                if (t != null && !t.Adquirida) { res.Ocupada = true; return res; }
                LimparTemporarios();
                List<string> arqs = ArquivosOrdenados();
                if (arqs.Count == 0) return res;

                List<KeyValuePair<string, ItemFila>> itens = new List<KeyValuePair<string, ItemFila>>();
                foreach (string f in arqs)
                {
                    ItemFila i = null;
                    try
                    {
                        string txt = Arquivos.LerTexto(f, TamanhoMaximoItem); // null = cresceu além do limite
                        i = txt == null ? null : ItemFila.DeJson(txt);
                    }
                    catch (FileNotFoundException) { continue; }
                    catch (IOException) { res.Mantidos++; continue; }
                    if (i == null)
                    {
                        Log.Aviso("Fila: item ilegível " + Path.GetFileName(f) + " → rejeitados");
                        Rejeitar(f);
                        res.Rejeitados++;
                        continue;
                    }
                    if (somenteId != null && i.Id != somenteId) continue;
                    itens.Add(new KeyValuePair<string, ItemFila>(f, i));
                }
                if (itens.Count == 0) return res;

                string idUsoMaisNovo = null;
                foreach (string f in arqs)
                {
                    // mais novo entre TODOS os itens (não só os filtrados por somenteId)
                    ItemFila i = null;
                    try { string txt = Arquivos.LerTexto(f, TamanhoMaximoItem); if (txt != null) i = ItemFila.DeJson(txt); } catch { }
                    if (i != null && i.Uso != null) idUsoMaisNovo = i.Id;
                }
                DateTime? usoServidor = EstadoEnviadoEm();

                string uid = ctx != null && ctx.Uid != null ? ctx.Uid() : null;
                if (uid == null) { res.Aguardando = itens.Count; return res; }

                // Uma leitura do dispositivo por drenagem: status e equipamento atuais.
                EstadoDispositivo disp;
                try
                {
                    disp = ctx.LerDispositivo != null ? ctx.LerDispositivo() : null;
                }
                catch (ErroFirestore e)
                {
                    Log.Aviso("Fila: não leu o dispositivo (" + e.Message + "); mantendo");
                    res.Mantidos = itens.Count;
                    res.Interrompida = true;
                    return res;
                }
                if (disp != null && disp.StatusAprovacao == EstadoDispositivo.Revogado)
                {
                    foreach (KeyValuePair<string, ItemFila> kv in itens) { Rejeitar(kv.Key); res.Rejeitados++; }
                    Log.Aviso("Fila: dispositivo revogado → " + itens.Count + " itens para rejeitados");
                    return res;
                }
                if (disp == null || !disp.EstaAprovado)
                {
                    res.Aguardando = itens.Count; // pendente (ou ainda não registrado): mantém sem gastar escrita
                    return res;
                }

                foreach (KeyValuePair<string, ItemFila> kv in itens)
                {
                    if (prazoUtc.HasValue && DateTime.UtcNow > prazoUtc.Value) { res.Interrompida = true; break; }
                    string arq = kv.Key;
                    ItemFila item = kv.Value;
                    bool incluirUso = item.Uso != null && item.Id == idUsoMaisNovo &&
                                      (!usoServidor.HasValue || item.CriadoEmUtc >= usoServidor.Value);
                    List<object> writes;
                    try { writes = MontarWrites(item, uid, disp.EquipamentoId, incluirUso); }
                    catch (ArgumentException e)
                    {
                        Log.Aviso("Fila: " + item.Id + " não casa com as regras (" + e.Message + ") → rejeitados");
                        Rejeitar(arq);
                        res.Rejeitados++;
                        continue;
                    }

                    int tentativasAntes = item.Tentativas;
                    if (!Incrementar(arq, item)) { continue; } // sumiu (outro processo enviou/descartou)

                    try
                    {
                        fs.Commit(writes);
                        Concluir(arq, item, incluirUso, res);
                    }
                    catch (ErroFirestore e)
                    {
                        if (e.Tipo == TipoErro.JaExiste)
                        {
                            Concluir(arq, item, incluirUso, res); // reenvio de algo que já entrou
                        }
                        else if (e.Tipo == TipoErro.Rede || e.Tipo == TipoErro.NaoAutorizado || e.Tipo == TipoErro.Servidor)
                        {
                            res.Mantidos++;
                            res.Interrompida = true;
                            break;
                        }
                        else if (e.Tipo == TipoErro.Negado)
                        {
                            if (tentativasAntes > 0 && JaGravado(fs, item, uid))
                            {
                                Log.Info("Fila: " + item.Id + " já estava gravado (reenvio) → sucesso");
                                Concluir(arq, item, incluirUso, res);
                                continue;
                            }
                            EstadoDispositivo agora = null;
                            try { agora = ctx.LerDispositivo(); }
                            catch (ErroFirestore) { res.Mantidos++; res.Interrompida = true; break; }
                            if (agora == null || (agora.StatusAprovacao == EstadoDispositivo.Pendente))
                            {
                                res.Mantidos++;
                                res.Interrompida = true;
                                break;
                            }
                            Log.Aviso("Fila: " + item.Id + " negado (403) com dispositivo " + agora.StatusAprovacao + " → rejeitados");
                            Rejeitar(arq);
                            res.Rejeitados++;
                            if (!agora.EstaAprovado) break;
                            disp = agora;
                        }
                        else
                        {
                            Log.Aviso("Fila: " + item.Id + " recusado (" + e.Message + ") → rejeitados");
                            Rejeitar(arq);
                            res.Rejeitados++;
                        }
                    }
                }
            }
            if (res.Enviados > 0 || res.Rejeitados > 0)
                Log.Info("Fila: enviados " + res.Enviados + ", rejeitados " + res.Rejeitados + ", mantidos " + res.Mantidos +
                         ", aguardando " + res.Aguardando);
            return res;
        }

        /// <summary>Reenvio negado: confere se TODAS as movimentações do item já existem gravadas por este uid.
        /// Localização não pode ser lida pelo dispositivo (LGPD): um histórico já tentado e negado é tratado
        /// como já gravado (o reenvio de create vira update, que a regra nega).</summary>
        private static bool JaGravado(ClienteFirestore fs, ItemFila item, string uid)
        {
            if (item.Tipo == ItemFila.TipoLocalizacao) return true;
            if (item.Movimentacoes.Count == 0) return false;
            foreach (MovimentacaoFila m in item.Movimentacoes)
            {
                try
                {
                    Documento d = fs.Get("movimentacoes/" + m.Id);
                    if (d == null || d.Texto("dispositivo_uid") != uid) return false;
                }
                catch (ErroFirestore) { return false; }
            }
            return true;
        }

        private void Concluir(string arq, ItemFila item, bool incluiuUso, ResultadoDrenagem res)
        {
            if (incluiuUso) RegistrarEstadoEnviado(item.CriadoEmUtc);
            Apagar(arq);
            res.Enviados++;
            res.IdsEnviados.Add(item.Id);
        }

        /// <summary>Persiste tentativas+1 ANTES de enviar (se a resposta se perder, o próximo envio sabe que já tentou).</summary>
        private bool Incrementar(string arq, ItemFila item)
        {
            try
            {
                if (!File.Exists(arq)) return false;
                item.Tentativas++;
                Arquivos.GravarTextoAtomico(arq, item.ParaJson());
                return true;
            }
            catch (Exception ex)
            {
                Log.Aviso("Fila: não atualizou tentativas (" + ex.GetType().Name + ")");
                return File.Exists(arq);
            }
        }

        private void Rejeitar(string arq)
        {
            try
            {
                Directory.CreateDirectory(PastaRejeitados);
                if (!Arquivos.PastaSegura(PastaRejeitados)) { Log.Erro("Fila: 'rejeitados' é link/junction; item apagado."); Apagar(arq); return; }
                string destino = Path.Combine(PastaRejeitados, Path.GetFileName(arq));
                if (File.Exists(destino)) File.Delete(destino);
                File.Move(arq, destino);
                string[] rej = Directory.GetFiles(PastaRejeitados, "*.json");
                if (rej.Length > LimiteRejeitados)
                {
                    Array.Sort(rej, StringComparer.Ordinal);
                    for (int i = 0; i < rej.Length - LimiteRejeitados; i++) Apagar(rej[i]);
                }
            }
            catch (Exception ex)
            {
                Log.Aviso("Fila: não moveu para rejeitados (" + ex.GetType().Name + "); apagando");
                Apagar(arq);
            }
        }

        private void LimparTemporarios()
        {
            try
            {
                foreach (string f in Directory.GetFiles(_pasta, "*.tmp-*"))
                {
                    try
                    {
                        if (DateTime.UtcNow - File.GetLastWriteTimeUtc(f) > TimeSpan.FromHours(1)) File.Delete(f);
                    }
                    catch { }
                }
            }
            catch { }
        }
    }
}
