// Verificação de atualizações: RSA PKCS#1 v1.5 + SHA-256 com chave pública em XML (RSAKeyValue),
// e SHA-256 em hex. Só verifica: nunca executa nada.
using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace AcessoTI.Comum
{
    public static class Assinatura
    {
        public static string Sha256Hex(byte[] dados)
        {
            using (SHA256 h = SHA256.Create()) return Hex(h.ComputeHash(dados));
        }

        public static string Sha256HexArquivo(string caminho)
        {
            using (SHA256 h = SHA256.Create())
            using (FileStream fs = new FileStream(caminho, FileMode.Open, FileAccess.Read, FileShare.Read))
                return Hex(h.ComputeHash(fs));
        }

        public static string Hex(byte[] b)
        {
            StringBuilder sb = new StringBuilder(b.Length * 2);
            foreach (byte x in b) sb.Append(x.ToString("x2"));
            return sb.ToString();
        }

        /// <summary>Compara hex sem diferenciar maiúsculas, em tempo constante no tamanho.</summary>
        public static bool HexIgual(string a, string b)
        {
            if (a == null || b == null) return false;
            a = a.Trim().ToLowerInvariant();
            b = b.Trim().ToLowerInvariant();
            if (a.Length != b.Length || a.Length == 0) return false;
            int dif = 0;
            for (int i = 0; i < a.Length; i++) dif |= a[i] ^ b[i];
            return dif == 0;
        }

        /// <summary>true só se a assinatura for válida. Qualquer erro (chave ruim, base64 ruim) → false.</summary>
        public static bool Verificar(byte[] dados, byte[] assinatura, string chavePublicaXml)
        {
            if (dados == null || assinatura == null || string.IsNullOrEmpty(chavePublicaXml)) return false;
            try
            {
                using (RSACryptoServiceProvider rsa = new RSACryptoServiceProvider())
                {
                    rsa.PersistKeyInCsp = false;
                    rsa.FromXmlString(chavePublicaXml);
                    if (rsa.KeySize < 2048) return false;
                    return rsa.VerifyData(dados, CryptoConfig.MapNameToOID("SHA256"), assinatura);
                }
            }
            catch (Exception ex)
            {
                Log.Aviso("Assinatura: falha na verificação (" + ex.GetType().Name + ")");
                return false;
            }
        }

        public static bool VerificarBase64(byte[] dados, string assinaturaBase64, string chavePublicaXml)
        {
            if (string.IsNullOrEmpty(assinaturaBase64)) return false;
            byte[] sig;
            try { sig = Convert.FromBase64String(assinaturaBase64.Trim()); }
            catch (FormatException) { return false; }
            return Verificar(dados, sig, chavePublicaXml);
        }

        /// <summary>Para a ferramenta de assinatura (e testes): assina com chave privada XML.</summary>
        public static byte[] Assinar(byte[] dados, string chavePrivadaXml)
        {
            using (RSACryptoServiceProvider rsa = new RSACryptoServiceProvider())
            {
                rsa.PersistKeyInCsp = false;
                rsa.FromXmlString(chavePrivadaXml);
                return rsa.SignData(dados, CryptoConfig.MapNameToOID("SHA256"));
            }
        }

        /// <summary>Gera par de chaves RSA (XML privada, XML pública).</summary>
        public static void GerarChaves(int bits, out string privadaXml, out string publicaXml)
        {
            using (RSACryptoServiceProvider rsa = new RSACryptoServiceProvider(bits))
            {
                rsa.PersistKeyInCsp = false;
                privadaXml = rsa.ToXmlString(true);
                publicaXml = rsa.ToXmlString(false);
            }
        }
    }
}
