using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.Win32;

namespace Otimizador
{
    // Placa de vídeo dos jogos: descobre se um jogo está na placa integrada e oferece forçar a dedicada.
    // Nada aqui abre handle no Tibia nem no anticheat: o uso vem dos contadores do Windows e o
    // caminho do Tibia é o da instalação padrão. Forçar é só a preferência de gráficos do Windows (registro).

    class Placa
    {
        public string Nome;
        public ulong Luid;
        public bool Dedicada;
    }

    class JogoGpu
    {
        public string Nome, Caminho, UsandoPlaca = "";   // UsandoPlaca vazio = jogo fechado ou sem uso de 3D
        public bool NaIntegrada, Forcado;
        public bool Sugerir { get { return !Forcado; } }
    }

    static class PlacaVideo
    {
        const string ChavePref = @"Software\Microsoft\DirectX\UserGpuPreferences";

        public static string CaminhoTibia
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Tibia\packages\Tibia\bin\client.exe"); }
        }

        public static List<Placa> Placas()
        {
            var l = new List<Placa>();
            try
            {
                using (var b = Util.Base(RegistryHive.LocalMachine, RegistryView.Registry64))
                using (var raiz = b.OpenSubKey(@"SOFTWARE\Microsoft\DirectX"))
                {
                    if (raiz == null) return l;
                    foreach (var s in raiz.GetSubKeyNames())
                        using (var k = raiz.OpenSubKey(s))
                        {
                            string nome = k.GetValue("Description") as string;
                            object luid = k.GetValue("AdapterLuid");
                            if (nome == null || luid == null) continue;
                            long vendedor = Convert.ToInt64(k.GetValue("VendorId") ?? 0);
                            long memoria = Convert.ToInt64(k.GetValue("DedicatedVideoMemory") ?? 0L);
                            ulong id = unchecked((ulong)Convert.ToInt64(luid));
                            if (vendedor == 0x1414 || id == 0) continue;   // placa "básica" da Microsoft / entrada antiga
                            // NVIDIA é sempre dedicada; AMD e Intel só com memória própria de verdade (Radeon RX, Arc).
                            l.Add(new Placa { Nome = nome, Luid = id, Dedicada = vendedor == 0x10DE || memoria > 2L * 1024 * 1024 * 1024 });
                        }
                }
            }
            catch (Exception ex) { App.Log("Placas de vídeo: " + ex.Message); }
            return l;
        }

        // Só faz sentido em PC com as duas (notebook, ou desktop com vídeo integrado ligado).
        public static bool TemDuasPlacas(List<Placa> p) { return p.Any(x => x.Dedicada) && p.Any(x => !x.Dedicada); }

        // ---------------- Uso de 3D por processo (contadores do Windows) ----------------
        [DllImport("pdh.dll", CharSet = CharSet.Unicode)] static extern int PdhOpenQuery(string fonte, IntPtr dado, out IntPtr consulta);
        [DllImport("pdh.dll", CharSet = CharSet.Unicode)] static extern int PdhAddEnglishCounter(IntPtr consulta, string caminho, IntPtr dado, out IntPtr contador);
        [DllImport("pdh.dll")] static extern int PdhCollectQueryData(IntPtr consulta);
        [DllImport("pdh.dll", CharSet = CharSet.Unicode)] static extern int PdhGetFormattedCounterArray(IntPtr contador, uint formato, ref int tamanho, out int itens, IntPtr buffer);
        [DllImport("pdh.dll")] static extern int PdhCloseQuery(IntPtr consulta);

        [StructLayout(LayoutKind.Sequential)]
        struct ItemContador { public IntPtr Nome; public uint Status; public double Valor; }

        // pid -> (luid da placa -> % de uso 3D)
        static Dictionary<int, Dictionary<ulong, double>> Uso3D()
        {
            var uso = new Dictionary<int, Dictionary<ulong, double>>();
            IntPtr q, c;
            if (PdhOpenQuery(null, IntPtr.Zero, out q) != 0) return uso;
            IntPtr buf = IntPtr.Zero;
            try
            {
                if (PdhAddEnglishCounter(q, @"\GPU Engine(*engtype_3D)\Utilization Percentage", IntPtr.Zero, out c) != 0) return uso;
                PdhCollectQueryData(q); Thread.Sleep(1000); PdhCollectQueryData(q);
                const uint FormatoDouble = 0x200;
                int tam = 0, n;
                PdhGetFormattedCounterArray(c, FormatoDouble, ref tam, out n, IntPtr.Zero);
                if (tam <= 0) return uso;
                buf = Marshal.AllocHGlobal(tam);
                if (PdhGetFormattedCounterArray(c, FormatoDouble, ref tam, out n, buf) != 0) return uso;
                int passo = Marshal.SizeOf(typeof(ItemContador));
                for (int i = 0; i < n; i++)
                {
                    var it = (ItemContador)Marshal.PtrToStructure(new IntPtr(buf.ToInt64() + (long)i * passo), typeof(ItemContador));
                    var m = Regex.Match(Marshal.PtrToStringUni(it.Nome) ?? "", @"pid_(\d+)_luid_0x([0-9a-f]+)_0x([0-9a-f]+)_", RegexOptions.IgnoreCase);
                    if (!m.Success || it.Status > 1) continue;
                    int pid = int.Parse(m.Groups[1].Value);
                    ulong luid = (Convert.ToUInt64(m.Groups[2].Value, 16) << 32) | Convert.ToUInt64(m.Groups[3].Value, 16);
                    Dictionary<ulong, double> d;
                    if (!uso.TryGetValue(pid, out d)) uso[pid] = d = new Dictionary<ulong, double>();
                    double v; d.TryGetValue(luid, out v); d[luid] = v + it.Valor;
                }
            }
            finally { if (buf != IntPtr.Zero) Marshal.FreeHGlobal(buf); PdhCloseQuery(q); }
            return uso;
        }

        // ---------------- Caminho do executável ----------------
        [DllImport("kernel32.dll")] static extern IntPtr OpenProcess(uint acesso, bool herdar, int pid);
        [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool QueryFullProcessImageName(IntPtr h, int opcoes, StringBuilder nome, ref int tam);

        static bool Intocavel(string nome) { return Regras.IntocaveisJogo.Contains(nome, StringComparer.OrdinalIgnoreCase); }

        static string Caminho(Process p)
        {
            if (Intocavel(p.ProcessName)) return null;   // nunca abrir o jogo protegido nem o anticheat
            IntPtr h = OpenProcess(0x1000, false, p.Id);   // acesso mínimo: só consultar informação limitada
            if (h == IntPtr.Zero) return null;
            try { var sb = new StringBuilder(1024); int n = sb.Capacity; return QueryFullProcessImageName(h, 0, sb, ref n) ? sb.ToString() : null; }
            finally { CloseHandle(h); }
        }

        // ---------------- Preferência de gráficos do Windows ----------------
        public static bool Forcado(string caminho)
        {
            return Convert.ToString(Util.RegGet(RegistryHive.CurrentUser, ChavePref, caminho)).Contains("GpuPreference=2;");
        }

        public static string Forcar(string caminho)
        {
            try
            {
                string atual = Util.RegGet(RegistryHive.CurrentUser, ChavePref, caminho) as string;
                App.Backup.SetSeNovo("gpu|" + caminho, atual ?? "(ausente)");
                string resto = Regex.Replace(atual ?? "", @"GpuPreference=\d+;", "");
                Util.RegSet(RegistryHive.CurrentUser, ChavePref, caminho, "GpuPreference=2;" + resto, RegistryValueKind.String);
                App.Log("Placa dedicada forçada: " + caminho);
                return null;
            }
            catch (Exception ex) { return ex.Message; }
        }

        public static int RestaurarTudo()
        {
            int n = 0;
            foreach (var k in App.Backup.Chaves("gpu|").ToList())
            {
                string caminho = k.Substring(4), v = App.Backup.Get(k, "(ausente)");
                if (v == "(ausente)") Util.RegDel(RegistryHive.CurrentUser, ChavePref, caminho);
                else Util.RegSet(RegistryHive.CurrentUser, ChavePref, caminho, v, RegistryValueKind.String);
                App.Backup.Del(k); n++;
            }
            return n;
        }

        // ---------------- Detecção ----------------
        static readonly Regex PastaDeJogo = new Regex(@"\\(steamapps\\common|Riot Games|Epic Games|GOG Galaxy\\Games|XboxGames)\\", RegexOptions.IgnoreCase);

        public static void Lembrar(string caminho)
        {
            var l = Lembrados();
            if (!l.Contains(caminho, StringComparer.OrdinalIgnoreCase)) { l.Add(caminho); App.Config.Set("gpu.jogos", string.Join("|", l)); }
        }

        static List<string> Lembrados() { return App.Config.Get("gpu.jogos", "").Split(new[] { '|' }, StringSplitOptions.RemoveEmptyEntries).ToList(); }

        // Jogos conhecidos (Tibia instalado, os que você escolheu) e os abertos agora. Demora cerca de 1 segundo.
        public static List<JogoGpu> Jogos(List<Placa> placas)
        {
            var jogos = new Dictionary<string, JogoGpu>(StringComparer.OrdinalIgnoreCase);
            Func<string, string, JogoGpu> Jogo = (caminho, nome) =>
            {
                JogoGpu j;
                if (!jogos.TryGetValue(caminho, out j)) jogos[caminho] = j = new JogoGpu { Caminho = caminho, Nome = nome, Forcado = Forcado(caminho) };
                return j;
            };
            if (File.Exists(CaminhoTibia)) Jogo(CaminhoTibia, "Tibia");
            foreach (var c in Lembrados().Where(File.Exists)) Jogo(c, Path.GetFileNameWithoutExtension(c));

            var uso = Uso3D();
            string escolhido = App.Config.Get("mj.jogo", "");
            foreach (var par in uso)
            {
                var placa = par.Value.Where(x => x.Value >= 3).OrderByDescending(x => x.Value)
                    .Select(x => placas.FirstOrDefault(p => p.Luid == x.Key)).FirstOrDefault(p => p != null);
                if (placa == null) continue;
                try
                {
                    var proc = Process.GetProcessById(par.Key);
                    JogoGpu j = null;
                    if (proc.ProcessName.Equals("client", StringComparison.OrdinalIgnoreCase))
                    {
                        // "client" é um nome genérico: só é o Tibia se a janela disser isso.
                        if (proc.MainWindowTitle.StartsWith("Tibia", StringComparison.OrdinalIgnoreCase) && File.Exists(CaminhoTibia)) j = Jogo(CaminhoTibia, "Tibia");
                    }
                    else
                    {
                        string caminho = Caminho(proc);
                        if (caminho != null && (jogos.ContainsKey(caminho) || PastaDeJogo.IsMatch(caminho) || proc.ProcessName.Equals(escolhido, StringComparison.OrdinalIgnoreCase)))
                            j = Jogo(caminho, proc.ProcessName);
                    }
                    if (j == null) continue;
                    // Se algum processo do jogo usa a dedicada, o jogo está certo.
                    if (j.UsandoPlaca == "" || placa.Dedicada) { j.UsandoPlaca = placa.Nome; j.NaIntegrada = !placa.Dedicada; }
                }
                catch (ArgumentException) { }          // o processo fechou
                catch (InvalidOperationException) { }
            }
            return jogos.Values.OrderBy(j => j.Nome).ToList();
        }

        public static string Descrever(JogoGpu j, string dedicada)
        {
            if (j.UsandoPlaca != "" && !j.NaIntegrada) return j.Nome + ": rodando na " + j.UsandoPlaca + ". Certo.";
            if (j.NaIntegrada && j.Forcado) return j.Nome + ": já está configurado para a " + dedicada + ", mas está na " + j.UsandoPlaca + ". Feche e abra o jogo. Se continuar, escolha a placa no Painel de Controle da NVIDIA (ou do fabricante).";
            if (j.NaIntegrada) return j.Nome + ": ATENÇÃO, rodando na " + j.UsandoPlaca + " e não na " + dedicada + ". Sugestão: usar a placa dedicada.";
            if (j.Forcado) return j.Nome + ": configurado para a " + dedicada + ". Abra o jogo para conferir.";
            return j.Nome + ": o Windows escolhe a placa sozinho. Sugestão: forçar a " + dedicada + ".";
        }
    }
}
