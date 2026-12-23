using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;

namespace Otimizador
{
    partial class MainForm
    {
        CheckBox chkPartida, chkEconomia, chkDownloads; Label lblPartida; TextBox txtPartida; ListView lvChecagem;
        Sessao sessao; int semJogo, voltasPartida;

        static string ArquivoPartida { get { return Path.Combine(App.PastaDados, "ultima-partida.txt"); } }

        CheckBox Opcao(string chave, string texto)
        {
            var c = new CheckBox { Text = texto, AutoSize = true, Checked = App.Config.Get(chave, "1") == "1" };
            c.CheckedChanged += (s, e) => App.Config.Set(chave, c.Checked ? "1" : "0");
            return c;
        }

        void MontarPartida()
        {
            var p = NovaAba("Durante o jogo");
            var topo = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Padding = new Padding(8) };
            topo.Controls.Add(Texto("Com o Otimizador aberto (pode ficar minimizado), ele percebe o jogo e age só no que está em volta. O jogo e o anticheat não são tocados.", true));
            chkPartida = Opcao("partida.auto", "Ligar automaticamente quando um jogo abrir, medir a conexão e o PC e mostrar o relatório no fim");
            chkEconomia = Opcao("partida.eco", "Colocar navegadores, sincronizadores e atualizadores em modo de eficiência (sem fechar)");
            chkDownloads = Opcao("partida.downloads", "Pausar o OneDrive e os downloads do Windows durante a partida");
            topo.Controls.Add(chkPartida); topo.Controls.Add(chkEconomia); topo.Controls.Add(chkDownloads);
            lblPartida = Texto("", true); topo.Controls.Add(lblPartida);
            topo.Controls.Add(Texto("Reconhece Dota 2, CS2, GTA V, Tibia, VALORANT, LoL, Fortnite, Apex, PUBG e R6. Para outro jogo, escolha o processo na aba Modo Jogo."));

            var meio = Barra(DockStyle.Top);
            meio.Controls.Add(Botao("Checar antes de jogar", (s, e) => Checar()));
            meio.Controls.Add(Botao("Abrir configurações de tela", (s, e) => System.Diagnostics.Process.Start("ms-settings:display")));

            lvChecagem = NovaLista("Status", 90, "Item", 260, "Situação", 640);
            lvChecagem.Dock = DockStyle.Top; lvChecagem.Height = 140;
            txtPartida = new TextBox { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, BackColor = SystemColors.Window };
            txtPartida.Text = File.Exists(ArquivoPartida) ? File.ReadAllText(ArquivoPartida) : "O relatório da próxima partida aparece aqui.";

            // Ordem inversa: o último adicionado fica no topo.
            p.Controls.Add(txtPartida); p.Controls.Add(lvChecagem); p.Controls.Add(meio); p.Controls.Add(topo);
            txtPartida.BringToFront();
            lblPartida.Text = "Nenhum jogo aberto.";

            // Sobra de uma partida interrompida (programa fechado à força).
            Economia.Restaurar(); Downloads.Retomar();
            Shown += (s, e) => Checar();
        }

        void Checar()
        {
            lvChecagem.Items.Clear();
            foreach (var x in Checagem.Executar()) lvChecagem.Items.Add(new ListViewItem(x) { BackColor = Cor(x[0]) });
        }

        // Chamada pelo relógio da janela.
        void TiquePartida(double cpu, double usoRam)
        {
            voltasPartida++;
            if (sessao != null) sessao.Amostra(cpu, usoRam);
            if (voltasPartida % 3 != 0) return;

            string jogo = chkPartida.Checked ? Sessao.JogoAberto() : null;
            if (sessao == null)
            {
                if (jogo != null) IniciarPartida(jogo);
                return;
            }
            if (jogo == null) { if (++semJogo >= 3 || !chkPartida.Checked) EncerrarPartida(true); return; }
            semJogo = 0;
            if (chkEconomia.Checked && voltasPartida % 15 == 0) Economia.Aplicar();
        }

        void IniciarPartida(string jogo)
        {
            sessao = new Sessao(jogo); semJogo = 0;
            App.Log("Partida iniciada: " + jogo);
            int n = chkEconomia.Checked ? Economia.Aplicar() : 0;
            if (chkDownloads.Checked) ThreadPool.QueueUserWorkItem(_ => { try { Downloads.Pausar(); } catch (Exception ex) { App.Log("Pausar downloads: " + ex.Message); } });
            lblPartida.Text = jogo + " aberto. Medindo" + (n > 0 ? "; " + n + " processo(s) de fundo em modo de eficiência" : "") + ".";
        }

        void EncerrarPartida(bool relatorio)
        {
            if (sessao == null) return;
            var fim = sessao; sessao = null;
            Economia.Restaurar(); Downloads.Retomar();
            lblPartida.Text = "Nenhum jogo aberto. Tudo voltou como estava.";
            App.Log("Partida encerrada: " + fim.Jogo);
            if (!relatorio || fim.Segundos < 60) return;
            txtPartida.Text = fim.Relatorio();
            try { File.WriteAllText(ArquivoPartida, txtPartida.Text); } catch (IOException ex) { App.Log(ex.Message); }
        }
    }
}
