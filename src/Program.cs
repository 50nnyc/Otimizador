using System;
using System.IO;
using System.Linq;
using System.Security.Principal;
using System.Text;
using System.Windows.Forms;
using Microsoft.Win32;

[assembly: System.Reflection.AssemblyTitle("Otimizador")]
[assembly: System.Reflection.AssemblyProduct("Otimizador")]
[assembly: System.Reflection.AssemblyDescription("Otimizador de PC para jogos")]

namespace Otimizador
{
    static class Program
    {
        [STAThread]
        static void Main(string[] args)
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            App.Admin = new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator);
            App.Config = new Store("config.txt");
            App.Backup = new Store("backup.txt");
            // 1.2.0: a liberação automática de RAM no Modo Jogo passa a vir desligada, também para quem já usava (uma única vez).
            if (!App.Config.Tem("migrado.1.2")) { App.Config.Set("mj.ram", "0"); App.Config.Set("migrado.1.2", "1"); }

            Atualizacao.LimparSobras();
            if (args.Length >= 2 && args[0] == "--autoteste") { AutoTeste.Rodar(args[1]); return; }
            int aba = 0;
            if (args.Length >= 2 && args[0] == "--aba") int.TryParse(args[1], out aba);

            Application.ThreadException += (s, e) => { App.Log("Erro: " + e.Exception); MessageBox.Show("Erro inesperado: " + e.Exception.Message, "Otimizador"); };
            var janela = new MainForm(aba);
            if (args.Length >= 1 && args[0] == "--desinstalar") janela.Shown += (s, e) => janela.Desinstalar();
            Application.Run(janela);
        }
    }

    // Teste sem tela: só leituras + teste de gravar/desfazer numa chave de teste do registro.
    static class AutoTeste
    {
        public static void Rodar(string arquivo)
        {
            var sb = new StringBuilder();
            Action<string, Func<string>> T = (nome, f) =>
            {
                var sw = System.Diagnostics.Stopwatch.StartNew();
                try { sb.AppendLine("[OK]   " + nome + " (" + sw.ElapsedMilliseconds + " ms): " + f()); }
                catch (Exception ex) { sb.AppendLine("[FALHA] " + nome + ": " + ex); }
            };
            T("Memória", () => { ulong t, l; Native.Memoria(out t, out l); return Util.Fmt(t - l) + " de " + Util.Fmt(t); });
            T("CPU", () => { Native.CpuPercent(); System.Threading.Thread.Sleep(500); return Native.CpuPercent().ToString("N0") + "%"; });
            T("Memória privada", () => Native.PrivateWS().Count + " processos");
            T("Plano ativo", () => { string n; string g = Otimizacoes.PlanoAtivo(out n); return g + " (" + n + ") desempenho=" + Otimizacoes.PlanoEhDesempenho(); });
            T("Placa de vídeo dos jogos", () =>
            {
                var p = PlacaVideo.Placas();
                return string.Join(", ", p.Select(x => x.Nome + (x.Dedicada ? " (dedicada)" : " (integrada)"))) + "\n        "
                    + string.Join("\n        ", PlacaVideo.Jogos(p).Select(j => j.Nome + " | usando=" + j.UsandoPlaca + " | forçado=" + j.Forcado));
            });
            T("Otimizações",() => string.Join(" | ", Otimizacoes.Todas().Select(o => o.Id + "=" + o.Ativa())));
            T("Inicialização", () => { var l = Inicializacao.Listar(); return l.Count + " itens, " + l.Count(i => i.Habilitado) + " ativos: " + string.Join(", ", l.Take(6).Select(i => i.Nome + (i.Habilitado ? "" : "(off)"))); });
            T("Tarefas", () => { var l = Tarefas.Listar(); return l.Count + " tarefas fora de \\Microsoft; alertas: " + string.Join(", ", l.Where(x => x.Nivel != "").Select(x => x.Nome + "=" + x.Nivel)); });
            T("Defender exclusões", () => Defender.Exclusoes().Count.ToString());
            T("Defender ameaças", () => Defender.Ameacas().Count.ToString());
            T("Diagnóstico", () => string.Join("\n        ", Diagnostico.Executar().Select(d => d.Status + " | " + d.Item + " | " + d.Valor)));
            T("Segurança", () => { var l = Seguranca.Verificar(); return l.Count + " achados\n        " + string.Join("\n        ", l.Select(a => a.Nivel + " | " + a.Cat + " | " + a.Titulo)); });

            T("Limpeza: detectar e apagar só o cache (pastas falsas)", () =>
            {
                string local = Limpeza.Local, roaming = Limpeza.Roaming, win = Limpeza.Windows;
                string raiz = Path.Combine(Path.GetTempPath(), "OtimizadorTeste-" + Guid.NewGuid().ToString("N"));
                try
                {
                    Limpeza.Local = Path.Combine(raiz, "Local"); Limpeza.Roaming = Path.Combine(raiz, "Roaming"); Limpeza.Windows = Path.Combine(raiz, "Windows");
                    Func<string, string> criar = p => { string c = Path.Combine(raiz, p); Directory.CreateDirectory(Path.GetDirectoryName(c)); File.WriteAllBytes(c, new byte[1000]); return c; };
                    Func<string, string> antigo = p => { string c = criar(p); File.SetCreationTimeUtc(c, DateTime.UtcNow.AddDays(-3)); File.SetLastWriteTimeUtc(c, DateTime.UtcNow.AddDays(-3)); return c; };
                    var cache = new[] { criar(@"Local\Spotify\Data\ab\musica.file"), criar(@"Roaming\discord\Cache\Cache_Data\f_1"), criar(@"Roaming\deezer-desktop\Code Cache\js\x"),
                        criar(@"Local\Google\Chrome\User Data\Default\Cache\c"), criar(@"Local\Opera Software\Opera GX Stable\Cache\c"), criar(@"Local\NVIDIA\DXCache\s"),
                        criar(@"Local\Steam\htmlcache\Default\Cache\c"), criar(@"Local\npm-cache\_cacache\n"), criar(@"Local\CrashDumps\d.dmp"),
                        criar(@"Local\Microsoft\Windows\Explorer\thumbcache_96.db"), antigo(@"Local\Temp\velho.tmp"), antigo(@"Windows\Temp\velho.tmp") };
                    var manter = new[] { criar(@"Local\Spotify\prefs"), criar(@"Roaming\discord\Local Storage\leveldb\000.ldb"), criar(@"Roaming\deezer-desktop\IndexedDB\y"),
                        criar(@"Local\Google\Chrome\User Data\Default\Login Data"), criar(@"Local\Google\Chrome\User Data\Default\Network\Cookies"),
                        criar(@"Local\Steam\htmlcache\Default\Network\Cookies"), criar(@"Local\npm-cache\outro"), criar(@"Local\Microsoft\Windows\Explorer\outro.dat"),
                        criar(@"Local\Temp\novo.tmp"), criar(@"Local\Packages\5319275A.WhatsAppDesktop_x\LocalState\foto.jpg") };
                    var apps = Limpeza.Detectar();
                    long total = 0;
                    foreach (var a in apps) { int f; total += Limpeza.Limpar(a, out f); }
                    var sobrou = cache.Where(File.Exists).ToList(); var sumiu = manter.Where(x => !File.Exists(x)).ToList();
                    return apps.Count + " itens, " + total + " bytes" + (sobrou.Count == 0 && sumiu.Count == 0 ? " | cache apagado, dados mantidos (correto)" : " | ERRADO: sobrou " + string.Join(";", sobrou) + " sumiu " + string.Join(";", sumiu));
                }
                finally { Limpeza.Local = local; Limpeza.Roaming = roaming; Limpeza.Windows = win; try { Directory.Delete(raiz, true); } catch { } }
            });
            T("Limpeza: o que seria apagado neste PC (só leitura)", () => string.Join(" | ", Limpeza.Detectar().Select(a => a.Nome + "=" + Util.Fmt(a.Bytes))));
            T("Atualização: assinatura", Atualizacao.AutoTeste);
            T("Regras extras: leitura", () =>
            {
                var r = RegrasExtras.Ler(Encoding.UTF8.GetBytes("# c\ndata=2026-12-23\nminerador=ameaca-teste\ncomando=ab\nporta=1234\n"));
                var antes = BancoAmeacas.Extras; BancoAmeacas.Extras = r;
                bool ok = r.Total == 2 && Regras.EhMinerador("x AMEACA-TESTE y") && Regras.EhPortaSuspeita(1234) && Regras.EhPortaSuspeita(3333) && !Regras.EhMinerador("notepad");
                BancoAmeacas.Extras = antes;
                return ok ? "regras somadas às do programa (correto)" : "ERRADO: " + r.Total;
            });

            T("Partida: modo de eficiência num processo de teste", () =>
            {
                var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("ping.exe", "-n 30 127.0.0.1") { CreateNoWindow = true, UseShellExecute = false });
                try
                {
                    bool a = Economia.Definir(p.Id, true); p.Refresh(); var durante = p.PriorityClass;
                    bool b = Economia.Definir(p.Id, false); p.Refresh(); var depois = p.PriorityClass;
                    return (a && b && durante == System.Diagnostics.ProcessPriorityClass.BelowNormal && depois == System.Diagnostics.ProcessPriorityClass.Normal ? "correto: " : "ERRADO: ") + durante + " -> " + depois;
                }
                finally { p.Kill(); }
            });
            T("Partida: veredito da rede", () =>
            {
                Func<long, int, System.Collections.Generic.List<long>> fixo = (v, n) => Enumerable.Repeat(v, n).ToList();
                var ruim = fixo(20, 40); ruim.AddRange(fixo(-1, 10));
                return "rede local ruim: " + Sessao.VereditoRede(ruim, fixo(30, 50)) + "\n        operadora: " + Sessao.VereditoRede(fixo(2, 50), ruim) + "\n        boa: " + Sessao.VereditoRede(fixo(2, 50), fixo(30, 50));
            });
            T("Partida: checagem antes de jogar", () => string.Join("\n        ", Checagem.Executar().Select(x => string.Join(" | ", x))));
            T("Partida: medições reais de 30 s", () =>
            {
                var s = new Sessao("teste");
                for (int i = 0; i < 15; i++) { s.Amostra(50, 50); System.Threading.Thread.Sleep(2000); }
                return "jogo aberto = " + (Sessao.JogoAberto() ?? "nenhum") + "\n" + s.Relatorio();
            });

            // Gravar e desfazer, numa chave de teste (não mexe em configuração real).
            App.Backup = new Store("backup-teste.txt");
            T("Registro: gravar e desfazer", () =>
            {
                const string k = @"Software\OtimizadorTeste";
                Otimizacoes.MudarTeste(k);
                int v = Convert.ToInt32(Util.RegGet(RegistryHive.CurrentUser, k, "Valor"));
                Otimizacoes.DesfazerTeste();
                object depois = Util.RegGet(RegistryHive.CurrentUser, k, "Valor");
                Registry.CurrentUser.DeleteSubKeyTree(k, false);
                return "gravou " + v + ", depois de desfazer = " + (depois == null ? "ausente (correto)" : "ERRADO: " + depois);
            });
            T("Placa de vídeo: forçar e restaurar", () =>
            {
                const string falso = @"C:\OtimizadorTeste\jogo.exe";
                string r = PlacaVideo.Forcar(falso);
                bool ligado = PlacaVideo.Forcado(falso);
                int n = PlacaVideo.RestaurarTudo();
                return (r ?? "ok") + ", forçado=" + ligado + ", restaurados=" + n + ", depois=" + (PlacaVideo.Forcado(falso) ? "ERRADO" : "ausente (correto)");
            });
            T("Inicialização: desativar e restaurar", () =>
            {
                var i = new ItemInicio { Nome = "ItemDeTeste", AprovHive = RegistryHive.CurrentUser, AprovPath = @"Software\OtimizadorTeste\StartupApproved" };
                string r = Inicializacao.Definir(i, false);
                var b = (byte[])Util.RegGet(RegistryHive.CurrentUser, i.AprovPath, i.Nome);
                int n = Inicializacao.RestaurarTudo();
                object depois = Util.RegGet(RegistryHive.CurrentUser, i.AprovPath, i.Nome);
                Registry.CurrentUser.DeleteSubKeyTree(@"Software\OtimizadorTeste", false);
                return (r ?? "ok") + ", byte0=" + b[0] + " (3=desativado), restaurados=" + n + ", depois=" + (depois == null ? "ausente (correto)" : "ERRADO");
            });
            try { File.Delete(Path.Combine(App.PastaDados, "backup-teste.txt")); } catch { }
            File.WriteAllText(arquivo, sb.ToString(), new UTF8Encoding(true));
        }
    }
}
