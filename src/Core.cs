using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Management;
using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace Otimizador
{
    // ---------------- Chamadas nativas do Windows ----------------
    static class Native
    {
        [DllImport("kernel32.dll")] static extern IntPtr OpenProcess(uint acesso, bool herdar, int pid);
        [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
        [DllImport("psapi.dll")] static extern bool EmptyWorkingSet(IntPtr h);
        [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
        [DllImport("ntdll.dll")] static extern int NtQuerySystemInformation(int cls, IntPtr buf, int len, out int ret);
        [DllImport("kernel32.dll")] static extern bool GetSystemTimes(out long idle, out long kernel, out long user);
        [DllImport("kernel32.dll")] static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX m);

        [StructLayout(LayoutKind.Sequential)]
        struct MEMORYSTATUSEX
        {
            public uint dwLength, dwMemoryLoad;
            public ulong ullTotalPhys, ullAvailPhys, ullTotalPageFile, ullAvailPageFile, ullTotalVirtual, ullAvailVirtual, ullAvailExtendedVirtual;
        }

        public static bool Trim(int pid)
        {
            IntPtr h = OpenProcess(0x0500, false, pid);
            if (h == IntPtr.Zero) return false;
            try { return EmptyWorkingSet(h); } finally { CloseHandle(h); }
        }

        public static int ForegroundPid()
        {
            uint pid; GetWindowThreadProcessId(GetForegroundWindow(), out pid); return (int)pid;
        }

        // Memória "privada" de cada processo (igual ao Gerenciador de Tarefas), sem precisar de administrador.
        public static Dictionary<int, long> PrivateWS()
        {
            var d = new Dictionary<int, long>();
            int size = 1 << 20, ret; IntPtr buf = IntPtr.Zero;
            try
            {
                while (true)
                {
                    buf = Marshal.AllocHGlobal(size);
                    int st = NtQuerySystemInformation(5, buf, size, out ret);
                    if (st == unchecked((int)0xC0000004)) { Marshal.FreeHGlobal(buf); buf = IntPtr.Zero; size = Math.Max(ret, size) + (1 << 18); continue; }
                    if (st != 0) return d;
                    break;
                }
                long off = 0;
                while (true)
                {
                    IntPtr p = new IntPtr(buf.ToInt64() + off);
                    d[(int)Marshal.ReadIntPtr(p, 80).ToInt64()] = Marshal.ReadInt64(p, 8);
                    int next = Marshal.ReadInt32(p, 0); if (next == 0) break; off += next;
                }
            }
            finally { if (buf != IntPtr.Zero) Marshal.FreeHGlobal(buf); }
            return d;
        }

        public static void Memoria(out ulong total, out ulong livre)
        {
            var m = new MEMORYSTATUSEX(); m.dwLength = (uint)Marshal.SizeOf(typeof(MEMORYSTATUSEX));
            GlobalMemoryStatusEx(ref m); total = m.ullTotalPhys; livre = m.ullAvailPhys;
        }

        static long ultIdle, ultKernel, ultUser;
        public static double CpuPercent()
        {
            long i, k, u; GetSystemTimes(out i, out k, out u);
            long di = i - ultIdle, dk = k - ultKernel, du = u - ultUser;
            ultIdle = i; ultKernel = k; ultUser = u;
            long tot = dk + du; if (tot <= 0) return 0;
            return Math.Max(0, Math.Min(100, 100.0 * (tot - di) / tot));
        }
    }

    // ---------------- Utilitários ----------------
    static class Util
    {
        public static string Fmt(double bytes)
        {
            if (bytes >= 1073741824) return (bytes / 1073741824).ToString("N2") + " GB";
            return (bytes / 1048576).ToString("N1") + " MB";
        }

        public static string Run(string exe, string args, int timeoutMs)
        {
            try
            {
                var psi = new ProcessStartInfo(exe, args);
                psi.UseShellExecute = false; psi.RedirectStandardOutput = true; psi.RedirectStandardError = true; psi.CreateNoWindow = true;
                using (var p = Process.Start(psi))
                {
                    string o = p.StandardOutput.ReadToEnd(); string e = p.StandardError.ReadToEnd();
                    p.WaitForExit(timeoutMs); return o + e;
                }
            }
            catch (Exception ex) { return "ERRO: " + ex.Message; }
        }

        public static List<ManagementObject> Wmi(string ns, string consulta)
        {
            var l = new List<ManagementObject>();
            try { using (var s = new ManagementObjectSearcher(ns, consulta)) foreach (ManagementObject o in s.Get()) l.Add(o); }
            catch { }
            return l;
        }

        public static object P(ManagementBaseObject o, string nome)
        {
            try { return o[nome]; } catch { return null; }
        }

        public static string S(ManagementBaseObject o, string nome) { object v = P(o, nome); return v == null ? "" : v.ToString(); }

        public static DateTime? DataWmi(object v)
        {
            if (v == null) return null;
            if (v is DateTime) return (DateTime)v;
            try { return ManagementDateTimeConverter.ToDateTime(v.ToString()); } catch { return null; }
        }

        public static string[] Lista(object v)
        {
            if (v == null) return new string[0];
            var a = v as string[]; if (a != null) return a.Where(x => !string.IsNullOrEmpty(x)).ToArray();
            return new[] { v.ToString() };
        }

        public static RegistryKey Base(RegistryHive h, RegistryView v) { return RegistryKey.OpenBaseKey(h, v); }

        public static object RegGet(RegistryHive h, string caminho, string nome)
        {
            try { using (var b = Base(h, RegistryView.Registry64)) using (var k = b.OpenSubKey(caminho)) return k == null ? null : k.GetValue(nome); }
            catch { return null; }
        }

        public static void RegSet(RegistryHive h, string caminho, string nome, object valor, RegistryValueKind tipo)
        {
            using (var b = Base(h, RegistryView.Registry64)) using (var k = b.CreateSubKey(caminho)) k.SetValue(nome, valor, tipo);
        }

        public static void RegDel(RegistryHive h, string caminho, string nome)
        {
            using (var b = Base(h, RegistryView.Registry64)) using (var k = b.OpenSubKey(caminho, true)) if (k != null) k.DeleteValue(nome, false);
        }

        public static string Assinatura(string caminho)
        {
            if (string.IsNullOrEmpty(caminho)) return "Sem acesso ao caminho";
            try
            {
                var c = X509Certificate.CreateFromSignedFile(caminho);
                var m = Regex.Match(c.Subject, "CN=\"?([^,\"]+)");
                return "Assinado: " + (m.Success ? m.Groups[1].Value : c.Subject);
            }
            catch
            {
                if (caminho.StartsWith(Environment.GetFolderPath(Environment.SpecialFolder.Windows), StringComparison.OrdinalIgnoreCase)) return "Windows (catálogo)";
                return "Sem assinatura";
            }
        }

        public static bool Assinado(string a) { return a.StartsWith("Assinado") || a.StartsWith("Windows"); }

        public static string Desktop() { return Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory); }

        public static string Html(string s) { return System.Net.WebUtility.HtmlEncode(s ?? ""); }

        public static List<string> CaminhosNoComando(string cmd)
        {
            var l = new List<string>();
            if (string.IsNullOrEmpty(cmd)) return l;
            foreach (Match m in Regex.Matches(cmd, "\"([^\"]+)\"|([A-Za-z]:\\\\[^\\s\";]+)"))
            {
                string v = m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value;
                v = Environment.ExpandEnvironmentVariables(v);
                if (Regex.IsMatch(v, "^[A-Za-z]:\\\\") && File.Exists(v) && !l.Contains(v)) l.Add(v);
            }
            return l;
        }
    }

    // ---------------- Regras de detecção ----------------
    static class Regras
    {
        public static readonly Regex Minerador = new Regex(@"xmrig|minerd|cpuminer|nbminer|t-rex|trex\.exe|phoenixminer|ethminer|lolminer|gminer|nanominer|teamredminer|claymore|bzminer|srbminer|wildrig|nicehash|kawpowminer|stratum\+(tcp|ssl)|--donate-level|cryptonight|randomx|rx/0|nanopool|minexmr|supportxmr|moneroocean|2miners|f2pool|ethermine|hashvault|unmineable|herominers|c3pool|minergate", RegexOptions.IgnoreCase);
        public static readonly Regex Interpretador = new Regex(@"\\(node|python|pythonw|wscript|cscript|java|javaw)\.exe""?\s+.*(ProgramData|AppData|\\Temp\\|Users\\Public)", RegexOptions.IgnoreCase);
        public static readonly Regex Lolbin = new Regex(@"powershell.*(-e(nc|ncodedcommand)?\s+[A-Za-z0-9+/=]{30,}|downloadstring|downloadfile|net\.webclient|invoke-expression|\biex\b[ (]|frombase64string)|mshta|wscript|cscript|regsvr32.*http|bitsadmin|certutil.*-urlcache|rundll32.*javascript", RegexOptions.IgnoreCase);
        public static readonly Regex LocalTemp = new Regex(@"\\(Temp|Downloads|Users\\Public|\$Recycle\.Bin)\\", RegexOptions.IgnoreCase);
        public static readonly Regex Apagavel = new Regex(@"\\(ProgramData|AppData|Temp|Users\\Public|Downloads)\\", RegexOptions.IgnoreCase);
        public static readonly Regex Proibido = new Regex(@"\\Windows Defender\\|\\Windows\\|\\Program Files|\\Microsoft\\", RegexOptions.IgnoreCase);
        public static readonly string[] NomesSistema = { "svchost", "lsass", "csrss", "winlogon", "services", "smss", "wininit", "taskhostw", "dwm", "spoolsv", "conhost", "RuntimeBroker", "SearchIndexer", "sihost", "fontdrvhost" };
        public static readonly string[] Protegidos = { "System", "Idle", "Registry", "Memory Compression", "smss", "csrss", "wininit", "winlogon", "services", "lsass", "Secure System" };
        // Jogo e anticheat (BattlEye): o Otimizador nunca abre handle nesses processos.
        public static readonly string[] IntocaveisJogo = { "client", "client_launcher", "Tibia", "BEService", "BEDaisy", "BEClient", "BEClient_x64", "BEClient_x86" };
        public static readonly int[] PortasMineracao = { 3333, 4444, 5555, 7777, 14433, 14444, 45560, 45700, 10128, 6666 };

        // As regras do programa mais as baixadas antes da verificação (BancoAmeacas).
        static bool Contem(IEnumerable<string> termos, string s) { return termos.Any(x => s.IndexOf(x, StringComparison.OrdinalIgnoreCase) >= 0); }
        public static bool EhMinerador(string s) { return Minerador.IsMatch(s) || Contem(BancoAmeacas.Extras.Mineradores, s); }
        public static bool EhComandoSuspeito(string s) { return Lolbin.IsMatch(s) || Contem(BancoAmeacas.Extras.Comandos, s); }
        public static bool EhPortaSuspeita(int p) { return PortasMineracao.Contains(p) || BancoAmeacas.Extras.Portas.Contains(p); }

        // Devolve (nível, motivo) para um comando que inicia sozinho (tarefa, registro, serviço). Nível "" = nada suspeito.
        public static string[] AvaliarComando(string nome, string cmd)
        {
            string t = (nome ?? "") + " " + (cmd ?? "");
            if (EhMinerador(t)) return new[] { "Alto", "Parâmetros típicos de minerador de criptomoeda" };
            if (Interpretador.IsMatch(cmd ?? "")) return new[] { "Alto", "Interpretador (node/python/script) rodando arquivo de ProgramData/AppData/Temp: técnica comum de malware que rouba senhas" };
            if (EhComandoSuspeito(cmd ?? "")) return new[] { "Médio", "Comando típico de malware (script oculto/codificado)" };
            if (LocalTemp.IsMatch(cmd ?? "")) return new[] { "Médio", "Inicia a partir de pasta temporária/Downloads/Público" };
            return new[] { "", "" };
        }
    }

    // ---------------- Armazenamento (configurações e cópia das configurações originais) ----------------
    class Store
    {
        readonly string arquivo;
        readonly Dictionary<string, string> d = new Dictionary<string, string>();
        public Store(string nome)
        {
            arquivo = Path.Combine(App.PastaDados, nome);
            if (File.Exists(arquivo))
                foreach (var linha in File.ReadAllLines(arquivo, Encoding.UTF8))
                {
                    int i = linha.IndexOf('\t'); if (i > 0) d[linha.Substring(0, i)] = linha.Substring(i + 1);
                }
        }
        public bool Tem(string k) { return d.ContainsKey(k); }
        public string Get(string k, string padrao) { string v; return d.TryGetValue(k, out v) ? v : padrao; }
        public void Set(string k, string v) { d[k] = v ?? ""; Salvar(); }
        public void SetSeNovo(string k, string v) { if (!d.ContainsKey(k)) Set(k, v); }
        public void Del(string k) { if (d.Remove(k)) Salvar(); }
        public IEnumerable<string> Chaves(string prefixo) { return d.Keys.Where(k => k.StartsWith(prefixo)).ToList(); }
        void Salvar()
        {
            Directory.CreateDirectory(Path.GetDirectoryName(arquivo));
            File.WriteAllLines(arquivo, d.Select(kv => kv.Key + "\t" + kv.Value.Replace("\r", " ").Replace("\n", " ")).ToArray(), Encoding.UTF8);
        }
    }

    static class App
    {
        public static readonly string PastaDados = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Otimizador");
        public static readonly string PastaInstalacao = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Otimizador");
        public static Store Config;
        public static Store Backup;
        public static bool Admin;

        public static void Log(string texto)
        {
            try
            {
                Directory.CreateDirectory(PastaDados);
                File.AppendAllText(Path.Combine(PastaDados, "registro.txt"), DateTime.Now.ToString("dd/MM/yyyy HH:mm:ss") + "  " + texto + Environment.NewLine, Encoding.UTF8);
            }
            catch { }
        }

        // Ponto de restauração do Windows: uma vez por sessão, antes da primeira mudança.
        static bool pontoCriado;
        public static string GarantirPontoRestauracao()
        {
            if (pontoCriado) return null;
            pontoCriado = true;
            try
            {
                using (var mc = new ManagementClass(@"\\.\root\default", "SystemRestore", null))
                {
                    var p = mc.GetMethodParameters("CreateRestorePoint");
                    p["Description"] = "Otimizador - antes das mudancas";
                    p["RestorePointType"] = 12;
                    p["EventType"] = 100;
                    var r = mc.InvokeMethod("CreateRestorePoint", p, null);
                    uint ret = Convert.ToUInt32(r["ReturnValue"]);
                    Log("Ponto de restauração: código " + ret);
                    return ret == 0 ? null : "O Windows não criou o ponto de restauração (código " + ret + "). Normalmente é porque a Proteção do Sistema está desligada ou já foi criado um nas últimas 24 horas.";
                }
            }
            catch (Exception ex) { return "Não foi possível criar o ponto de restauração: " + ex.Message; }
        }
    }
}
