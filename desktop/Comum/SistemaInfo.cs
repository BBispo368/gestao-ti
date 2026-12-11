// Coleta de informações da máquina. Tudo best-effort: qualquer falha devolve valor neutro, nunca lança.
using System;
using System.Collections.Generic;
using System.IO;
using System.Management;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace AcessoTI.Comum
{
    public static class SistemaInfo
    {
        // ---------------- P/Invoke ----------------
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
        private class MEMORYSTATUSEX
        {
            public uint dwLength;
            public uint dwMemoryLoad;
            public ulong ullTotalPhys;
            public ulong ullAvailPhys;
            public ulong ullTotalPageFile;
            public ulong ullAvailPageFile;
            public ulong ullTotalVirtual;
            public ulong ullAvailVirtual;
            public ulong ullAvailExtendedVirtual;
            public MEMORYSTATUSEX() { dwLength = (uint)Marshal.SizeOf(typeof(MEMORYSTATUSEX)); }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct SYSTEM_POWER_STATUS
        {
            public byte ACLineStatus;
            public byte BatteryFlag;
            public byte BatteryLifePercent;
            public byte SystemStatusFlag;
            public int BatteryLifeTime;
            public int BatteryFullLifeTime;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GlobalMemoryStatusEx([In, Out] MEMORYSTATUSEX buffer);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetSystemPowerStatus(out SYSTEM_POWER_STATUS status);

        [DllImport("kernel32.dll")]
        private static extern ulong GetTickCount64();

        [DllImport("kernel32.dll")]
        private static extern uint WTSGetActiveConsoleSessionId();

        [DllImport("wtsapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool WTSQuerySessionInformation(IntPtr hServer, uint sessionId, int infoClass, out IntPtr buffer, out uint bytes);

        [DllImport("wtsapi32.dll")]
        private static extern void WTSFreeMemory(IntPtr memory);

        private const int WTSUserName = 5;
        private const int WTSDomainName = 7;

        // ---------------- API ----------------

        public static string Recortar(string s, int max)
        {
            if (s == null) return null;
            s = s.Trim();
            return s.Length <= max ? s : s.Substring(0, max);
        }

        public static string Hostname()
        {
            try { return Recortar(Environment.MachineName.ToUpperInvariant(), 80); }
            catch { return "PC-DESCONHECIDO"; }
        }

        public static bool EhWindows
        {
            get { return Environment.OSVersion.Platform == PlatformID.Win32NT; }
        }

        /// <summary>Ex.: "Windows 11 Pro 23H2 (build 22631) 64 bits". Win11 se reporta como "Windows 10" no registro.</summary>
        public static string SistemaOperacional()
        {
            try
            {
                if (EhWindows)
                {
                    using (RegistryKey k = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion"))
                    {
                        if (k != null)
                        {
                            string produto = k.GetValue("ProductName") as string ?? "Windows";
                            string build = k.GetValue("CurrentBuild") as string ?? k.GetValue("CurrentBuildNumber") as string;
                            string versao = k.GetValue("DisplayVersion") as string ?? k.GetValue("ReleaseId") as string;
                            string csd = k.GetValue("CSDVersion") as string; // Win7 SP1
                            int b;
                            if (build != null && int.TryParse(build, out b) && b >= 22000 && produto.StartsWith("Windows 10"))
                                produto = "Windows 11" + produto.Substring("Windows 10".Length);
                            string s = produto;
                            if (!string.IsNullOrEmpty(versao)) s += " " + versao;
                            if (!string.IsNullOrEmpty(csd)) s += " " + csd;
                            if (!string.IsNullOrEmpty(build)) s += " (build " + build + ")";
                            s += Environment.Is64BitOperatingSystem ? " 64 bits" : " 32 bits";
                            return Recortar(s, 120);
                        }
                    }
                }
                return Recortar(Environment.OSVersion.VersionString, 120);
            }
            catch { return "desconhecido"; }
        }

        /// <summary>Usuário do processo atual (quiosque roda na sessão do usuário).</summary>
        public static string UsuarioAtual()
        {
            try { return Recortar(Environment.UserDomainName + "\\" + Environment.UserName, 100); }
            catch { return null; }
        }

        /// <summary>Usuário logado no console (para o agente, que roda como SYSTEM). null se ninguém/erro.</summary>
        public static string UsuarioConsole()
        {
            if (!EhWindows) return UsuarioAtual();
            try
            {
                uint sessao = WTSGetActiveConsoleSessionId();
                if (sessao == 0xFFFFFFFF) return null;
                string u = ConsultarSessao(sessao, WTSUserName);
                if (string.IsNullOrEmpty(u)) return null;
                string d = ConsultarSessao(sessao, WTSDomainName);
                return Recortar(string.IsNullOrEmpty(d) ? u : d + "\\" + u, 100);
            }
            catch { return null; }
        }

        private static string ConsultarSessao(uint sessao, int classe)
        {
            IntPtr buf;
            uint n;
            if (!WTSQuerySessionInformation(IntPtr.Zero, sessao, classe, out buf, out n)) return null;
            try { return Marshal.PtrToStringUni(buf); }
            finally { WTSFreeMemory(buf); }
        }

        /// <summary>Disco do sistema em GB (livre, total). (-1,-1) se falhar.</summary>
        public static void Disco(out double livreGb, out double totalGb)
        {
            livreGb = -1; totalGb = -1;
            try
            {
                string raiz = Path.GetPathRoot(Environment.GetFolderPath(Environment.SpecialFolder.System));
                if (string.IsNullOrEmpty(raiz)) raiz = Path.GetPathRoot(Environment.CurrentDirectory);
                DriveInfo d = new DriveInfo(raiz);
                livreGb = Math.Round(d.AvailableFreeSpace / 1073741824.0, 1);
                totalGb = Math.Round(d.TotalSize / 1073741824.0, 1);
            }
            catch { }
        }

        /// <summary>RAM em MB (livre, total). (-1,-1) se falhar.</summary>
        public static void Ram(out double livreMb, out double totalMb)
        {
            livreMb = -1; totalMb = -1;
            try
            {
                if (!EhWindows) return;
                MEMORYSTATUSEX m = new MEMORYSTATUSEX();
                if (GlobalMemoryStatusEx(m))
                {
                    livreMb = Math.Round(m.ullAvailPhys / 1048576.0);
                    totalMb = Math.Round(m.ullTotalPhys / 1048576.0);
                }
            }
            catch { }
        }

        public static double UptimeHoras()
        {
            try
            {
                if (EhWindows) return Math.Round(GetTickCount64() / 3600000.0, 1);
            }
            catch { }
            try { return Math.Round(((uint)Environment.TickCount) / 3600000.0, 1); }
            catch { return -1; }
        }

        /// <summary>% de bateria 0..100, ou -1 = sem bateria / desconhecido.</summary>
        public static int BateriaPct()
        {
            try
            {
                if (!EhWindows) return -1;
                SYSTEM_POWER_STATUS s;
                if (!GetSystemPowerStatus(out s)) return -1;
                if (s.BatteryFlag == 128 || s.BatteryFlag == 255) return -1;
                if (s.BatteryLifePercent > 100) return -1;
                return s.BatteryLifePercent;
            }
            catch { return -1; }
        }

        /// <summary>"notebook" ou "desktop": chassi via WMI (Win32_SystemEnclosure); sem WMI, pela bateria.</summary>
        public static string TipoMaquina()
        {
            try
            {
                if (EhWindows)
                {
                    using (ManagementObjectSearcher q = new ManagementObjectSearcher("SELECT ChassisTypes FROM Win32_SystemEnclosure"))
                    {
                        foreach (ManagementBaseObject o in q.Get())
                        {
                            ushort[] tipos = o["ChassisTypes"] as ushort[];
                            if (tipos == null) continue;
                            foreach (ushort t in tipos)
                            {
                                // 8 portátil, 9 laptop, 10 notebook, 11 handheld, 14 sub-notebook, 30 tablet, 31 conversível, 32 destacável
                                if (t == 8 || t == 9 || t == 10 || t == 11 || t == 14 || t == 30 || t == 31 || t == 32) return "notebook";
                            }
                            return "desktop";
                        }
                    }
                }
            }
            catch { }
            return BateriaPct() >= 0 ? "notebook" : "desktop";
        }

        /// <summary>Campos de telemetria do dispositivo (nomes do contrato §2), já com limites de tamanho.</summary>
        public static Dictionary<string, object> Coletar(string versaoQuiosque, string versaoAgente, bool usuarioDoConsole)
        {
            Dictionary<string, object> d = new Dictionary<string, object>();
            try { d["tipo"] = TipoMaquina(); } catch { }
            d["hostname"] = Hostname();
            try { d["mac_address"] = Recortar(Mac.Obter(), 64); } catch { }
            d["sistema"] = SistemaOperacional();
            if (versaoQuiosque != null) d["versao_quiosque"] = Recortar(versaoQuiosque, 20);
            if (versaoAgente != null) d["versao_agente"] = Recortar(versaoAgente, 20);
            string ip = Mac.IpLocal();
            if (ip != null) d["ip_local"] = Recortar(ip, 64);
            string u = usuarioDoConsole ? UsuarioConsole() : UsuarioAtual();
            if (u != null) d["usuario_windows"] = u;
            double a, b;
            Disco(out a, out b);
            if (a >= 0) { d["disco_livre_gb"] = a; d["disco_total_gb"] = b; }
            Ram(out a, out b);
            if (a >= 0) { d["ram_livre_mb"] = a; d["ram_total_mb"] = b; }
            double up = UptimeHoras();
            if (up >= 0) d["uptime_horas"] = up;
            d["bateria_pct"] = BateriaPct();
            return d;
        }
    }
}
