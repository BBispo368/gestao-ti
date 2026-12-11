// Ferramenta de linha de comando para publicar atualizações assinadas (roda numa máquina da TI, fora da rede
// de produção). Usa a mesma verificação do agente (Assinatura.cs: RSA PKCS#1 v1.5 SHA-256).
//   gerar-chaves <pasta>                         gera chave_privada.xml e chave_publica.xml
//   assinar <arquivo.exe> <chave_privada.xml>    imprime sha256, assinatura base64 e o JSON p/ configuracoes
//   verificar <arquivo> <assinatura_base64> <chave_publica.xml>
using System;
using System.IO;
using System.Text;
using AcessoTI.Comum;

namespace AcessoTI.Ferramentas
{
    public static class AssinarAtualizacao
    {
        public const int BitsRsa = 3072;

        public static int Main(string[] args)
        {
            try
            {
                if (args == null || args.Length == 0) { Uso(); return 2; }
                string cmd = args[0].ToLowerInvariant();
                if (cmd == "gerar-chaves") return GerarChaves(args);
                if (cmd == "assinar") return Assinar(args);
                if (cmd == "verificar") return Verificar(args);
                Uso();
                return 2;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine("ERRO: " + ex.Message);
                return 1;
            }
        }

        private static void Uso()
        {
            Console.Error.WriteLine("Uso:");
            Console.Error.WriteLine("  AssinarAtualizacao gerar-chaves <pasta>");
            Console.Error.WriteLine("  AssinarAtualizacao assinar <arquivo.exe> <chave_privada.xml>");
            Console.Error.WriteLine("  AssinarAtualizacao verificar <arquivo> <assinatura_base64> <chave_publica.xml>");
        }

        private static int GerarChaves(string[] args)
        {
            if (args.Length < 2) { Uso(); return 2; }
            string pasta = args[1];
            Directory.CreateDirectory(pasta);
            string priv, pub;
            Assinatura.GerarChaves(BitsRsa, out priv, out pub);
            string arqPriv = Path.Combine(pasta, "chave_privada.xml");
            string arqPub = Path.Combine(pasta, "chave_publica.xml");
            if (File.Exists(arqPriv) || File.Exists(arqPub))
            {
                Console.Error.WriteLine("ERRO: já existe chave_privada.xml ou chave_publica.xml em " + pasta + " (não sobrescrevo).");
                return 1;
            }
            File.WriteAllText(arqPriv, priv, new UTF8Encoding(false));
            File.WriteAllText(arqPub, pub, new UTF8Encoding(false));
            Console.WriteLine("Chaves RSA " + BitsRsa + " bits geradas:");
            Console.WriteLine("  " + arqPriv + "   (PRIVADA)");
            Console.WriteLine("  " + arqPub + "    (pública: vai em C:\\Program Files\\AcessoTI\\chave_publica.xml)");
            Console.WriteLine();
            Console.WriteLine("GUARDE a chave_privada.xml FORA da rede (pen drive/cofre). Quem tiver a privada");
            Console.WriteLine("pode assinar atualizações para todas as máquinas. NUNCA a coloque no Program Files,");
            Console.WriteLine("no Firestore nem no repositório.");
            return 0;
        }

        private static int Assinar(string[] args)
        {
            if (args.Length < 3) { Uso(); return 2; }
            string arquivo = args[1];
            string chavePrivada = args[2];
            if (!File.Exists(arquivo)) { Console.Error.WriteLine("ERRO: arquivo não encontrado: " + arquivo); return 1; }
            if (!File.Exists(chavePrivada)) { Console.Error.WriteLine("ERRO: chave privada não encontrada: " + chavePrivada); return 1; }
            byte[] dados = File.ReadAllBytes(arquivo);
            if (dados.Length < 2 || dados[0] != (byte)'M' || dados[1] != (byte)'Z')
                Console.Error.WriteLine("AVISO: o arquivo não começa com 'MZ' (não parece um .exe). Assinando mesmo assim.");
            string privXml = File.ReadAllText(chavePrivada);
            byte[] sig = Assinatura.Assinar(dados, privXml);
            string sha = Assinatura.Sha256Hex(dados);
            string sigB64 = Convert.ToBase64String(sig);
            string versao = Versao.DoExecutavel(arquivo);

            Console.WriteLine("arquivo:    " + Path.GetFileName(arquivo) + " (" + dados.Length + " bytes)");
            if (versao != null) Console.WriteLine("versao:     " + versao + "  (dos metadados do exe)");
            Console.WriteLine("sha256:     " + sha);
            Console.WriteLine("assinatura: " + sigB64);
            Console.WriteLine();
            Console.WriteLine("JSON para colar em configuracoes/versao_quiosque ou versao_agente (ajuste url_download):");
            Console.WriteLine("{");
            Console.WriteLine("  \"versao\": \"" + (versao ?? "PREENCHA") + "\",");
            Console.WriteLine("  \"url_download\": \"https://SEU_SERVIDOR/" + Path.GetFileName(arquivo) + "\",");
            Console.WriteLine("  \"sha256\": \"" + sha + "\",");
            Console.WriteLine("  \"assinatura\": \"" + sigB64 + "\"");
            Console.WriteLine("}");
            return 0;
        }

        private static int Verificar(string[] args)
        {
            if (args.Length < 4) { Uso(); return 2; }
            string arquivo = args[1];
            string sigB64 = args[2];
            string chavePublica = args[3];
            if (!File.Exists(arquivo)) { Console.Error.WriteLine("ERRO: arquivo não encontrado: " + arquivo); return 1; }
            if (!File.Exists(chavePublica)) { Console.Error.WriteLine("ERRO: chave pública não encontrada: " + chavePublica); return 1; }
            byte[] dados = File.ReadAllBytes(arquivo);
            string pubXml = File.ReadAllText(chavePublica);
            bool ok = Assinatura.VerificarBase64(dados, sigB64, pubXml);
            Console.WriteLine(ok ? "OK: assinatura válida." : "FALHA: assinatura inválida.");
            return ok ? 0 : 1;
        }
    }
}
