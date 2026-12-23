using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Microsoft.Win32;

namespace Otimizador
{
    // Durante o jogo. Regra: nunca abrir nem mexer no processo do jogo ou do anticheat, só no que roda em volta.
    static class Economia
    {
        // Lista fechada de programas de fundo. Ficam de fora de propósito: jogos, anticheat, lançadores
        // (o jogo herdaria a prioridade baixa), Discord, OBS, Spotify e drivers.
        static readonly string[] Fundo = { "chrome", "msedge", "msedgewebview2", "firefox", "opera", "brave", "OneDrive", "Dropbox", "GoogleDriveFS",
            "Teams", "ms-teams", "WhatsApp", "Telegram", "Skype", "AdobeARM", "Adobe Desktop Service", "CCXProcess", "PhoneExperienceHost", "Widgets", "SearchIndexer" };

        [DllImport("kernel32.dll")] static extern IntPtr OpenProcess(uint acesso, bool herdar, int pid);
        [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
        [DllImport("kernel32.dll")] static extern bool SetPriorityClass(IntPtr h, uint classe);
        [DllImport("kernel32.dll")] static extern uint GetPriorityClass(IntPtr h);
        [StructLayout(LayoutKind.Sequential)] struct Estrangulamento { public uint Versao, Controle, Estado; }
        [DllImport("kernel32.dll")] static extern bool SetProcessInformation(IntPtr h, int classe, ref Estrangulamento info, int tamanho);

        const uint Normal = 0x20, AbaixoDoNormal = 0x4000;

        // Só muda quem está em prioridade Normal, para saber exatamente para onde voltar.
        public static bool Definir(int pid, bool economizar)
        {
            IntPtr h = OpenProcess(0x0200 | 0x1000, false, pid);
            if (h == IntPtr.Zero) return false;
            try
            {
                if (GetPriorityClass(h) != (economizar ? Normal : AbaixoDoNormal)) return false;
                var e = new Estrangulamento { Versao = 1, Controle = economizar ? 1u : 0u, Estado = economizar ? 1u : 0u };
                SetProcessInformation(h, 4, ref e, Marshal.SizeOf(e));   // "modo de eficiência" (EcoQoS)
                return SetPriorityClass(h, economizar ? AbaixoDoNormal : Normal);
            }
            finally { CloseHandle(h); }
        }

        // Chamada várias vezes na partida: pega também o que abrir depois.
        public static int Aplicar()
        {
            var mudados = Guardados();
            foreach (var nome in Fundo)
                foreach (var p in Process.GetProcessesByName(nome))
                {
                    if (nome.Equals(App.Config.Get("mj.jogo", ""), StringComparison.OrdinalIgnoreCase)) continue;
                    if (Definir(p.Id, true)) mudados.Add(p.Id + ":" + p.ProcessName);
                }
            App.Config.Set("partida.economia", string.Join("|", mudados));
            return mudados.Count;
        }

        static List<string> Guardados() { return App.Config.Get("partida.economia", "").Split(new[] { '|' }, StringSplitOptions.RemoveEmptyEntries).ToList(); }

        public static void Restaurar()
        {
            foreach (var item in Guardados())
            {
                var x = item.Split(':'); int pid;
                if (x.Length != 2 || !int.TryParse(x[0], out pid)) continue;
                try { if (Process.GetProcessById(pid).ProcessName == x[1]) Definir(pid, false); }
                catch (ArgumentException) { }   // já fechou
            }
            App.Config.Del("partida.economia");
        }
    }

    // ---------------- OneDrive e downloads do Windows, parados só durante a partida ----------------
    static class Downloads
    {
        public static void Pausar()
        {
            // Com atualização sendo instalada não se mexe.
            if (Process.GetProcessesByName("TiWorker").Length == 0)
                foreach (var s in new[] { "wuauserv", "BITS", "DoSvc" }) Util.Run("sc.exe", "stop " + s, 15000);   // o Windows religa sozinho depois
            var od = Process.GetProcessesByName("OneDrive").FirstOrDefault();
            if (od == null) return;
            try
            {
                string exe = od.MainModule.FileName;
                App.Config.Set("partida.onedrive", exe);
                Util.Run(exe, "/shutdown", 15000);
            }
            catch (Exception ex) { App.Log("OneDrive: " + ex.Message); }
        }

        public static void Retomar()
        {
            string exe = App.Config.Get("partida.onedrive", "");
            if (exe == "") return;
            // Pelo Explorer, para o OneDrive não abrir como administrador (ele se recusa).
            if (File.Exists(exe)) Process.Start("explorer.exe", "\"" + exe + "\"");
            App.Config.Del("partida.onedrive");
        }
    }

    // ---------------- Uma partida: medições e relatório ----------------
    class Sessao
    {
        static readonly Dictionary<string, string> Conhecidos = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "dota2", "Dota 2" }, { "cs2", "Counter-Strike 2" }, { "GTA5", "GTA V" }, { "GTA5_Enhanced", "GTA V" }, { "VALORANT-Win64-Shipping", "VALORANT" },
            { "League of Legends", "League of Legends" }, { "FortniteClient-Win64-Shipping", "Fortnite" }, { "r5apex", "Apex Legends" }, { "r5apex_dx12", "Apex Legends" },
            { "TslGame", "PUBG" }, { "RainbowSix", "Rainbow Six Siege" }, { "Tibia", "Tibia" }
        };

        // Só lista nomes e títulos de janela: não abre o processo do jogo.
        public static string JogoAberto()
        {
            string escolhido = App.Config.Get("mj.jogo", "");
            foreach (var p in Process.GetProcesses())
            {
                string nome;
                if (Conhecidos.TryGetValue(p.ProcessName, out nome)) return nome;
                if (escolhido != "" && p.ProcessName.Equals(escolhido, StringComparison.OrdinalIgnoreCase)) return escolhido;
                if (p.ProcessName == "client" && p.MainWindowTitle.StartsWith("Tibia")) return "Tibia";
            }
            return null;
        }

        public readonly string Jogo;
        public readonly DateTime Inicio = DateTime.Now;
        readonly object trava = new object();
        readonly List<double> cpu = new List<double>(), ram = new List<double>(), gpuUso = new List<double>(), gpuTemp = new List<double>();
        readonly List<long> roteador = new List<long>(), internet = new List<long>();   // -1 = perdido
        int amostrasGpu, amostrasQuente, voltas, ocupado;
        readonly string gateway = Gateway(), smi = Diagnostico.NvidiaSmi();

        public Sessao(string jogo) { Jogo = jogo; }

        static string Gateway()
        {
            foreach (var n in NetworkInterface.GetAllNetworkInterfaces().Where(n => n.OperationalStatus == OperationalStatus.Up))
                foreach (var g in n.GetIPProperties().GatewayAddresses)
                    if (g.Address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork && g.Address.ToString() != "0.0.0.0") return g.Address.ToString();
            return null;
        }

        static long Ping_(string destino)
        {
            try { using (var p = new Ping()) { var r = p.Send(destino, 1000); return r.Status == IPStatus.Success ? r.RoundtripTime : -1; } }
            catch (PingException) { return -1; }
        }

        public void Amostra(double usoCpu, double usoRam)
        {
            lock (trava) { cpu.Add(usoCpu); ram.Add(usoRam); }
            if (Interlocked.Exchange(ref ocupado, 1) == 1) return;
            ThreadPool.QueueUserWorkItem(_ =>
            {
                try
                {
                    long r = gateway == null ? -1 : Ping_(gateway), i = Ping_("1.1.1.1");
                    lock (trava) { if (gateway != null) roteador.Add(r); internet.Add(i); }
                    if (smi != null && voltas++ % 5 == 0) LerPlaca();
                }
                catch (Exception ex) { App.Log("Medição: " + ex.Message); }
                finally { ocupado = 0; }
            });
        }

        // O nvidia-smi usa ponto decimal, qualquer que seja o idioma do Windows.
        public static bool Numero(string s, out double v) { return double.TryParse(s.Trim(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out v); }

        void LerPlaca()
        {
            var p = Util.Run(smi, "--query-gpu=temperature.gpu,utilization.gpu,clocks_throttle_reasons.active --format=csv,noheader,nounits", 8000).Split('\n')[0].Split(',');
            double t, u;
            if (p.Length < 3 || !Numero(p[0], out t) || !Numero(p[1], out u)) return;
            ulong motivos = 0;
            try { motivos = Convert.ToUInt64(p[2].Trim(), 16); } catch (FormatException) { }
            lock (trava) { gpuTemp.Add(t); gpuUso.Add(u); amostrasGpu++; if ((motivos & 0x60) != 0) amostrasQuente++; }   // 0x20 e 0x40 = redução por temperatura
        }

        static double Perda(List<long> l) { return l.Count == 0 ? 0 : 100.0 * l.Count(x => x < 0) / l.Count; }
        static double Media(List<long> l) { var ok = l.Where(x => x >= 0).ToList(); return ok.Count == 0 ? -1 : ok.Average(); }
        // Variação média entre um ping e o seguinte.
        static double Variacao(List<long> l) { var ok = l.Where(x => x >= 0).ToList(); return ok.Count < 2 ? 0 : ok.Skip(1).Select((x, i) => (double)Math.Abs(x - ok[i])).Average(); }

        public static string VereditoRede(List<long> roteador, List<long> internet)
        {
            if (internet.Count < 10) return "partida curta demais para avaliar";
            bool roteadorResponde = roteador.Any(x => x >= 0);
            if (roteadorResponde && (Perda(roteador) > 2 || Media(roteador) > 15)) return "o problema está na SUA REDE (Wi-Fi, cabo ou roteador). Se usa Wi-Fi, teste com cabo.";
            if (Perda(internet) > 2 || Variacao(internet) > 15) return "a sua rede local está bem; a oscilação está na OPERADORA ou no caminho até a internet.";
            return "conexão estável. Se travou, a causa mais provável é o PC ou o servidor do jogo.";
        }

        static string Linha(string nome, List<long> l)
        {
            if (!l.Any(x => x >= 0)) return nome + ": não respondeu ao teste";
            return nome + ": " + Media(l).ToString("N0") + " ms em média, variação " + Variacao(l).ToString("N0") + " ms, perda " + Perda(l).ToString("N1") + "%";
        }

        public string Relatorio()
        {
            lock (trava)
            {
                var s = new StringBuilder();
                s.AppendLine(Jogo + " — " + Inicio.ToString("dd/MM HH:mm") + ", " + (int)(DateTime.Now - Inicio).TotalMinutes + " minuto(s)");
                s.AppendLine();
                s.AppendLine("CONEXÃO");
                s.AppendLine("  " + Linha("Roteador", roteador));
                s.AppendLine("  " + Linha("Internet", internet));
                s.AppendLine("  Conclusão: " + VereditoRede(roteador, internet));
                s.AppendLine();
                s.AppendLine("COMPUTADOR");
                var avisos = new List<string>();
                if (cpu.Count > 0)
                {
                    s.AppendLine("  Processador: " + cpu.Average().ToString("N0") + "% em média, pico " + cpu.Max().ToString("N0") + "%");
                    s.AppendLine("  Memória: " + ram.Average().ToString("N0") + "% em média, pico " + ram.Max().ToString("N0") + "%");
                    if (cpu.Count(x => x > 90) > cpu.Count / 4) avisos.Add("O processador passou de 90% boa parte do tempo: feche o que puder ou reduza distância de visão e quantidade de objetos no jogo.");
                    if (ram.Count(x => x > 90) > ram.Count / 4) avisos.Add("A memória ficou acima de 90%: feche programas; mais RAM ajudaria.");
                }
                if (amostrasGpu > 0)
                {
                    s.AppendLine("  Placa de vídeo: uso " + gpuUso.Average().ToString("N0") + "% em média, " + gpuTemp.Average().ToString("N0") + " °C (pico " + gpuTemp.Max().ToString("N0") + " °C)");
                    if (amostrasQuente > amostrasGpu / 10) avisos.Add("A placa de vídeo ESQUENTOU e reduziu a velocidade: limpe o pó e melhore a ventilação.");
                    else if (gpuUso.Average() > 95) avisos.Add("A placa de vídeo ficou no limite: para mais FPS, baixe resolução, sombras ou anti-aliasing.");
                }
                else s.AppendLine("  Placa de vídeo: sem medição (só há leitura para NVIDIA)");
                foreach (var a in avisos) s.AppendLine("  • " + a);
                if (avisos.Count == 0) s.AppendLine("  Nenhum gargalo claro nas medições.");
                return s.ToString().Replace("\r\n", "\n").Replace("\n", "\r\n");
            }
        }

        public int Segundos { get { return (int)(DateTime.Now - Inicio).TotalSeconds; } }
    }

    // ---------------- Checagem antes de jogar (só lê) ----------------
    static class Checagem
    {
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct Modo
        {
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Dispositivo;
            public short Versao, VersaoDriver, Tamanho, Extra; public int Campos, X, Y, Orientacao, Fixa;
            public short Cor, Duplex, ResY, TT, Agrupar;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Formulario;
            public short Dpi; public int Bits, Largura, Altura, Flags, Frequencia, Icm, Intencao, Midia, Dither, R1, R2, PanX, PanY;
        }
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool EnumDisplaySettings(string tela, int indice, ref Modo modo);

        static string Ler(RegistryHive hive, string caminho, string nome) { return Convert.ToString(Util.RegGet(hive, caminho, nome)); }

        public static List<string[]> Executar()
        {
            var l = new List<string[]>();
            Action<bool, string, string> add = (ok, item, detalhe) => l.Add(new[] { ok ? "OK" : "Atenção", item, detalhe });

            int n = 1;
            foreach (var tela in System.Windows.Forms.Screen.AllScreens)
            {
                var atual = new Modo(); atual.Tamanho = (short)Marshal.SizeOf(typeof(Modo));
                if (!EnumDisplaySettings(tela.DeviceName, -1, ref atual)) continue;
                int max = atual.Frequencia; var m = atual;
                for (int i = 0; EnumDisplaySettings(tela.DeviceName, i, ref m); i++)
                    if (m.Largura == atual.Largura && m.Altura == atual.Altura && m.Frequencia > max) max = m.Frequencia;
                string v = atual.Largura + "x" + atual.Altura + " a " + atual.Frequencia + " Hz";
                // 59 e 60 (ou 143 e 144) são o mesmo modo.
                add(max - atual.Frequencia <= 1, "Monitor " + n++, max - atual.Frequencia <= 1 ? v + " (máximo)" : v + ", mas aceita " + max + " Hz. Mude em Configurações > Tela > Tela avançada.");
            }

            bool modoJogo = Ler(RegistryHive.CurrentUser, @"Software\Microsoft\GameBar", "AutoGameModeEnabled") != "0";
            add(modoJogo, "Modo de Jogo do Windows", modoJogo ? "Ligado" : "Desligado. Ligue em Configurações > Jogos > Modo de Jogo.");
            string hags = Ler(RegistryHive.LocalMachine, @"SYSTEM\CurrentControlSet\Control\GraphicsDrivers", "HwSchMode");
            add(hags != "1", "Agendamento de GPU por hardware", hags == "2" ? "Ligado" : hags == "1" ? "Desligado. Fica em Configurações > Tela > Gráficos." : "Padrão da placa");
            bool janela = !Ler(RegistryHive.CurrentUser, @"Software\Microsoft\DirectX\UserGpuPreferences", "DirectXUserGlobalSettings").Contains("SwapEffectUpgradeEnable=0");
            add(janela, "Otimizações para jogos em janela", janela ? "Ligadas (ou padrão do Windows)" : "Desligadas. Ligue em Configurações > Tela > Gráficos.");
            if (System.Windows.Forms.SystemInformation.PowerStatus.PowerLineStatus == System.Windows.Forms.PowerLineStatus.Offline)
                add(false, "Energia", "Notebook na bateria: ligue o carregador para jogar.");
            return l;
        }
    }
}
