// Localização (dado sensível — LGPD). Contrato §2 "localizacoes" e §3 "Localização".
// - GeoCoordinateWatcher (System.Device.dll) carregado por REFLEXÃO: o mono daqui não tem a DLL e
//   máquinas sem o serviço de localização simplesmente ficam sem posição (silencioso).
// - Regra de gravação: primeiro ponto, ou moveu > 200 m, ou passaram 60 min desde o último gravado.
using System;
using System.Collections.Generic;
using System.Reflection;

namespace AcessoTI.Comum
{
    public class Posicao
    {
        public double Lat;
        public double Lon;
        public double PrecisaoM;
        public DateTime QuandoUtc;
        public string Fonte = "windows";

        public Posicao() { }
        public Posicao(double lat, double lon, double precisaoM, DateTime quandoUtc)
        {
            Lat = lat; Lon = lon; PrecisaoM = precisaoM; QuandoUtc = quandoUtc;
        }

        public bool Valida
        {
            get
            {
                return !double.IsNaN(Lat) && !double.IsNaN(Lon) && Lat >= -90 && Lat <= 90 && Lon >= -180 && Lon <= 180 &&
                       !double.IsNaN(PrecisaoM) && !double.IsInfinity(PrecisaoM) && PrecisaoM >= 0 &&
                       (Fonte == "gps" || Fonte == "windows");
            }
        }
    }

    public interface ILeitorLocalizacao
    {
        /// <summary>Inicia o serviço; false se não existe/desativado.</summary>
        bool Iniciar();
        /// <summary>Última posição conhecida ou null.</summary>
        Posicao Ler();
        void Parar();
    }

    public static class Geo
    {
        public const double RaioTerraM = 6371000.0;

        public static double DistanciaM(double lat1, double lon1, double lat2, double lon2)
        {
            double rad = Math.PI / 180.0;
            double dLat = (lat2 - lat1) * rad;
            double dLon = (lon2 - lon1) * rad;
            double a = Math.Sin(dLat / 2) * Math.Sin(dLat / 2) +
                       Math.Cos(lat1 * rad) * Math.Cos(lat2 * rad) * Math.Sin(dLon / 2) * Math.Sin(dLon / 2);
            return 2 * RaioTerraM * Math.Atan2(Math.Sqrt(a), Math.Sqrt(Math.Max(0, 1 - a)));
        }
    }

    public class RegraLocalizacao
    {
        public const double DistanciaMinimaM = 200;
        public static readonly TimeSpan IntervaloMaximo = TimeSpan.FromMinutes(60);

        private readonly Func<DateTime> _agoraUtc;
        private Posicao _ultima;
        private DateTime _ultimaEmUtc;

        public RegraLocalizacao(Func<DateTime> agoraUtc)
        {
            _agoraUtc = agoraUtc ?? delegate() { return DateTime.UtcNow; };
        }

        public bool DeveGravar(Posicao nova)
        {
            if (nova == null || !nova.Valida) return false;
            if (_ultima == null) return true;
            if (Geo.DistanciaM(_ultima.Lat, _ultima.Lon, nova.Lat, nova.Lon) > DistanciaMinimaM) return true;
            return _agoraUtc() - _ultimaEmUtc >= IntervaloMaximo;
        }

        public void Registrar(Posicao p)
        {
            _ultima = p;
            _ultimaEmUtc = _agoraUtc();
        }

        /// <summary>Atalho: se deve gravar, registra e devolve true.</summary>
        public bool Avaliar(Posicao nova)
        {
            if (!DeveGravar(nova)) return false;
            Registrar(nova);
            return true;
        }
    }

    public static class LocalizacaoFirestore
    {
        /// <summary>Exatamente os 5 campos de localizacaoValida() nas regras.</summary>
        public static Dictionary<string, object> Campos(Posicao p)
        {
            Dictionary<string, object> c = new Dictionary<string, object>();
            c["lat"] = Math.Round(p.Lat, 6);
            c["lon"] = Math.Round(p.Lon, 6);
            c["precisao_m"] = Math.Round(p.PrecisaoM, 1);
            c["fonte"] = p.Fonte;
            c["quando"] = p.QuandoUtc;
            return c;
        }

        /// <summary>Item da fila com a posição (os writes — histórico create-only + "atual" — são montados no envio).</summary>
        public static ItemFila MontarItem(Posicao p)
        {
            ItemFila item = new ItemFila();
            item.Tipo = ItemFila.TipoLocalizacao;
            item.CriadoEmUtc = p.QuandoUtc;
            item.Localizacao = p;
            item.IdHistorico = Guid.NewGuid().ToString("N");
            return item;
        }
    }

    /// <summary>GeoCoordinateWatcher via reflexão. Nunca lança.</summary>
    public class LeitorLocalizacaoWindows : ILeitorLocalizacao
    {
        private const string NomeAssembly = "System.Device, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089";
        private object _watcher;
        private Type _tipo;

        public bool Iniciar()
        {
            try
            {
                if (_watcher != null) return true;
                Assembly asm = Assembly.Load(NomeAssembly);
                _tipo = asm.GetType("System.Device.Location.GeoCoordinateWatcher", false);
                if (_tipo == null) return false;
                Type tAcc = asm.GetType("System.Device.Location.GeoPositionAccuracy", false);
                object w;
                if (tAcc != null) w = Activator.CreateInstance(_tipo, new object[] { Enum.Parse(tAcc, "High") });
                else w = Activator.CreateInstance(_tipo);
                MethodInfo tryStart = _tipo.GetMethod("TryStart", new Type[] { typeof(bool), typeof(TimeSpan) });
                if (tryStart == null) { Descartar(w); return false; }
                // suppressPermissionPrompt = true: nunca abrir diálogo para o usuário.
                object ok = tryStart.Invoke(w, new object[] { true, TimeSpan.FromSeconds(10) });
                if (!(ok is bool) || !(bool)ok)
                {
                    // TryStart pode devolver false mas continuar inicializando; checa Status.
                    string st = Status(w);
                    if (st != "Ready" && st != "Initializing") { Descartar(w); return false; }
                }
                _watcher = w;
                return true;
            }
            catch (Exception ex)
            {
                Log.Info("Localização indisponível (" + ex.GetType().Name + ")");
                return false;
            }
        }

        private string Status(object w)
        {
            try
            {
                PropertyInfo p = _tipo.GetProperty("Status");
                object v = p == null ? null : p.GetValue(w, null);
                return v == null ? null : v.ToString();
            }
            catch { return null; }
        }

        public Posicao Ler()
        {
            try
            {
                if (_watcher == null) return null;
                if (Status(_watcher) != "Ready") return null;
                object pos = _tipo.GetProperty("Position").GetValue(_watcher, null);
                if (pos == null) return null;
                object loc = pos.GetType().GetProperty("Location").GetValue(pos, null);
                if (loc == null) return null;
                Type tl = loc.GetType();
                if ((bool)tl.GetProperty("IsUnknown").GetValue(loc, null)) return null;
                double lat = (double)tl.GetProperty("Latitude").GetValue(loc, null);
                double lon = (double)tl.GetProperty("Longitude").GetValue(loc, null);
                double prec = (double)tl.GetProperty("HorizontalAccuracy").GetValue(loc, null);
                DateTime quando = DateTime.UtcNow;
                try
                {
                    object ts = pos.GetType().GetProperty("Timestamp").GetValue(pos, null);
                    if (ts is DateTimeOffset) quando = ((DateTimeOffset)ts).UtcDateTime;
                }
                catch { }
                // Timestamp do Windows usa o relógio local: corrige pelo offset do servidor.
                quando = Relogio.Global.Corrigir(quando);
                DateTime agoraCorrigido = Relogio.Global.AgoraUtc();
                if (quando > agoraCorrigido.AddMinutes(1)) quando = agoraCorrigido;
                Posicao p = new Posicao(lat, lon, double.IsNaN(prec) ? 0 : prec, quando);
                return p.Valida ? p : null;
            }
            catch { return null; }
        }

        public void Parar()
        {
            object w = _watcher;
            _watcher = null;
            Descartar(w);
        }

        private void Descartar(object w)
        {
            if (w == null) return;
            try { MethodInfo s = _tipo.GetMethod("Stop", Type.EmptyTypes); if (s != null) s.Invoke(w, null); } catch { }
            try { IDisposable d = w as IDisposable; if (d != null) d.Dispose(); } catch { }
        }
    }
}
