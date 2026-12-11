// Atualizador (contrato §3): lê configuracoes/versao_quiosque e versao_agente. Se a versão publicada for MAIOR
// que a instalada, baixa (só https, ≤50 MB, com timeout), confere o cabeçalho MZ, o SHA-256 e a ASSINATURA RSA
// (chave_publica.xml na pasta do exe; sem chave → não atualiza e loga). A troca renomeia o exe em uso para .old
// (apagando o .old anterior) e grava o novo. Nunca executa o arquivo baixado; nunca usa cmd/bat com dados externos.
using System;
using System.IO;
using System.Net;
using AcessoTI.Comum;

namespace AcessoTI.Agente
{
    public class ConfigAtualizacao
    {
        public string Versao;
        public string UrlDownload;
        public string Sha256Hex;
        public string AssinaturaBase64;

        /// <summary>Lê o documento configuracoes/versao_* (campos do contrato §2). null se inútil.</summary>
        public static ConfigAtualizacao De(Documento d)
        {
            if (d == null) return null;
            ConfigAtualizacao c = new ConfigAtualizacao();
            c.Versao = d.Texto("versao");
            c.UrlDownload = d.Texto("url_download");
            c.Sha256Hex = d.Texto("sha256");
            c.AssinaturaBase64 = d.Texto("assinatura");
            if (string.IsNullOrEmpty(c.Versao)) return null;
            return c;
        }
    }

    public class ResultadoDownload
    {
        public byte[] Dados;
        public int Status;      // HTTP; 0 = rede
        public string Erro;
        public bool Ok { get { return Status >= 200 && Status < 300 && Dados != null; } }
    }

    /// <summary>Download binário grande (abstraído para teste). Só https.</summary>
    public interface IBaixador
    {
        ResultadoDownload Baixar(string url, long maxBytes, int timeoutMs);
    }

    /// <summary>HttpWebRequest próprio (o HttpReal limita a 4 MB e é para JSON). Só https, sem redirect, com teto de bytes.</summary>
    public class BaixadorHttps : IBaixador
    {
        public ResultadoDownload Baixar(string url, long maxBytes, int timeoutMs)
        {
            ResultadoDownload r = new ResultadoDownload();
            if (string.IsNullOrEmpty(url) || !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                r.Erro = "url não https";
                return r;
            }
            HttpWebResponse resp = null;
            try
            {
                HttpWebRequest w = (HttpWebRequest)WebRequest.Create(url);
                w.Method = "GET";
                w.Timeout = timeoutMs;
                w.ReadWriteTimeout = timeoutMs;
                w.AllowAutoRedirect = false;   // não segue redirect para http ou outro host
                w.KeepAlive = false;
                w.UserAgent = "AcessoTI-Agente";
                resp = (HttpWebResponse)w.GetResponse();
                r.Status = (int)resp.StatusCode;
                if (resp.ContentLength > maxBytes) { r.Erro = "Content-Length " + resp.ContentLength + " > " + maxBytes; return r; }
                using (Stream s = resp.GetResponseStream())
                using (MemoryStream ms = new MemoryStream())
                {
                    byte[] buf = new byte[65536];
                    int n;
                    while ((n = s.Read(buf, 0, buf.Length)) > 0)
                    {
                        ms.Write(buf, 0, n);
                        if (ms.Length > maxBytes) { r.Dados = null; r.Erro = "excedeu " + maxBytes + " bytes"; return r; }
                    }
                    if (r.Status >= 200 && r.Status < 300) r.Dados = ms.ToArray();
                }
                return r;
            }
            catch (WebException ex)
            {
                HttpWebResponse hr = ex.Response as HttpWebResponse;
                r.Status = hr != null ? (int)hr.StatusCode : 0;
                r.Erro = ex.Status.ToString();
                if (hr != null) try { hr.Close(); } catch { }
                return r;
            }
            catch (Exception ex) { r.Status = 0; r.Erro = ex.GetType().Name + ": " + ex.Message; return r; }
            finally { if (resp != null) try { resp.Close(); } catch { } }
        }
    }

    public enum ResultadoAtualizar
    {
        SemNovidade,     // versão publicada não é maior
        ConfigInvalida,  // doc ausente/campos faltando/url inválida
        SemChave,        // chave_publica.xml ausente → não atualiza (contrato)
        FalhaDownload,
        FalhaVerificacao, // MZ, SHA-256 ou assinatura
        FalhaTroca,
        Atualizado        // exe trocado; o chamador decide reiniciar (agente sai com código 1)
    }

    public class Atualizador
    {
        public const long TamanhoMaximo = 50L * 1024 * 1024;
        public const string SufixoOld = ".old";

        private readonly IBaixador _baixador;
        private readonly string _chavePublicaXml;   // null = sem chave
        private readonly long _maxBytes;
        private readonly int _timeoutMs;

        public Atualizador(IBaixador baixador, string chavePublicaXml, long maxBytes, int timeoutMs)
        {
            _baixador = baixador;
            _chavePublicaXml = chavePublicaXml;
            _maxBytes = maxBytes > 0 ? maxBytes : TamanhoMaximo;
            _timeoutMs = timeoutMs > 0 ? timeoutMs : 120000;
        }

        /// <summary>Lê chave_publica.xml (null se não existir/ilegível). Validação leve: precisa conter &lt;RSAKeyValue&gt;.</summary>
        public static string LerChavePublica(string caminho)
        {
            try
            {
                if (string.IsNullOrEmpty(caminho) || !File.Exists(caminho)) return null;
                string xml = Arquivos.LerTexto(caminho, 64 * 1024);
                if (xml != null && xml.IndexOf("<RSAKeyValue", StringComparison.OrdinalIgnoreCase) >= 0) return xml;
                return null;
            }
            catch { return null; }
        }

        /// <summary>Apaga .old antigos na pasta (chamar no início). Nunca lança.</summary>
        public static void LimparOld(string pasta)
        {
            try
            {
                if (string.IsNullOrEmpty(pasta) || !Directory.Exists(pasta)) return;
                foreach (string f in Directory.GetFiles(pasta, "*" + SufixoOld))
                {
                    try { File.Delete(f); } catch (Exception ex) { Log.Aviso("Atualizador: não apagou " + Path.GetFileName(f) + " (" + ex.GetType().Name + ")"); }
                }
            }
            catch { }
        }

        /// <summary>
        /// Avalia e, se for o caso, baixa/verifica/troca o exe alvo. Não executa nada do que baixou.
        /// versaoAtual = versão instalada; caminhoExe = exe a substituir.
        /// </summary>
        public ResultadoAtualizar Atualizar(ConfigAtualizacao cfg, string versaoAtual, string caminhoExe)
        {
            if (cfg == null || string.IsNullOrEmpty(cfg.Versao)) return ResultadoAtualizar.ConfigInvalida;
            if (!Versao.FormatoValido(cfg.Versao)) { Log.Aviso("Atualizador: versão publicada com formato inválido"); return ResultadoAtualizar.ConfigInvalida; }
            if (!Versao.Maior(cfg.Versao, versaoAtual)) return ResultadoAtualizar.SemNovidade;

            if (string.IsNullOrEmpty(cfg.UrlDownload) || !cfg.UrlDownload.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                Log.Aviso("Atualizador: url_download ausente ou não https; ignorando");
                return ResultadoAtualizar.ConfigInvalida;
            }
            if (string.IsNullOrEmpty(cfg.Sha256Hex) || string.IsNullOrEmpty(cfg.AssinaturaBase64))
            {
                Log.Aviso("Atualizador: sha256/assinatura ausentes; ignorando");
                return ResultadoAtualizar.ConfigInvalida;
            }
            if (_chavePublicaXml == null)
            {
                Log.Aviso("Atualizador: sem chave_publica.xml na pasta do programa; atualização NÃO aplicada (" +
                    cfg.Versao + ")");
                return ResultadoAtualizar.SemChave;
            }

            Log.Info("Atualizador: nova versão " + cfg.Versao + " (instalada " + (versaoAtual ?? "?") + "); baixando");
            ResultadoDownload d = _baixador.Baixar(cfg.UrlDownload, _maxBytes, _timeoutMs);
            if (!d.Ok || d.Dados == null || d.Dados.Length == 0)
            {
                Log.Aviso("Atualizador: download falhou (HTTP " + d.Status + (d.Erro != null ? ", " + d.Erro : "") + ")");
                return ResultadoAtualizar.FalhaDownload;
            }
            byte[] bytes = d.Dados;

            if (bytes.Length < 2 || bytes[0] != (byte)'M' || bytes[1] != (byte)'Z')
            {
                Log.Aviso("Atualizador: arquivo baixado não é executável (sem MZ); descartado");
                return ResultadoAtualizar.FalhaVerificacao;
            }
            string sha = Assinatura.Sha256Hex(bytes);
            if (!Assinatura.HexIgual(sha, cfg.Sha256Hex))
            {
                Log.Aviso("Atualizador: SHA-256 não confere; descartado");
                return ResultadoAtualizar.FalhaVerificacao;
            }
            if (!Assinatura.VerificarBase64(bytes, cfg.AssinaturaBase64, _chavePublicaXml))
            {
                Log.Aviso("Atualizador: assinatura RSA inválida; descartado");
                return ResultadoAtualizar.FalhaVerificacao;
            }

            try
            {
                Trocar(caminhoExe, bytes);
                Log.Info("Atualizador: " + Path.GetFileName(caminhoExe) + " atualizado para " + cfg.Versao);
                return ResultadoAtualizar.Atualizado;
            }
            catch (Exception ex)
            {
                Log.Erro("Atualizador: falha ao trocar o executável", ex);
                return ResultadoAtualizar.FalhaTroca;
            }
        }

        /// <summary>Renomeia o exe em uso para .old (apagando o .old anterior) e grava o novo no lugar.</summary>
        public static void Trocar(string caminhoExe, byte[] novo)
        {
            if (string.IsNullOrEmpty(caminhoExe)) throw new ArgumentException("caminho do exe vazio");
            string old = caminhoExe + SufixoOld;
            if (File.Exists(old))
            {
                try { File.Delete(old); }
                catch (Exception ex) { throw new IOException("não apagou o .old anterior: " + ex.Message, ex); }
            }
            if (File.Exists(caminhoExe))
            {
                // Um exe em execução no Windows pode ser renomeado (move), mas não sobrescrito/apagado.
                File.Move(caminhoExe, old);
            }
            try
            {
                Arquivos.GravarAtomico(caminhoExe, novo);
            }
            catch
            {
                // Falhou ao gravar o novo: devolve o antigo para não deixar a máquina sem o exe.
                try { if (!File.Exists(caminhoExe) && File.Exists(old)) File.Move(old, caminhoExe); } catch { }
                throw;
            }
        }
    }
}
