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
[assembly: System.Reflection.AssemblyVersion("1.0.0.0")]
[assembly: System.Reflection.AssemblyFileVersion("1.0.0.0")]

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

            if (args.Length >= 2 && args[0] == "--autoteste") { AutoTeste.Rodar(args[1]); return; }
            int aba = 0;
            if (args.Length >= 2 && args[0] == "--aba") int.TryParse(args[1], out aba);

            Application.ThreadException += (s, e) => { App.Log("Erro: " + e.Exception); MessageBox.Show("Erro inesperado: " + e.Exception.Message, "Otimizador"); };
            Application.Run(new MainForm(aba));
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
