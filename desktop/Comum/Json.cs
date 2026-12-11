// Wrapper do JavaScriptSerializer (System.Web.Extensions.dll) com acessores tipados e defensivos.
// Tudo que vem de fora (servidor, arquivo) é tratado como não confiável: acessores devolvem null
// quando o tipo não confere, em vez de lançar InvalidCast.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Web.Script.Serialization;

namespace AcessoTI.Comum
{
    public static class Json
    {
        private static JavaScriptSerializer Novo()
        {
            JavaScriptSerializer js = new JavaScriptSerializer();
            js.MaxJsonLength = 16 * 1024 * 1024;
            js.RecursionLimit = 64;
            return js;
        }

        public static string Serializar(object o)
        {
            return Novo().Serialize(o);
        }

        /// <summary>Desserializa para Dictionary&lt;string,object&gt; / object[] / string / int / long / decimal / bool / null.
        /// Lança FormatException se o texto não for JSON válido.</summary>
        public static object Desserializar(string texto)
        {
            if (texto == null) throw new FormatException("JSON nulo");
            try { return Novo().DeserializeObject(texto); }
            catch (ArgumentException ex) { throw new FormatException("JSON inválido: " + ex.Message, ex); }
            catch (InvalidOperationException ex) { throw new FormatException("JSON inválido: " + ex.Message, ex); }
        }

        /// <summary>Desserializa e exige objeto na raiz; null se não for objeto ou não for JSON.</summary>
        public static Dictionary<string, object> DesserializarObjeto(string texto)
        {
            try { return Obj(Desserializar(texto)); }
            catch (FormatException) { return null; }
        }

        public static Dictionary<string, object> Obj(object o)
        {
            return o as Dictionary<string, object>;
        }

        public static Dictionary<string, object> Obj(Dictionary<string, object> d, string chave)
        {
            object o;
            if (d == null || !d.TryGetValue(chave, out o)) return null;
            return o as Dictionary<string, object>;
        }

        /// <summary>Lista (object[] ou ArrayList ou List&lt;object&gt;) ou null.</summary>
        public static IList Lista(object o)
        {
            if (o is string) return null;
            return o as IList;
        }

        public static IList Lista(Dictionary<string, object> d, string chave)
        {
            object o;
            if (d == null || !d.TryGetValue(chave, out o)) return null;
            return Lista(o);
        }

        public static string Str(Dictionary<string, object> d, string chave)
        {
            object o;
            if (d == null || !d.TryGetValue(chave, out o)) return null;
            return o as string;
        }

        public static bool? Bool(Dictionary<string, object> d, string chave)
        {
            object o;
            if (d == null || !d.TryGetValue(chave, out o)) return null;
            if (o is bool) return (bool)o;
            return null;
        }

        /// <summary>Número JSON (int/long/decimal/double) como double; null se não for número.</summary>
        public static double? Num(Dictionary<string, object> d, string chave)
        {
            object o;
            if (d == null || !d.TryGetValue(chave, out o)) return null;
            return ComoDouble(o);
        }

        public static double? ComoDouble(object o)
        {
            if (o is int) return (int)o;
            if (o is long) return (long)o;
            if (o is decimal) return (double)(decimal)o;
            if (o is double) return (double)o;
            if (o is float) return (float)o;
            return null;
        }

        public static long? ComoLong(object o)
        {
            if (o is int) return (int)o;
            if (o is long) return (long)o;
            if (o is decimal)
            {
                decimal m = (decimal)o;
                if (m == decimal.Truncate(m) && m >= long.MinValue && m <= long.MaxValue) return (long)m;
                return null;
            }
            string s = o as string;
            if (s != null)
            {
                long v;
                if (long.TryParse(s, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out v)) return v;
            }
            return null;
        }
    }
}
