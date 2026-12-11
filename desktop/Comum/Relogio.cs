// Relógio corrigido pelo servidor (contrato §2: movimentações com timestamp > agora+5 min são rejeitadas).
// O offset é aprendido do header HTTP "Date" das respostas do Google (só hosts *.googleapis.com, só https)
// e pode ser persistido pelo agente (SYSTEM) num arquivo que o quiosque (usuário comum) só lê.
// Agendamento (intervalos) continua no relógio local; o relógio corrigido é só para timestamps gravados.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;

namespace AcessoTI.Comum
{
    public class Relogio
    {
        /// <summary>Diferença mínima para trocar o offset (o header Date tem resolução de 1 s).</summary>
        public static readonly TimeSpan Tolerancia = TimeSpan.FromSeconds(2);
        /// <summary>Offset maior que isso é tratado como dado inválido (não como relógio errado).</summary>
        public static readonly TimeSpan OffsetMaximo = TimeSpan.FromDays(366 * 30);
        /// <summary>Offset salvo vale por este tempo (relógio local pode ter sido acertado depois).</summary>
        public static readonly TimeSpan ValidadeArquivo = TimeSpan.FromDays(7);

        /// <summary>Instância do processo (quiosque e agente).</summary>
        public static readonly Relogio Global = new Relogio(null);

        private readonly Func<DateTime> _localUtc;
        private readonly object _trava = new object();
        private TimeSpan _offset = TimeSpan.Zero;
        private bool _sincronizado;
        private DateTime _aprendidoEmLocal;

        public Relogio(Func<DateTime> relogioLocalUtc)
        {
            _localUtc = relogioLocalUtc ?? delegate() { return DateTime.UtcNow; };
        }

        public TimeSpan Offset { get { lock (_trava) return _offset; } }
        /// <summary>true se o offset veio de uma resposta do servidor (nesta execução ou do arquivo).</summary>
        public bool Sincronizado { get { lock (_trava) return _sincronizado; } }

        /// <summary>Hora UTC corrigida (relógio local + offset).</summary>
        public DateTime AgoraUtc()
        {
            TimeSpan o;
            lock (_trava) o = _offset;
            return DateTime.SpecifyKind(_localUtc() + o, DateTimeKind.Utc);
        }

        /// <summary>Corrige um instante medido pelo relógio local (ex.: timestamp do GPS do Windows).</summary>
        public DateTime Corrigir(DateTime localUtc)
        {
            TimeSpan o;
            lock (_trava) o = _offset;
            DateTime u = localUtc.Kind == DateTimeKind.Local ? localUtc.ToUniversalTime() : localUtc;
            return DateTime.SpecifyKind(u + o, DateTimeKind.Utc);
        }

        /// <summary>Aprende o offset a partir da hora do servidor. false se o valor for absurdo.</summary>
        public bool Aprender(DateTime servidorUtc)
        {
            DateTime local = _localUtc();
            TimeSpan dif = servidorUtc - local;
            if (dif > OffsetMaximo || dif < -OffsetMaximo) return false;
            lock (_trava)
            {
                TimeSpan delta = dif - _offset;
                if (!_sincronizado || delta > Tolerancia || delta < -Tolerancia)
                {
                    if (delta > TimeSpan.FromMinutes(1) || delta < TimeSpan.FromMinutes(-1))
                        Log.Info("Relógio: offset do servidor " + Math.Round(dif.TotalSeconds) + " s");
                    _offset = dif;
                }
                _sincronizado = true;
                _aprendidoEmLocal = local;
            }
            return true;
        }

        /// <summary>Header HTTP Date (RFC 1123, ex. "Sun, 16 Nov 2026 12:00:00 GMT") → UTC. null se inválido.</summary>
        public static DateTime? LerDataHttp(string valor)
        {
            if (string.IsNullOrEmpty(valor) || valor.Length > 64) return null;
            DateTime dt;
            if (DateTime.TryParseExact(valor.Trim(), "r", CultureInfo.InvariantCulture,
                DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out dt))
                return DateTime.SpecifyKind(dt, DateTimeKind.Utc);
            return null;
        }

        /// <summary>Só aprende de respostas https de *.googleapis.com.</summary>
        public static bool HostConfiavel(string url)
        {
            Uri u;
            if (string.IsNullOrEmpty(url) || !Uri.TryCreate(url, UriKind.Absolute, out u)) return false;
            if (u.Scheme != Uri.UriSchemeHttps) return false;
            string h = u.Host.ToLowerInvariant();
            return h == "googleapis.com" || h.EndsWith(".googleapis.com", StringComparison.Ordinal);
        }

        // ---------------- persistência (agente grava, quiosque lê) ----------------

        public void Salvar(string arquivo)
        {
            try
            {
                Dictionary<string, object> d = new Dictionary<string, object>();
                lock (_trava)
                {
                    if (!_sincronizado) return;
                    d["offset_ms"] = (long)_offset.TotalMilliseconds;
                    d["aprendido_em"] = ValorFirestore.FormatarTimestamp(_aprendidoEmLocal);
                }
                Arquivos.GravarTextoAtomico(arquivo, Json.Serializar(d));
            }
            catch (Exception ex) { Log.Aviso("Relógio: não salvou (" + ex.GetType().Name + ")"); }
        }

        /// <summary>Carrega o offset salvo, se ainda não sincronizou nesta execução e o arquivo for recente.</summary>
        public bool Carregar(string arquivo)
        {
            try
            {
                if (Sincronizado || !File.Exists(arquivo)) return false;
                string txt = Arquivos.LerTexto(arquivo, 4096);
                if (txt == null) return false;
                Dictionary<string, object> d = Json.DesserializarObjeto(txt);
                double? ms = Json.Num(d, "offset_ms");
                string quando = Json.Str(d, "aprendido_em");
                DateTime q;
                if (!ms.HasValue || quando == null || !DateTime.TryParse(quando, CultureInfo.InvariantCulture,
                    DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out q)) return false;
                TimeSpan o = TimeSpan.FromMilliseconds(ms.Value);
                if (o > OffsetMaximo || o < -OffsetMaximo) return false;
                TimeSpan idade = _localUtc() - q;
                if (idade > ValidadeArquivo || idade < -TimeSpan.FromDays(1)) return false;
                lock (_trava)
                {
                    if (_sincronizado) return false;
                    _offset = o;
                    _sincronizado = true;
                    _aprendidoEmLocal = q;
                }
                return true;
            }
            catch { return false; }
        }
    }

    /// <summary>IHttp que repassa a outro e ensina o relógio com o header Date das respostas do Google.</summary>
    public class HttpComRelogio : IHttp
    {
        private readonly IHttp _interno;
        private readonly Relogio _relogio;

        public HttpComRelogio(IHttp interno, Relogio relogio)
        {
            _interno = interno;
            _relogio = relogio;
        }

        public Resposta Enviar(Requisicao req)
        {
            Resposta r = _interno.Enviar(req);
            try
            {
                if (r != null && r.Status != 0 && r.DataServidorUtc.HasValue && req != null && Relogio.HostConfiavel(req.Url))
                    _relogio.Aprender(r.DataServidorUtc.Value);
            }
            catch { }
            return r;
        }
    }
}
