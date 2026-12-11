// Escolha do MAC "real" da máquina a partir das interfaces de rede.
// Lógica pura (Mac.Escolher) recebe uma lista sintética → testável sem hardware.
using System;
using System.Collections.Generic;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;

namespace AcessoTI.Comum
{
    public class InfoInterface
    {
        public string Nome;
        public string Descricao;
        public NetworkInterfaceType Tipo;
        public bool Ativa;           // OperationalStatus.Up
        public bool TemGateway;
        public byte[] Endereco;      // MAC bruto (6 bytes)
        public string Ipv4;

        public InfoInterface() { }

        public InfoInterface(string nome, string descricao, NetworkInterfaceType tipo, bool ativa, bool temGateway, string mac)
        {
            Nome = nome;
            Descricao = descricao;
            Tipo = tipo;
            Ativa = ativa;
            TemGateway = temGateway;
            Endereco = Mac.Bytes(mac);
        }
    }

    public static class Mac
    {
        public const string Desconhecido = "MAC-DESCONHECIDO";

        private static readonly string[] _virtuais = new string[]
        {
            "vmware", "virtualbox", "hyper-v", "vethernet", "virtual", "tap-", "tap adapter", "tap-windows",
            "bluetooth", "loopback", "pseudo", "tunnel", "teredo", "isatap", "6to4", "wan miniport",
            "npcap", "wintun", "wireguard", "zerotier", "hamachi", "docker", "openvpn", "fortinet", "vpn",
            "kernel debug", "microsoft wi-fi direct", "wi-fi direct"
        };

        public static byte[] Bytes(string mac)
        {
            if (mac == null) return null;
            string h = mac.Replace(":", "").Replace("-", "").Replace(".", "").Trim();
            if (h.Length != 12) return null;
            byte[] b = new byte[6];
            for (int i = 0; i < 6; i++)
            {
                try { b[i] = Convert.ToByte(h.Substring(i * 2, 2), 16); }
                catch (FormatException) { return null; }
            }
            return b;
        }

        public static string Formatar(byte[] b)
        {
            if (b == null || b.Length != 6) return null;
            StringBuilder sb = new StringBuilder(17);
            for (int i = 0; i < 6; i++)
            {
                if (i > 0) sb.Append(':');
                sb.Append(b[i].ToString("X2"));
            }
            return sb.ToString();
        }

        /// <summary>Aceita AA:BB.., AA-BB.., AABB..; devolve AA:BB:CC:DD:EE:FF ou null.</summary>
        public static string Normalizar(string mac)
        {
            string f = Formatar(Bytes(mac));
            return Valido(f) ? f : null;
        }

        public static bool Valido(string mac)
        {
            byte[] b = Bytes(mac);
            if (b == null) return false;
            bool zeros = true, uns = true;
            foreach (byte x in b) { if (x != 0) zeros = false; if (x != 0xFF) uns = false; }
            if (zeros || uns) return false;
            if ((b[0] & 0x01) != 0) return false; // multicast
            return true;
        }

        private static bool Virtual(InfoInterface i)
        {
            if (i.Tipo == NetworkInterfaceType.Loopback || i.Tipo == NetworkInterfaceType.Tunnel ||
                i.Tipo == NetworkInterfaceType.Ppp) return true;
            string texto = ((i.Nome ?? "") + " " + (i.Descricao ?? "")).ToLowerInvariant();
            foreach (string v in _virtuais) if (texto.Contains(v)) return true;
            return false;
        }

        /// <summary>
        /// Pontuação: Up+gateway &gt; Up &gt; demais; MAC universal (fabricante) &gt; administrado localmente
        /// (Wi-Fi aleatório); cabo &gt; Wi-Fi. Desempate por nome para ser determinístico.
        /// </summary>
        public static InfoInterface EscolherInterface(IList<InfoInterface> lista)
        {
            InfoInterface melhor = null;
            int melhorPts = -1;
            if (lista == null) return null;
            foreach (InfoInterface i in lista)
            {
                if (i == null || Virtual(i)) continue;
                string f = Formatar(i.Endereco);
                if (!Valido(f)) continue;
                int pts = 0;
                if (i.Ativa) pts += 100;
                if (i.Ativa && i.TemGateway) pts += 100;
                if ((i.Endereco[0] & 0x02) == 0) pts += 20;
                if (i.Tipo == NetworkInterfaceType.Ethernet || i.Tipo == NetworkInterfaceType.GigabitEthernet ||
                    i.Tipo == NetworkInterfaceType.FastEthernetT || i.Tipo == NetworkInterfaceType.FastEthernetFx) pts += 5;
                if (pts > melhorPts || (pts == melhorPts && string.CompareOrdinal(i.Nome ?? "", melhor.Nome ?? "") < 0))
                {
                    melhor = i;
                    melhorPts = pts;
                }
            }
            return melhor;
        }

        public static string Escolher(IList<InfoInterface> lista)
        {
            InfoInterface i = EscolherInterface(lista);
            return i == null ? Desconhecido : Formatar(i.Endereco);
        }

        public static List<InfoInterface> Listar()
        {
            List<InfoInterface> r = new List<InfoInterface>();
            NetworkInterface[] nics;
            try { nics = NetworkInterface.GetAllNetworkInterfaces(); }
            catch (Exception ex) { Log.Aviso("MAC: falha ao listar interfaces (" + ex.GetType().Name + ")"); return r; }
            foreach (NetworkInterface n in nics)
            {
                try
                {
                    InfoInterface i = new InfoInterface();
                    i.Nome = n.Name;
                    i.Descricao = n.Description;
                    i.Tipo = n.NetworkInterfaceType;
                    i.Ativa = n.OperationalStatus == OperationalStatus.Up;
                    i.Endereco = n.GetPhysicalAddress().GetAddressBytes();
                    try
                    {
                        IPInterfaceProperties p = n.GetIPProperties();
                        foreach (GatewayIPAddressInformation g in p.GatewayAddresses)
                        {
                            if (g.Address != null && !g.Address.Equals(System.Net.IPAddress.Any) &&
                                g.Address.AddressFamily == AddressFamily.InterNetwork) { i.TemGateway = true; break; }
                        }
                        foreach (UnicastIPAddressInformation u in p.UnicastAddresses)
                            if (u.Address.AddressFamily == AddressFamily.InterNetwork) { i.Ipv4 = u.Address.ToString(); break; }
                    }
                    catch { }
                    r.Add(i);
                }
                catch { }
            }
            return r;
        }

        public static string Obter()
        {
            try { return Escolher(Listar()); }
            catch { return Desconhecido; }
        }

        /// <summary>IPv4 da interface escolhida (ou null).</summary>
        public static string IpLocal()
        {
            try
            {
                InfoInterface i = EscolherInterface(Listar());
                return i == null ? null : i.Ipv4;
            }
            catch { return null; }
        }
    }
}
