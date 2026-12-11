// Escrita atômica: grava em arquivo temporário na mesma pasta, faz flush para o disco
// e troca de uma vez (File.Replace se já existe, File.Move se não existe).
using System;
using System.IO;
using System.Text;

namespace AcessoTI.Comum
{
    public static class Arquivos
    {
        public static void GravarAtomico(string caminho, byte[] dados)
        {
            string dir = Path.GetDirectoryName(caminho);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            string tmp = caminho + ".tmp-" + Guid.NewGuid().ToString("N");
            try
            {
                using (FileStream fs = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    fs.Write(dados, 0, dados.Length);
                    fs.Flush(true);
                }
                if (File.Exists(caminho))
                {
                    try { File.Replace(tmp, caminho, null, true); }
                    catch (PlatformNotSupportedException) { File.Delete(caminho); File.Move(tmp, caminho); }
                }
                else
                {
                    File.Move(tmp, caminho);
                }
            }
            finally
            {
                try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
            }
        }

        public static void GravarTextoAtomico(string caminho, string texto)
        {
            GravarAtomico(caminho, new UTF8Encoding(false).GetBytes(texto));
        }

        /// <summary>Cria o arquivo só se ainda não existir (atômico: move falha se o destino existe).</summary>
        public static bool CriarAtomico(string caminho, string texto)
        {
            string dir = Path.GetDirectoryName(caminho);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            string tmp = caminho + ".tmp-" + Guid.NewGuid().ToString("N");
            try
            {
                byte[] dados = new UTF8Encoding(false).GetBytes(texto);
                using (FileStream fs = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    fs.Write(dados, 0, dados.Length);
                    fs.Flush(true);
                }
                if (File.Exists(caminho)) return false;
                try { File.Move(tmp, caminho); return true; }
                catch (IOException) { return false; }
            }
            finally
            {
                try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
            }
        }

        /// <summary>
        /// Proteção contra junction/link: o agente roda como SYSTEM e mexe em pastas onde usuários comuns
        /// podem gravar (fila). Se a pasta (ou alguma pasta acima dela) for um ponto de reanálise
        /// (junction, symlink, mount point), um usuário poderia redirecionar gravações/remoções do SYSTEM
        /// para fora dela. Nesse caso a operação é recusada.
        /// </summary>
        public static bool PastaSegura(string dir)
        {
            try
            {
                DirectoryInfo d = new DirectoryInfo(dir);
                while (d != null)
                {
                    if (d.Exists && (d.Attributes & FileAttributes.ReparsePoint) == FileAttributes.ReparsePoint) return false;
                    d = d.Parent;
                }
                return true;
            }
            catch { return false; }
        }

        /// <summary>Arquivo comum (não é link/ponto de reanálise).</summary>
        public static bool ArquivoComum(string caminho)
        {
            try { return (File.GetAttributes(caminho) & FileAttributes.ReparsePoint) != FileAttributes.ReparsePoint; }
            catch { return false; }
        }

        public static string LerTexto(string caminho)
        {
            using (FileStream fs = new FileStream(caminho, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (StreamReader r = new StreamReader(fs, Encoding.UTF8))
                return r.ReadToEnd();
        }

        /// <summary>
        /// Lê o texto (UTF-8, BOM opcional) só se o arquivo tiver no máximo maxBytes. Arquivo maior → null, sem
        /// carregar o conteúdo (protege contra arquivo gigante plantado em pasta gravável por usuários).
        /// O limite vale também se o arquivo crescer durante a leitura. Lança IOException/FileNotFoundException como LerTexto.
        /// </summary>
        public static string LerTexto(string caminho, long maxBytes)
        {
            byte[] b = LerBytes(caminho, maxBytes);
            if (b == null) return null;
            int ini = b.Length >= 3 && b[0] == 0xEF && b[1] == 0xBB && b[2] == 0xBF ? 3 : 0;
            return new UTF8Encoding(false).GetString(b, ini, b.Length - ini);
        }

        /// <summary>Lê os bytes só se o arquivo tiver no máximo maxBytes; maior → null.</summary>
        public static byte[] LerBytes(string caminho, long maxBytes)
        {
            if (maxBytes < 0) maxBytes = 0;
            using (FileStream fs = new FileStream(caminho, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                if (fs.Length > maxBytes) return null;
                MemoryStream ms = new MemoryStream((int)Math.Min(fs.Length, maxBytes));
                byte[] buf = new byte[8192];
                long total = 0;
                int n;
                while ((n = fs.Read(buf, 0, buf.Length)) > 0)
                {
                    total += n;
                    if (total > maxBytes) return null; // cresceu durante a leitura
                    ms.Write(buf, 0, n);
                }
                return ms.ToArray();
            }
        }

        /// <summary>Tamanho do arquivo em bytes, ou -1 se não deu para obter.</summary>
        public static long Tamanho(string caminho)
        {
            try { return new FileInfo(caminho).Length; }
            catch { return -1; }
        }
    }
}
