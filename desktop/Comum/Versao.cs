// Comparação de versões "1.0.10" > "1.0.9" (mesma regra do Python _versao_maior:
// separa em '.' e '-', parte não numérica vale 0, partes que faltam valem 0).
using System;
using System.Collections.Generic;

namespace AcessoTI.Comum
{
    public static class Versao
    {
        private static long[] Partes(string v)
        {
            v = v.Trim();
            if (v.StartsWith("v") || v.StartsWith("V")) v = v.Substring(1);
            string[] p = v.Split(new char[] { '.', '-' });
            List<long> r = new List<long>();
            foreach (string s in p)
            {
                long n;
                r.Add(s.Length > 0 && s.Length <= 9 && long.TryParse(s, System.Globalization.NumberStyles.None,
                    System.Globalization.CultureInfo.InvariantCulture, out n) ? n : 0);
            }
            return r.ToArray();
        }

        /// <summary>&lt;0 se a&lt;b, 0 se iguais, &gt;0 se a&gt;b. null/vazio é a menor versão.</summary>
        public static int Comparar(string a, string b)
        {
            bool va = string.IsNullOrEmpty(a) || a.Trim().Length == 0;
            bool vb = string.IsNullOrEmpty(b) || b.Trim().Length == 0;
            if (va || vb) return va && vb ? 0 : (va ? -1 : 1);
            long[] x = Partes(a), y = Partes(b);
            int n = Math.Max(x.Length, y.Length);
            for (int i = 0; i < n; i++)
            {
                long p = i < x.Length ? x[i] : 0;
                long q = i < y.Length ? y[i] : 0;
                if (p != q) return p < q ? -1 : 1;
            }
            return 0;
        }

        /// <summary>
        /// Versão (AssemblyVersion, 3 partes) de um .exe .NET, lida só dos metadados (não executa nem carrega o
        /// assembly no domínio). null se não for assembly .NET ou não tiver versão.
        /// </summary>
        public static string DoExecutavel(string caminho)
        {
            try
            {
                if (string.IsNullOrEmpty(caminho) || !System.IO.File.Exists(caminho)) return null;
                Version v = System.Reflection.AssemblyName.GetAssemblyName(caminho).Version;
                if (v == null || (v.Major == 0 && v.Minor == 0 && v.Build <= 0)) return null;
                return v.ToString(v.Build >= 0 ? 3 : 2);
            }
            catch { return null; }
        }

        /// <summary>Formato aceito para versões publicadas: 1 a 4 números separados por ponto.</summary>
        public static bool FormatoValido(string v)
        {
            if (string.IsNullOrEmpty(v) || v.Length > 20) return false;
            string[] p = v.Split('.');
            if (p.Length > 4) return false;
            foreach (string s in p)
            {
                if (s.Length == 0 || s.Length > 9) return false;
                foreach (char c in s) if (c < '0' || c > '9') return false;
            }
            return true;
        }

        public static bool Maior(string nova, string atual)
        {
            if (string.IsNullOrEmpty(nova)) return false;
            return Comparar(nova, atual) > 0;
        }
    }
}
