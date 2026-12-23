using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;

namespace Otimizador
{
    partial class MainForm : Form
    {
        readonly TabControl abas = new TabControl { Dock = DockStyle.Fill };
        readonly ToolStripStatusLabel stCpu = new ToolStripStatusLabel(), stRam = new ToolStripStatusLabel(), stMsg = new ToolStripStatusLabel { Spring = true, TextAlign = ContentAlignment.MiddleLeft };
        readonly System.Windows.Forms.Timer relogio = new System.Windows.Forms.Timer { Interval = 3000 };
        int ocupados;

        // ---------- utilitários de tela ----------
        static ListView NovaLista(params object[] colunas)
        {
            var lv = new ListView { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, GridLines = true, HideSelection = false };
            for (int i = 0; i < colunas.Length; i += 2) lv.Columns.Add((string)colunas[i], (int)colunas[i + 1]);
            return lv;
        }
        static FlowLayoutPanel Barra(DockStyle d) { return new FlowLayoutPanel { Dock = d, AutoSize = true, Padding = new Padding(4), WrapContents = true }; }
        static Button Botao(string texto, EventHandler acao)
        {
            var b = new Button { Text = texto, AutoSize = true, Height = 32, Padding = new Padding(6, 2, 6, 2), Margin = new Padding(3) };
            b.Click += acao; return b;
        }
        static Label Texto(string t, bool negrito = false)
        {
            return new Label { Text = t, AutoSize = true, MaximumSize = new Size(900, 0), Margin = new Padding(6, 6, 6, 2), Font = negrito ? new Font(SystemFonts.MessageBoxFont, FontStyle.Bold) : SystemFonts.MessageBoxFont };
        }
        static Color Cor(string nivel)
        {
            switch (nivel)
            {
                case "Alto": case "Problema": return Color.MistyRose;
                case "Médio": case "Atenção": return Color.FromArgb(255, 246, 213);
                case "OK": return Color.Honeydew;
                default: return SystemColors.Window;
            }
        }
        void Aviso(string t) { MessageBox.Show(this, t, "Otimizador", MessageBoxButtons.OK, MessageBoxIcon.Information); }
        bool Confirma(string t) { return MessageBox.Show(this, t, "Confirmar", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) == DialogResult.Yes; }
        TabPage NovaAba(string t) { var p = new TabPage(t) { UseVisualStyleBackColor = true }; abas.TabPages.Add(p); return p; }

        // Roda um trabalho fora da tela e volta para a tela quando terminar.
        void EmSegundoPlano<T>(string mensagem, Func<T> trabalho, Action<T> depois)
        {
            ocupados++; stMsg.Text = mensagem; UseWaitCursor = true;
            ThreadPool.QueueUserWorkItem(_ =>
            {
                T r = default(T); Exception erro = null;
                try { r = trabalho(); } catch (Exception ex) { erro = ex; }
                if (!IsHandleCreated || IsDisposed) return;
                try
                {
                    BeginInvoke((Action)(() =>
                    {
                        ocupados--; if (ocupados == 0) { UseWaitCursor = false; stMsg.Text = "Pronto."; }
                        if (erro != null) { App.Log("Erro: " + erro); Aviso("Erro: " + erro.Message); }
                        else depois(r);
                    }));
                }
                catch { }
            });
        }

        // Antes da primeira mudança da sessão: ponto de restauração do Windows.
        void ComPontoRestauracao(Action acao)
        {
            EmSegundoPlano("Criando ponto de restauração do Windows (pode levar até 1 minuto)...", () => App.GarantirPontoRestauracao(), r =>
            {
                if (r != null && !Confirma(r + "\n\nContinuar mesmo assim? (as mudanças deste app continuam reversíveis pelo botão Restaurar tudo)")) return;
                acao();
            });
        }

        public MainForm(int abaInicial)
        {
            Text = "Otimizador " + Versao.Atual + (App.Admin ? "" : "  (SEM administrador: várias funções ficam limitadas)");
            Size = new Size(1100, 720); MinimumSize = new Size(820, 520); StartPosition = FormStartPosition.CenterScreen;
            Font = SystemFonts.MessageBoxFont;

            var menu = new MenuStrip();
            var mApp = new ToolStripMenuItem("Otimizador");
            mApp.DropDownItems.Add("Instalar no PC (atalhos na Área de Trabalho e Menu Iniciar)", null, (s, e) => Instalar());
            mApp.DropDownItems.Add("Restaurar tudo (desfazer as mudanças deste app)", null, (s, e) => RestaurarTudo());
            mApp.DropDownItems.Add("Verificar atualizações (versão atual: " + Versao.Atual + ")", null, (s, e) => VerificarAtualizacao(true));
            mApp.DropDownItems.Add("Abrir registro de ações", null, (s, e) => { Directory.CreateDirectory(App.PastaDados); Process.Start("explorer.exe", "\"" + App.PastaDados + "\""); });
            mApp.DropDownItems.Add(new ToolStripSeparator());
            mApp.DropDownItems.Add("Desinstalar", null, (s, e) => Desinstalar());
            mApp.DropDownItems.Add("Sair", null, (s, e) => Close());
            menu.Items.Add(mApp);
            var status = new StatusStrip();
            status.Items.AddRange(new ToolStripItem[] { stMsg, stCpu, stRam });

            Controls.Add(abas); Controls.Add(menu); Controls.Add(status); MainMenuStrip = menu;
            abas.BringToFront();

            MontarDiagnostico();
            MontarOtimizacoes();
            MontarModoJogo();
            MontarInicializacao();
            MontarMemoria();
            MontarSeguranca();
            MontarLimpeza();
            MontarPartida();
            if (abaInicial >= 0 && abaInicial < abas.TabCount) abas.SelectedIndex = abaInicial;

            Native.CpuPercent();
            relogio.Tick += (s, e) => Tique();
            Shown += (s, e) =>
            {
                Tique(); relogio.Start(); RodarDiagnostico(); AtualizarOtimizacoes(); AtualizarInicializacao();
                PerguntarInstalacao();
                VerificarAtualizacao(false);
            };
            FormClosing += AoFechar;
        }

        // =================================================================
        // ABA 1: DIAGNÓSTICO
        // =================================================================
        ListView lvDiag; Label lblNota; List<ItemDiag> ultimoDiag; List<Achado> ultimosAchados;

        void MontarDiagnostico()
        {
            var p = NovaAba("Diagnóstico");
            lvDiag = NovaLista("Status", 90, "Item", 230, "Valor", 330, "Recomendação", 420);
            var barra = Barra(DockStyle.Top);
            barra.Controls.Add(Botao("Executar diagnóstico", (s, e) => RodarDiagnostico()));
            barra.Controls.Add(Botao("Exportar relatório (HTML)", (s, e) => Exportar()));
            lblNota = Texto("", true); barra.Controls.Add(lblNota);
            var dica = Barra(DockStyle.Bottom);
            dica.Controls.Add(Texto("Clique duas vezes num item para ver a recomendação completa. Itens de hardware (XMP, pentes, temperatura) só se resolvem na BIOS ou fisicamente: o app mostra o que fazer."));
            p.Controls.Add(lvDiag); p.Controls.Add(barra); p.Controls.Add(dica); lvDiag.BringToFront();
            lvDiag.DoubleClick += (s, e) => { if (lvDiag.SelectedItems.Count > 0) { var d = (ItemDiag)lvDiag.SelectedItems[0].Tag; Aviso(d.Item + "\n\n" + d.Valor + "\n\n" + (d.Recomendacao == "" ? "Nada a fazer." : d.Recomendacao)); } };
        }

        void RodarDiagnostico()
        {
            EmSegundoPlano("Rodando diagnóstico...", Diagnostico.Executar, l =>
            {
                ultimoDiag = l;
                lvDiag.BeginUpdate(); lvDiag.Items.Clear();
                foreach (var d in l.OrderBy(x => x.Status == "Problema" ? 0 : x.Status == "Atenção" ? 1 : x.Status == "OK" ? 3 : 2))
                {
                    var it = new ListViewItem(new[] { d.Status, d.Item, d.Valor, d.Recomendacao }) { Tag = d, BackColor = Cor(d.Status) };
                    lvDiag.Items.Add(it);
                }
                lvDiag.EndUpdate();
                int ok = l.Count(x => x.Status == "OK"), aval = l.Count(x => x.Status != "Info");
                int prob = l.Count(x => x.Status == "Problema"), at = l.Count(x => x.Status == "Atenção");
                lblNota.Text = "Nota: " + (aval == 0 ? 0 : (int)Math.Round(10.0 * ok / aval)) + "/10   (" + prob + " problema(s), " + at + " ponto(s) de atenção)";
            });
        }

        void Exportar()
        {
            EmSegundoPlano("Gerando relatório completo (diagnóstico + segurança)...", () =>
            {
                var d = ultimoDiag ?? Diagnostico.Executar();
                var a = Seguranca.Verificar();
                return new object[] { d, a };
            }, r =>
            {
                ultimoDiag = (List<ItemDiag>)r[0]; ultimosAchados = (List<Achado>)r[1];
                string arq = Relatorio.Gerar(ultimoDiag, ultimosAchados);
                Process.Start(arq);
                Aviso("Relatório salvo em:\n" + arq);
            });
        }

        // =================================================================
        // ABA 2: OTIMIZAÇÕES
        // =================================================================
        FlowLayoutPanel painelOtim;

        void MontarOtimizacoes()
        {
            var p = NovaAba("Otimizações");
            var barra = Barra(DockStyle.Top);
            barra.Controls.Add(Botao("Aplicar todas", (s, e) => AplicarTodas()));
            barra.Controls.Add(Botao("Restaurar tudo", (s, e) => RestaurarTudo()));
            barra.Controls.Add(Texto("Cada mudança guarda a configuração original e pode ser desfeita. Antes da primeira, o app cria um ponto de restauração do Windows."));
            painelOtim = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true, Padding = new Padding(8) };
            var aviso = Barra(DockStyle.Bottom);
            aviso.Controls.Add(Texto("Não incluí de propósito: desligar serviços do Windows, desligar o arquivo de paginação, \"pacotes de ajustes\" no registro e prioridade Tempo Real. Dão ganho nulo ou causam instabilidade."));
            p.Controls.Add(painelOtim); p.Controls.Add(barra); p.Controls.Add(aviso); painelOtim.BringToFront();
        }

        void AtualizarOtimizacoes()
        {
            EmSegundoPlano("Lendo configurações...", () => Otimizacoes.Todas().Select(o => new object[] { o, o.Ativa(), Otimizacoes.TemBackup(o.Id) }).ToList(), lista =>
            {
                painelOtim.SuspendLayout(); painelOtim.Controls.Clear();
                foreach (var x in lista)
                {
                    var o = (Otim)x[0]; bool ativa = (bool)x[1], temBackup = (bool)x[2];
                    var caixa = new GroupBox { Text = o.Nome, Width = Math.Max(600, painelOtim.ClientSize.Width - 40), Height = 120, Padding = new Padding(8) };
                    var desc = new Label { Text = o.Descricao, Location = new Point(12, 24), Size = new Size(caixa.Width - 200, 60) };
                    var est = new Label { Text = ativa ? "✔ Aplicado" : "Não aplicado", Location = new Point(12, 88), AutoSize = true, ForeColor = ativa ? Color.DarkGreen : Color.DarkOrange, Font = new Font(Font, FontStyle.Bold) };
                    var b = new Button { Text = ativa ? (temBackup ? "Desfazer" : "Já estava assim") : "Aplicar", Enabled = !ativa || temBackup, Location = new Point(caixa.Width - 170, 40), Size = new Size(150, 34) };
                    var alvo = o;
                    b.Click += (s, e) =>
                    {
                        if (ativa) EmSegundoPlano("Desfazendo...", alvo.Reverter, r => { if (r != null) Aviso(r); AtualizarOtimizacoes(); });
                        else ComPontoRestauracao(() => EmSegundoPlano("Aplicando...", alvo.Aplicar, r =>
                        {
                            if (r != null) Aviso(r); else if (alvo.Reiniciar) Aviso("Aplicado. Reinicie o computador para valer.");
                            AtualizarOtimizacoes();
                        }));
                    };
                    caixa.Controls.Add(desc); caixa.Controls.Add(est); caixa.Controls.Add(b);
                    painelOtim.Controls.Add(caixa);
                }
                painelOtim.ResumeLayout();
            });
        }

        void AplicarTodas()
        {
            if (!Confirma("Aplicar todas as otimizações desta aba? Cada uma pode ser desfeita depois.")) return;
            ComPontoRestauracao(() => EmSegundoPlano("Aplicando otimizações...", () =>
            {
                var erros = new List<string>(); bool reiniciar = false;
                foreach (var o in Otimizacoes.Todas())
                {
                    if (o.Ativa()) continue;
                    string r = o.Aplicar(); if (r != null) erros.Add(o.Nome + ": " + r); else if (o.Reiniciar) reiniciar = true;
                }
                return (erros.Count == 0 ? "Tudo aplicado." : "Aplicado, com avisos:\n" + string.Join("\n", erros)) + (reiniciar ? "\n\nReinicie o computador para valer tudo." : "");
            }, r => { Aviso(r); AtualizarOtimizacoes(); }));
        }

        void RestaurarTudo()
        {
            if (!Confirma("Desfazer TODAS as mudanças feitas por este app (otimizações, programas de inicialização desativados e Modo Jogo)?")) return;
            EmSegundoPlano("Restaurando...", () =>
            {
                int n = 0;
                foreach (var o in Otimizacoes.Todas()) if (Otimizacoes.TemBackup(o.Id)) { o.Reverter(); n++; }
                int ini = Inicializacao.RestaurarTudo();
                n += PlacaVideo.RestaurarTudo();
                if (ModoJogo.Ativo) ModoJogo.Desativar();
                App.Log("Restaurar tudo: " + n + " otimizações, " + ini + " itens de inicialização");
                return n + " otimização(ões) e " + ini + " item(ns) de inicialização restaurados.";
            }, r => { Aviso(r); AtualizarOtimizacoes(); AtualizarInicializacao(); AtualizarBotaoModo(); });
        }

        // =================================================================
        // ABA 3: MODO JOGO
        // =================================================================
        ComboBox cbJogo; CheckedListBox clFechar; CheckBox chkEnergia, chkRamJogo; Button btnModo; Label lblModo;
        readonly System.Windows.Forms.Timer timerJogo = new System.Windows.Forms.Timer { Interval = 5000 };
        static readonly string[] Candidatos = { "Spotify", "Discord", "OneDrive", "Teams", "ms-teams", "msedge", "chrome", "opera", "firefox", "brave", "EpicGamesLauncher", "Dropbox", "GoogleDriveFS", "WhatsApp", "Telegram", "Skype", "AnyDesk", "Zoom" };

        void MontarModoJogo()
        {
            var p = NovaAba("Modo Jogo");
            var tl = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, Padding = new Padding(8) };
            tl.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50)); tl.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));

            var esq = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true };
            esq.Controls.Add(Texto("Um clique para deixar o PC focado no jogo. Ao desativar, tudo volta como estava.", true));
            esq.Controls.Add(Texto("Jogo (nome do processo, ex.: sixmoon, GTA5, VALORANT-Win64-Shipping):"));
            cbJogo = new ComboBox { Width = 360, DropDownStyle = ComboBoxStyle.DropDown, Text = App.Config.Get("mj.jogo", "") };
            esq.Controls.Add(cbJogo);
            esq.Controls.Add(Botao("Atualizar lista de programas abertos", (s, e) => PreencherModoJogo()));
            chkEnergia = new CheckBox { Text = "Plano de energia no máximo enquanto o modo estiver ligado", AutoSize = true, Checked = App.Config.Get("mj.energia", "1") == "1" };
            chkRamJogo = new CheckBox { Text = "Liberar RAM automaticamente (pode causar travadinhas com pouca RAM)", AutoSize = true, Checked = App.Config.Get("mj.ram", "0") == "1" };
            esq.Controls.Add(chkEnergia); esq.Controls.Add(chkRamJogo);
            btnModo = new Button { Width = 360, Height = 56, Font = new Font(Font.FontFamily, 13, FontStyle.Bold), Margin = new Padding(3, 14, 3, 3) };
            btnModo.Click += (s, e) => AlternarModo();
            esq.Controls.Add(btnModo);
            lblModo = Texto(""); esq.Controls.Add(lblModo);
            MontarPlacaVideo(esq);

            var dir = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false };
            dir.Controls.Add(Texto("Fechar ao ativar (marque o que não precisa ficar aberto durante o jogo):", true));
            clFechar = new CheckedListBox { Width = 420, Height = 360, CheckOnClick = true };
            dir.Controls.Add(clFechar);
            dir.Controls.Add(Texto("Programas fechados podem ser reabertos ao desativar. Dados não salvos neles são perdidos. Não marque o programa de periféricos (Razer, Logitech, ASUS) se usa macros ou RGB no jogo."));

            tl.Controls.Add(esq, 0, 0); tl.Controls.Add(dir, 1, 0);
            p.Controls.Add(tl);

            foreach (var c in new[] { chkEnergia, chkRamJogo }) c.CheckedChanged += (s, e) => SalvarModoJogo();
            cbJogo.TextChanged += (s, e) => SalvarModoJogo();
            clFechar.ItemCheck += (s, e) => BeginInvoke((Action)SalvarModoJogo);
            PreencherModoJogo();
            AtualizarBotaoModo();
            if (ModoJogo.Ativo) timerJogo.Start();
        }

        // ---------------- Placa de vídeo do jogo ----------------
        Label lblGpu; Button btnForcarGpu;
        readonly System.Windows.Forms.Timer timerGpu = new System.Windows.Forms.Timer { Interval = 30000 };
        List<Placa> placas; List<JogoGpu> jogosGpu = new List<JogoGpu>();
        readonly HashSet<string> jaSugerido = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        bool verificandoGpu, sugerindoGpu;

        void MontarPlacaVideo(FlowLayoutPanel painel)
        {
            placas = PlacaVideo.Placas();
            painel.Controls.Add(Texto("Placa de vídeo do jogo", true));
            lblGpu = Texto(""); lblGpu.MaximumSize = new Size(420, 0); painel.Controls.Add(lblGpu);
            if (!PlacaVideo.TemDuasPlacas(placas)) { lblGpu.Text = "Este PC não tem placa integrada e dedicada ativas ao mesmo tempo: não há o que escolher."; return; }
            btnForcarGpu = Botao("Usar a placa dedicada nos jogos sugeridos", (s, e) => ForcarGpu(jogosGpu.Where(j => j.Sugerir).ToList()));
            btnForcarGpu.Enabled = false;
            painel.Controls.Add(btnForcarGpu);
            painel.Controls.Add(Botao("Verificar agora (com o jogo aberto)", (s, e) => VerificarGpu()));
            painel.Controls.Add(Botao("Adicionar outro jogo (.exe)...", (s, e) =>
            {
                using (var d = new OpenFileDialog { Filter = "Programas (*.exe)|*.exe", Title = "Escolha o executável do jogo" })
                    if (d.ShowDialog(this) == DialogResult.OK) { PlacaVideo.Lembrar(d.FileName); VerificarGpu(); }
            }));
            timerGpu.Tick += (s, e) => VerificarGpu();
            Shown += (s, e) => { VerificarGpu(); timerGpu.Start(); };
            FormClosed += (s, e) => timerGpu.Stop();
        }

        void VerificarGpu()
        {
            if (verificandoGpu || btnForcarGpu == null) return;
            verificandoGpu = true;
            if (lblGpu.Text == "") lblGpu.Text = "Verificando...";
            ThreadPool.QueueUserWorkItem(_ =>
            {
                List<JogoGpu> l = new List<JogoGpu>();
                try { l = PlacaVideo.Jogos(placas); } catch (Exception ex) { App.Log("Placa de vídeo: " + ex.Message); }
                try { BeginInvoke((Action)(() => MostrarGpu(l))); } catch (InvalidOperationException) { }
            });
        }

        void MostrarGpu(List<JogoGpu> l)
        {
            verificandoGpu = false;
            jogosGpu = l;
            string dedicada = placas.First(x => x.Dedicada).Nome;
            lblGpu.Text = l.Count == 0 ? "Nenhum jogo encontrado. Abra o jogo e clique em Verificar, ou adicione o .exe dele."
                : string.Join("\n", l.Select(j => PlacaVideo.Descrever(j, dedicada)));
            btnForcarGpu.Enabled = l.Any(j => j.Sugerir);

            // Pergunta só quando um jogo é visto na integrada, e só com o Otimizador na frente (não tira o foco do jogo).
            var novos = l.Where(j => j.NaIntegrada && j.Sugerir && !jaSugerido.Contains(j.Caminho)).ToList();
            if (novos.Count == 0 || sugerindoGpu || Form.ActiveForm != this) return;
            sugerindoGpu = true;
            foreach (var j in novos) jaSugerido.Add(j.Caminho);
            if (Confirma(string.Join(", ", novos.Select(j => j.Nome)) + " está rodando na placa integrada.\n\nForçar o uso da " + dedicada + "?")) ForcarGpu(novos);
            sugerindoGpu = false;
        }

        void ForcarGpu(List<JogoGpu> jogos)
        {
            if (jogos.Count == 0) return;
            var erros = jogos.Select(j => PlacaVideo.Forcar(j.Caminho)).Where(r => r != null).ToList();
            Aviso(erros.Count > 0 ? "Não foi possível configurar:\n" + string.Join("\n", erros)
                : "Pronto: " + string.Join(", ", jogos.Select(j => j.Nome)) + " configurado(s) para a placa dedicada.\n\nFeche e abra o jogo para valer. Para desfazer: menu Otimizador > Restaurar tudo.");
            VerificarGpu();
        }

        void PreencherModoJogo()
        {
            string win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            // Jogo e anticheat: nunca abrir handle neles (nem para ler o caminho), então ficam na lista sem checar.
            Func<Process, bool> doWindows = x => { if (Regras.IntocaveisJogo.Contains(x.ProcessName, StringComparer.OrdinalIgnoreCase)) return false; try { return x.MainModule.FileName.StartsWith(win, StringComparison.OrdinalIgnoreCase); } catch { return false; } };
            var comJanela = Process.GetProcesses().Where(x => { try { return x.MainWindowHandle != IntPtr.Zero && x.Id != Process.GetCurrentProcess().Id && !doWindows(x); } catch { return false; } })
                .Select(x => x.ProcessName).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(x => x).ToList();
            string atual = cbJogo.Text; cbJogo.Items.Clear(); cbJogo.Items.AddRange(comJanela.ToArray()); cbJogo.Text = atual;
            var marcados = App.Config.Get("mj.fechar", "").Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries).ToList();
            var rodando = new HashSet<string>(Process.GetProcesses().Select(x => x.ProcessName), StringComparer.OrdinalIgnoreCase);
            var nomes = comJanela.Concat(Candidatos.Where(rodando.Contains)).Concat(marcados)
                .Where(n => !Regras.Protegidos.Contains(n, StringComparer.OrdinalIgnoreCase) && !Regras.IntocaveisJogo.Contains(n, StringComparer.OrdinalIgnoreCase) && !n.Equals("explorer", StringComparison.OrdinalIgnoreCase) && !n.Equals(cbJogo.Text, StringComparison.OrdinalIgnoreCase))
                .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(n => n).ToList();
            clFechar.Items.Clear();
            foreach (var n in nomes) clFechar.Items.Add(n, marcados.Contains(n, StringComparer.OrdinalIgnoreCase));
        }

        void SalvarModoJogo()
        {
            App.Config.Set("mj.jogo", cbJogo.Text.Trim().Replace(".exe", ""));
            App.Config.Set("mj.energia", chkEnergia.Checked ? "1" : "0");
            App.Config.Set("mj.ram", chkRamJogo.Checked ? "1" : "0");
            App.Config.Set("mj.fechar", string.Join(",", clFechar.CheckedItems.Cast<string>()));
        }

        void AtualizarBotaoModo()
        {
            bool a = ModoJogo.Ativo;
            btnModo.Text = a ? "DESATIVAR MODO JOGO" : "ATIVAR MODO JOGO";
            btnModo.BackColor = a ? Color.FromArgb(200, 60, 60) : Color.FromArgb(40, 140, 70);
            btnModo.ForeColor = Color.White;
            lblModo.Text = a ? "Modo Jogo LIGADO." : "Modo Jogo desligado.";
        }

        void AlternarModo()
        {
            SalvarModoJogo();
            if (!ModoJogo.Ativo)
            {
                var fechar = clFechar.CheckedItems.Cast<string>().ToList();
                if (fechar.Count > 0 && !Confirma("Vou fechar: " + string.Join(", ", fechar) + ".\n\nDados não salvos nesses programas serão perdidos. Continuar?")) return;
                bool energia = chkEnergia.Checked;
                EmSegundoPlano("Ativando Modo Jogo...", () => ModoJogo.Ativar(energia, fechar), r =>
                {
                    App.Config.Set("mj.ramAntes", chkAuto.Checked ? "1" : "0");
                    if (chkRamJogo.Checked) chkAuto.Checked = true;
                    timerJogo.Start();
                    AtualizarBotaoModo(); lblModo.Text = "Modo Jogo LIGADO. " + r;
                });
            }
            else DesativarModo(true);
        }

        void DesativarModo(bool perguntarReabrir)
        {
            timerJogo.Stop();
            var reabrir = ModoJogo.Desativar();
            chkAuto.Checked = App.Config.Get("mj.ramAntes", "0") == "1";
            AtualizarBotaoModo();
            if (perguntarReabrir && reabrir.Count > 0 && Confirma("Reabrir os programas fechados?\n\n" + string.Join("\n", reabrir.Select(Path.GetFileName))))
                foreach (var c in reabrir) try { Process.Start(c); } catch { }
        }

        // =================================================================
        // ABA 4: INICIALIZAÇÃO
        // =================================================================
        ListView lvIni;

        void MontarInicializacao()
        {
            var p = NovaAba("Inicialização");
            lvIni = NovaLista("Estado", 90, "Nome", 220, "Origem", 190, "Comando", 430, "Alerta", 250);
            lvIni.MultiSelect = true;
            var barra = Barra(DockStyle.Top);
            barra.Controls.Add(Botao("Desativar selecionados", (s, e) => DefinirInicio(false)));
            barra.Controls.Add(Botao("Reativar selecionados", (s, e) => DefinirInicio(true)));
            barra.Controls.Add(Botao("Atualizar", (s, e) => AtualizarInicializacao()));
            barra.Controls.Add(Texto("Desativar aqui é igual ao Gerenciador de Tarefas: o programa continua instalado, só não abre sozinho."));
            p.Controls.Add(lvIni); p.Controls.Add(barra); lvIni.BringToFront();
        }

        void AtualizarInicializacao()
        {
            EmSegundoPlano("Lendo programas de inicialização...", Inicializacao.Listar, l =>
            {
                lvIni.BeginUpdate(); lvIni.Items.Clear();
                foreach (var i in l.OrderBy(x => x.Nivel == "" ? 1 : 0).ThenBy(x => x.Nome))
                {
                    var it = new ListViewItem(new[] { i.Habilitado ? "Ativo" : "Desativado", i.Nome, i.Origem, i.Comando, i.Motivo }) { Tag = i };
                    if (i.Nivel != "") it.BackColor = Cor(i.Nivel); else if (!i.Habilitado) it.ForeColor = Color.Gray;
                    lvIni.Items.Add(it);
                }
                lvIni.EndUpdate();
            });
        }

        void DefinirInicio(bool habilitar)
        {
            var sel = lvIni.SelectedItems.Cast<ListViewItem>().Select(x => (ItemInicio)x.Tag).ToList();
            if (sel.Count == 0) { Aviso("Selecione um ou mais itens na lista."); return; }
            Action fazer = () =>
            {
                var erros = new List<string>();
                foreach (var i in sel) { string r = Inicializacao.Definir(i, habilitar); if (r != null) erros.Add(i.Nome + ": " + r); }
                if (erros.Count > 0) Aviso(string.Join("\n", erros));
                AtualizarInicializacao();
            };
            if (habilitar) fazer(); else ComPontoRestauracao(fazer);
        }

        // =================================================================
        // ABA 5: MEMÓRIA E PROCESSOS
        // =================================================================
        ListView lvProc; CheckBox chkAuto; NumericUpDown nudLimite; Label lblAuto;
        DateTime ultimaLiberacao = DateTime.MinValue;

        void MontarMemoria()
        {
            var p = NovaAba("Memória e Processos");
            lvProc = NovaLista("Programa", 320, "Processos", 90, "Memória RAM", 130);
            lvProc.Columns[1].TextAlign = HorizontalAlignment.Right; lvProc.Columns[2].TextAlign = HorizontalAlignment.Right;
            var barra = Barra(DockStyle.Top);
            barra.Controls.Add(Botao("Finalizar tarefa", (s, e) => Finalizar()));
            barra.Controls.Add(Botao("Liberar memória agora", (s, e) => Liberar(true)));
            chkAuto = new CheckBox { Text = "Liberar automaticamente ao passar de", AutoSize = true, Margin = new Padding(12, 9, 0, 0), Checked = App.Config.Get("auto.ligado", "0") == "1" };
            nudLimite = new NumericUpDown { Minimum = 50, Maximum = 95, Value = int.Parse(App.Config.Get("auto.limite", "80")), Width = 50, Margin = new Padding(2, 6, 0, 0) };
            barra.Controls.Add(chkAuto); barra.Controls.Add(nudLimite); barra.Controls.Add(Texto("% de RAM"));
            lblAuto = Texto("");
            var rod = Barra(DockStyle.Bottom);
            rod.Controls.Add(lblAuto);
            rod.Controls.Add(Texto("Liberar memória dá ganho temporário: o Windows usa RAM livre como cache e os programas pegam de volta quando usados. O programa em primeiro plano (o jogo) nunca é mexido. Não age pela CPU: liberar memória não reduz processamento."));
            p.Controls.Add(lvProc); p.Controls.Add(barra); p.Controls.Add(rod); lvProc.BringToFront();
            chkAuto.CheckedChanged += (s, e) => { App.Config.Set("auto.ligado", chkAuto.Checked ? "1" : "0"); lblAuto.Text = chkAuto.Checked ? "Automático ligado." : "Automático desligado."; };
            nudLimite.ValueChanged += (s, e) => App.Config.Set("auto.limite", nudLimite.Value.ToString());
        }

        void Tique()
        {
            double cpu = Native.CpuPercent();
            ulong total, livre; Native.Memoria(out total, out livre);
            double usoPct = 100.0 * (total - livre) / total;
            stCpu.Text = "CPU: " + cpu.ToString("N0") + "%";
            stRam.Text = "RAM: " + Util.Fmt(total - livre) + " de " + Util.Fmt(total) + " (" + usoPct.ToString("N0") + "%)" + (ModoJogo.Ativo ? "   |   MODO JOGO LIGADO" : "");
            TiquePartida(cpu, usoPct);
            if (abas.SelectedTab != null && abas.SelectedTab.Text == "Memória e Processos") AtualizarProcessos();
            if (chkAuto.Checked && usoPct >= (double)nudLimite.Value && (DateTime.Now - ultimaLiberacao).TotalSeconds >= 60) Liberar(false);
        }

        void AtualizarProcessos()
        {
            string sel = lvProc.SelectedItems.Count > 0 ? (string)lvProc.SelectedItems[0].Tag : null;
            int topo = lvProc.TopItem != null ? lvProc.TopItem.Index : 0;
            var priv = Native.PrivateWS();
            var grupos = Process.GetProcesses().GroupBy(x => x.ProcessName)
                .Select(g => new { Nome = g.Key, Qtd = g.Count(), Bytes = g.Sum(x => { long v; return priv.TryGetValue(x.Id, out v) ? v : 0L; }) })
                .OrderByDescending(g => g.Bytes).ToList();
            lvProc.BeginUpdate(); lvProc.Items.Clear();
            foreach (var g in grupos)
            {
                var it = new ListViewItem(new[] { g.Nome, g.Qtd.ToString(), Util.Fmt(g.Bytes) }) { Tag = g.Nome };
                lvProc.Items.Add(it); if (g.Nome == sel) it.Selected = true;
            }
            if (topo < lvProc.Items.Count) lvProc.TopItem = lvProc.Items[topo];
            lvProc.EndUpdate();
        }

        void Liberar(bool manual)
        {
            ultimaLiberacao = DateTime.Now;
            int fg = Native.ForegroundPid(); string fgNome = null;
            try { fgNome = Process.GetProcessById(fg).ProcessName; } catch { }
            if (fgNome != null && (fgNome == "explorer" || fg == Process.GetCurrentProcess().Id)) fgNome = null;
            ulong total, antes, depois; Native.Memoria(out total, out antes);
            int n = 0, eu = Process.GetCurrentProcess().Id;
            string jogoEscolhido = App.Config.Get("mj.jogo", "");
            foreach (var p in Process.GetProcesses())
            {
                if (p.Id <= 4 || p.Id == eu) continue;
                if (fgNome != null && p.ProcessName == fgNome) continue;
                if (Regras.Protegidos.Contains(p.ProcessName)) continue;
                if (Regras.IntocaveisJogo.Contains(p.ProcessName, StringComparer.OrdinalIgnoreCase) || p.ProcessName.Equals(jogoEscolhido, StringComparison.OrdinalIgnoreCase)) continue;   // jogo/anticheat: não abrir handle
                if (Native.Trim(p.Id)) n++;
            }
            Thread.Sleep(400);
            Native.Memoria(out total, out depois);
            double ganho = depois > antes ? depois - antes : 0;
            lblAuto.Text = DateTime.Now.ToString("HH:mm:ss") + (manual ? " (manual)" : " (automático)") + ": liberou " + Util.Fmt(ganho) + " de " + n + " processos" + (fgNome != null ? " — poupou " + fgNome : "");
            App.Log("Liberar memória: " + Util.Fmt(ganho));
        }

        void Finalizar()
        {
            if (lvProc.SelectedItems.Count == 0) { Aviso("Selecione um programa na lista."); return; }
            string nome = (string)lvProc.SelectedItems[0].Tag;
            if (Regras.Protegidos.Contains(nome, StringComparer.OrdinalIgnoreCase)) { Aviso("'" + nome + "' é essencial para o Windows e não pode ser finalizado."); return; }
            if (Regras.IntocaveisJogo.Contains(nome, StringComparer.OrdinalIgnoreCase) || nome.Equals(App.Config.Get("mj.jogo", ""), StringComparison.OrdinalIgnoreCase)) { Aviso("'" + nome + "' é o jogo ou o anticheat. O Otimizador não mexe neles."); return; }
            var procs = Process.GetProcessesByName(nome).Where(x => x.Id != Process.GetCurrentProcess().Id).ToList();
            if (!Confirma("Finalizar '" + nome + "' (" + procs.Count + " processo(s))?\n\nDados não salvos nesse programa serão perdidos.")) return;
            int falhas = 0;
            foreach (var p in procs) try { p.Kill(); } catch { falhas++; }
            if (falhas > 0) Aviso("Não foi possível finalizar " + falhas + " processo(s)." + (App.Admin ? "" : " Abra o Otimizador como administrador."));
            App.Log("Finalizado: " + nome);
            AtualizarProcessos();
        }

        // =================================================================
        // ABA 6: SEGURANÇA
        // =================================================================
        Label lblUltima; TabPage abaSeguranca; ListView lvAchados, lvTarefas, lvExcl, lvAmeacas; TextBox txtCaminho; Label lblScan;

        void MontarSeguranca()
        {
            var p = NovaAba("Segurança"); abaSeguranca = p;
            var sub = new TabControl { Dock = DockStyle.Fill };
            p.Controls.Add(sub);

            // Verificação
            var t1 = new TabPage("Verificação") { UseVisualStyleBackColor = true }; sub.TabPages.Add(t1);
            lvAchados = NovaLista("Nível", 70, "Categoria", 120, "Item", 330, "Detalhe", 620);
            var b1 = Barra(DockStyle.Top);
            b1.Controls.Add(Botao("Verificar agora (mineração, vírus, persistência)", (s, e) => VerificarSeguranca()));
            b1.Controls.Add(Botao("Exportar relatório (HTML)", (s, e) => Exportar()));
            lblUltima = Texto("", true); b1.Controls.Add(lblUltima); MostrarUltimaVerificacao();
            b1.Controls.Add(Texto("Antes de procurar, atualiza o banco do Defender e as regras. Não remove nada. Clique duas vezes num item para ver o detalhe completo."));
            t1.Controls.Add(lvAchados); t1.Controls.Add(b1); lvAchados.BringToFront();
            lvAchados.DoubleClick += (s, e) => { if (lvAchados.SelectedItems.Count > 0) { var a = (Achado)lvAchados.SelectedItems[0].Tag; MostrarTexto(a.Titulo, a.Nivel + " | " + a.Cat + "\r\n\r\n" + a.Titulo + "\r\n\r\n" + a.Detalhe); } };

            // Tarefas agendadas
            var t2 = new TabPage("Tarefas agendadas") { UseVisualStyleBackColor = true }; sub.TabPages.Add(t2);
            lvTarefas = NovaLista("Alerta", 70, "Nome", 260, "Pasta", 140, "Estado", 90, "Ação (programa e argumentos)", 600);
            var b2 = Barra(DockStyle.Top);
            b2.Controls.Add(Botao("Atualizar", (s, e) => AtualizarTarefas()));
            b2.Controls.Add(Botao("Ver detalhes", (s, e) => { var t = TarefaSel(); if (t != null) EmSegundoPlano("Lendo tarefa...", () => Tarefas.Detalhes(t), txt => MostrarTexto("Tarefa: " + t.Nome, txt)); }));
            b2.Controls.Add(Botao("Desativar (guarda cópia)", (s, e) => AcaoTarefa("desativar")));
            b2.Controls.Add(Botao("Apagar arquivos da tarefa", (s, e) => AcaoTarefa("apagar")));
            b2.Controls.Add(Botao("Remover a tarefa", (s, e) => AcaoTarefa("remover")));
            t2.Controls.Add(lvTarefas); t2.Controls.Add(b2); lvTarefas.BringToFront();

            // Exclusões
            var t3 = new TabPage("Exclusões do Defender") { UseVisualStyleBackColor = true }; sub.TabPages.Add(t3);
            lvExcl = NovaLista("Tipo", 130, "Valor", 800);
            var b3 = Barra(DockStyle.Top);
            b3.Controls.Add(Botao("Atualizar", (s, e) => AtualizarExclusoes()));
            b3.Controls.Add(Botao("Remover exclusão selecionada", (s, e) => RemoverExclusao()));
            b3.Controls.Add(Texto("Locais excluídos não são verificados pelo antivírus."));
            t3.Controls.Add(lvExcl); t3.Controls.Add(b3); lvExcl.BringToFront();

            // Ameaças e verificação
            var t4 = new TabPage("Ameaças e verificação") { UseVisualStyleBackColor = true }; sub.TabPages.Add(t4);
            lvAmeacas = NovaLista("Ameaça", 260, "Quando", 120, "Situação", 170, "Arquivos / processos", 600);
            var b4 = Barra(DockStyle.Top);
            txtCaminho = new TextBox { Width = 420, Margin = new Padding(3, 8, 3, 3) };
            b4.Controls.Add(txtCaminho);
            b4.Controls.Add(Botao("Arquivo...", (s, e) => { using (var d = new OpenFileDialog { Title = "Escolha o arquivo" }) if (d.ShowDialog(this) == DialogResult.OK) txtCaminho.Text = d.FileName; }));
            b4.Controls.Add(Botao("Pasta...", (s, e) => { using (var d = new FolderBrowserDialog()) if (d.ShowDialog(this) == DialogResult.OK) txtCaminho.Text = d.SelectedPath; }));
            b4.Controls.Add(Botao("Verificar com o Defender", (s, e) => VerificarCaminho()));
            var b4b = Barra(DockStyle.Top);
            b4b.Controls.Add(Botao("Atualizar lista", (s, e) => AtualizarAmeacas()));
            b4b.Controls.Add(Botao("Remover ameaças ativas", (s, e) => RemoverAmeacas()));
            b4b.Controls.Add(Botao("Abrir histórico do Windows Security", (s, e) => { try { Process.Start("windowsdefender://threathistory"); } catch { Process.Start("windowsdefender:"); } }));
            lblScan = Texto("Itens em quarentena são apagados de vez no histórico do Windows Security."); b4b.Controls.Add(lblScan);
            t4.Controls.Add(lvAmeacas); t4.Controls.Add(b4b); t4.Controls.Add(b4); lvAmeacas.BringToFront();

            sub.SelectedIndexChanged += (s, e) =>
            {
                if (sub.SelectedTab == t2 && lvTarefas.Items.Count == 0) AtualizarTarefas();
                if (sub.SelectedTab == t3) AtualizarExclusoes();
                if (sub.SelectedTab == t4) AtualizarAmeacas();
            };
        }

        void VerificarSeguranca()
        {
            EmSegundoPlano("Atualizando o banco de ameaças e verificando (pode levar alguns minutos)...", Seguranca.Verificar, l =>
            {
                ultimosAchados = l;
                lvAchados.BeginUpdate(); lvAchados.Items.Clear();
                foreach (var a in l) lvAchados.Items.Add(new ListViewItem(new[] { a.Nivel, a.Cat, a.Titulo, a.Detalhe }) { Tag = a, BackColor = Cor(a.Nivel) });
                MostrarUltimaVerificacao();
                if (l.All(x => x.Cat == "Atualização")) lvAchados.Items.Add(new ListViewItem(new[] { "OK", "", "Nenhum sinal de mineração ou malware encontrado por estes testes.", "Não é garantia de que está limpo." }) { BackColor = Cor("OK") });
                lvAchados.EndUpdate();
            });
        }

        // Avisa (também no nome da aba) quando a última verificação tem mais de 30 dias.
        void MostrarUltimaVerificacao()
        {
            DateTime d;
            bool tem = DateTime.TryParseExact(App.Config.Get("seg.ultima", ""), "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out d);
            int dias = tem ? (DateTime.Today - d).Days : 0;
            lblUltima.Text = !tem ? "Ainda não verificado." : "Última verificação: " + (dias <= 0 ? "hoje" : "há " + dias + " dia(s)");
            lblUltima.ForeColor = dias > 30 ? Color.DarkRed : SystemColors.ControlText;
            abaSeguranca.Text = dias > 30 ? "Segurança (verificar)" : "Segurança";
        }

        void MostrarTexto(string titulo, string texto)
        {
            var f = new Form { Text = titulo, Size = new Size(950, 650), StartPosition = FormStartPosition.CenterParent };
            var tb = new TextBox { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Both, WordWrap = false, Dock = DockStyle.Fill, Font = new Font("Consolas", 9), Text = texto.Replace("\r\n", "\n").Replace("\n", "\r\n") };
            f.Controls.Add(tb); f.ShowDialog(this);
        }

        void AtualizarTarefas()
        {
            EmSegundoPlano("Lendo tarefas agendadas...", Tarefas.Listar, l =>
            {
                lvTarefas.BeginUpdate(); lvTarefas.Items.Clear();
                foreach (var t in l)
                {
                    var it = new ListViewItem(new[] { t.Nivel == "" ? "" : t.Nivel.ToUpper(), t.Nome, t.Pasta, t.Estado, t.Acao }) { Tag = t };
                    if (t.Nivel != "") { it.BackColor = Cor(t.Nivel); it.ToolTipText = t.Motivo; }
                    lvTarefas.Items.Add(it);
                }
                lvTarefas.ShowItemToolTips = true; lvTarefas.EndUpdate();
            });
        }

        Tarefa TarefaSel()
        {
            if (lvTarefas.SelectedItems.Count == 0) { Aviso("Selecione uma tarefa na lista."); return null; }
            return (Tarefa)lvTarefas.SelectedItems[0].Tag;
        }

        void AcaoTarefa(string acao)
        {
            var t = TarefaSel(); if (t == null) return;
            if (acao == "desativar" && !Confirma("Desativar a tarefa '" + t.Nome + "'?\n\nAntes, uma cópia da tarefa e dos arquivos dela é guardada na Área de Trabalho (pasta Evidencias-Otimizador). Dá para reativar depois.")) return;
            if (acao == "remover" && !Confirma("REMOVER a tarefa '" + t.Nome + "' definitivamente?\n\nUma cópia (XML + arquivos) é guardada antes na Área de Trabalho.")) return;
            List<string> arquivos = null;
            if (acao == "apagar")
            {
                arquivos = Tarefas.ArquivosApagaveis(t);
                if (arquivos.Count == 0) { Aviso("Nenhum arquivo apagável. Por segurança, só apago arquivos em ProgramData, AppData, Temp, Público ou Downloads, nunca do Windows ou de Program Files."); return; }
                if (!Confirma("APAGAR DEFINITIVAMENTE estes arquivos?\n\n" + string.Join("\n", arquivos) + "\n\nUma cópia bloqueada é guardada antes em Evidencias-Otimizador.")) return;
            }
            EmSegundoPlano("Guardando cópia e aplicando...", () =>
            {
                string dir = Tarefas.SalvarEvidencia(t);
                if (acao == "desativar") Tarefas.Desativar(t);
                if (acao == "remover") Tarefas.Remover(t);
                if (acao == "apagar") foreach (var a in arquivos) { File.Delete(a); App.Log("Arquivo apagado: " + a); }
                return dir;
            }, dir => { Aviso("Feito. Cópia guardada em:\n" + dir); AtualizarTarefas(); });
        }

        void AtualizarExclusoes()
        {
            EmSegundoPlano("Lendo exclusões do Defender...", Defender.Exclusoes, l =>
            {
                lvExcl.Items.Clear();
                foreach (var e in l) lvExcl.Items.Add(new ListViewItem(new[] { e[0], e[1] }) { Tag = e });
                if (l.Count == 0) lvExcl.Items.Add(new ListViewItem(new[] { "", App.Admin ? "Nenhuma exclusão." : "Sem administrador o Windows não mostra as exclusões." }));
            });
        }

        void RemoverExclusao()
        {
            if (lvExcl.SelectedItems.Count == 0 || lvExcl.SelectedItems[0].Tag == null) { Aviso("Selecione uma exclusão."); return; }
            var e = (string[])lvExcl.SelectedItems[0].Tag;
            if (!Confirma("Remover a exclusão '" + e[1] + "'?\n\nO Defender volta a verificar esse local e pode colocar em quarentena o que for malicioso (inclusive cracks).")) return;
            EmSegundoPlano("Removendo exclusão...", () => Defender.RemoverExclusao(e[0], e[1]), r => { if (r != null) Aviso(r); AtualizarExclusoes(); });
        }

        void AtualizarAmeacas()
        {
            EmSegundoPlano("Lendo ameaças do Defender...", Defender.Ameacas, l =>
            {
                lvAmeacas.BeginUpdate(); lvAmeacas.Items.Clear();
                foreach (var a in l) lvAmeacas.Items.Add(new ListViewItem(new[] { a.Nome, a.Quando, a.Situacao, a.Recursos }) { BackColor = a.Ativa ? Cor("Alto") : SystemColors.Window });
                if (l.Count == 0) lvAmeacas.Items.Add(new ListViewItem(new[] { "Nenhuma ameaça registrada.", "", "", "" }));
                lvAmeacas.EndUpdate();
            });
        }

        void VerificarCaminho()
        {
            string c = txtCaminho.Text.Trim().Trim('"');
            if (c == "" || (!File.Exists(c) && !Directory.Exists(c))) { Aviso("Escolha um arquivo ou pasta que exista."); return; }
            foreach (var e in Defender.Exclusoes().Where(x => x[0] == "Pasta/arquivo"))
            {
                string ex = e[1].TrimEnd('\\');
                if (c.StartsWith(ex, StringComparison.OrdinalIgnoreCase))
                {
                    if (!Confirma("Esse local está nas EXCLUSÕES do Defender ('" + e[1] + "'), então seria ignorado.\n\nRemover a exclusão agora para poder verificar?")) return;
                    string r = Defender.RemoverExclusao(e[0], e[1]);
                    if (r != null) { Aviso(r); return; }
                }
            }
            lblScan.Text = "Verificando " + c + "... (pode levar minutos; o resto do app continua funcionando)";
            EmSegundoPlano("Defender verificando...", () => Defender.Verificar(c), r =>
            {
                lblScan.Text = r == null ? "Verificação concluída: " + c : "Falha: " + r;
                AtualizarAmeacas();
            });
        }

        void RemoverAmeacas()
        {
            if (!Confirma("Mandar o Defender REMOVER todas as ameaças ativas (quarentena/exclusão)?\n\nArquivos detectados por engano também seriam removidos: confira a lista antes.")) return;
            EmSegundoPlano("Removendo ameaças...", Defender.RemoverAmeacasAtivas, r => { Aviso(r ?? "Remoção feita pelo Defender."); AtualizarAmeacas(); });
        }

        // =================================================================
        // ABA 7: LIMPEZA DE APLICATIVOS
        // =================================================================
        FlowLayoutPanel painelLimpeza; Label lblLimpeza, lblDisco;

        void MontarLimpeza()
        {
            var p = NovaAba("Limpeza de apps");
            var barra = Barra(DockStyle.Top);
            barra.Controls.Add(Botao("Procurar novamente", (s, e) => AtualizarLimpeza()));
            lblLimpeza = Texto("", true); barra.Controls.Add(lblLimpeza);
            lblDisco = Texto(""); barra.Controls.Add(lblDisco);
            barra.SetFlowBreak(lblDisco, true);
            barra.Controls.Add(Texto("Libera espaço em disco (não é a memória RAM, que fica na aba Memória e Processos). A exclusão é definitiva. Os programas recriam o cache com o uso, e logo depois de limpar podem ficar um pouco mais lentos."));
            painelLimpeza = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true, Padding = new Padding(8) };
            p.Controls.Add(painelLimpeza); p.Controls.Add(barra); painelLimpeza.BringToFront();
            abas.SelectedIndexChanged += (s, e) => { if (abas.SelectedTab == p) AtualizarLimpeza(); };
            Shown += (s, e) => { if (abas.SelectedTab == p) AtualizarLimpeza(); };
        }

        void AtualizarLimpeza()
        {
            EmSegundoPlano("Procurando aplicativos...", Limpeza.Detectar, lista =>
            {
                painelLimpeza.SuspendLayout(); painelLimpeza.Controls.Clear();
                lblLimpeza.Text = "Dá para liberar até " + Util.Fmt(lista.Where(x => x.ComoLimpar == null).Sum(x => (double)x.Bytes))
                    + (Limpeza.TotalLiberado > 0 ? "   |   Já liberado por aqui: " + Util.Fmt(Limpeza.TotalLiberado) : "");
                MostrarDisco();
                if (lista.Count == 0) painelLimpeza.Controls.Add(Texto("Nada para limpar foi encontrado."));
                foreach (var a in lista)
                {
                    var alvo = a;
                    int largura = Math.Max(600, painelLimpeza.ClientSize.Width - 40);
                    var caixa = new GroupBox { Text = a.Nome + " — " + Util.Fmt(a.Bytes) + (a.ComoLimpar == null ? " para liberar" : " ocupados"), Width = largura, Padding = new Padding(8) };
                    var desc = new Label { Text = "Apaga: " + a.Apaga + "\n\nMantém: " + a.Mantem, Location = new Point(12, 24), AutoSize = true, MaximumSize = new Size(largura - 200, 0) };
                    var b = new Button { Text = a.ComoLimpar != null ? "Como limpar" : a.Bytes > 0 ? "Limpar memória" : "Nada para limpar", Enabled = a.Bytes > 0, Location = new Point(largura - 170, 40), Size = new Size(150, 34) };
                    b.Click += (s, e) => { if (alvo.ComoLimpar != null) Aviso(alvo.ComoLimpar); else LimparApp(alvo); };
                    caixa.Controls.Add(desc); caixa.Controls.Add(b);
                    caixa.Height = TextRenderer.MeasureText(desc.Text, Font, new Size(largura - 200, int.MaxValue), TextFormatFlags.WordBreak).Height + 56;   // mede com a fonte da janela
                    painelLimpeza.Controls.Add(caixa);
                }
                painelLimpeza.ResumeLayout();
            });
        }

        // Aviso quando o disco do Windows está ficando cheio (menos de 10% ou de 15 GB livres).
        void MostrarDisco()
        {
            try
            {
                var d = new DriveInfo(Path.GetPathRoot(Environment.SystemDirectory));
                bool pouco = d.AvailableFreeSpace < 15L * 1073741824 || d.AvailableFreeSpace < d.TotalSize / 10;
                lblDisco.Text = (pouco ? "ATENÇÃO, disco quase cheio: " : "Livre no disco: ") + Util.Fmt(d.AvailableFreeSpace) + " de " + Util.Fmt(d.TotalSize);
                lblDisco.ForeColor = pouco ? Color.DarkRed : SystemColors.ControlText;
            }
            catch { lblDisco.Text = ""; }
        }

        void LimparApp(AppLimpavel a)
        {
            bool aberto = a.Aberto;
            if (aberto && a.ExigeFechado) { Aviso("Feche o " + a.Nome + " (inclusive o ícone perto do relógio) e clique de novo. Assim você não perde abas nem downloads em andamento."); return; }
            string texto = "Apagar definitivamente " + Util.Fmt(a.Bytes) + " de " + a.Nome + "?\n\nApaga: " + a.Apaga + "\n\nMantém: " + a.Mantem
                + (aberto ? "\n\nO " + a.Nome + " está aberto e será fechado (música ou chamada em andamento é interrompida)." : "");
            if (!Confirma(texto)) return;
            int falhas = 0;
            EmSegundoPlano("Limpando " + a.Nome + "...", () =>
            {
                if (a.Aberto) { if (a.ExigeFechado) throw new InvalidOperationException(a.Nome + " foi aberto de novo. Feche e tente outra vez."); Limpeza.Fechar(a); }
                return Limpeza.Limpar(a, out falhas);
            }, liberado =>
            {
                Limpeza.TotalLiberado += liberado;
                Aviso(a.Nome + ": " + Util.Fmt(liberado) + " liberados." + (falhas > 0 ? "\n" + falhas + " arquivo(s) estavam em uso e ficaram." : ""));
                AtualizarLimpeza();
            });
        }

        // =================================================================
        // ATUALIZAÇÃO
        // =================================================================
        void VerificarAtualizacao(bool manual)
        {
            if (!Atualizacao.Configurada)
            {
                if (manual) Aviso("O endereço de atualização ainda não foi configurado nesta versão.");
                return;
            }
            // Em segundo plano e sem travar a tela: sem internet, a verificação automática fica calada.
            ThreadPool.QueueUserWorkItem(_ =>
            {
                InfoAtualizacao info = null; string erro = null;
                try { info = Atualizacao.Consultar(); } catch (Exception ex) { erro = ex.Message; App.Log("Atualização: " + ex.Message); }
                try { BeginInvoke((Action)(() => OferecerAtualizacao(info, erro, manual))); } catch (InvalidOperationException) { }
            });
        }

        void OferecerAtualizacao(InfoAtualizacao info, string erro, bool manual)
        {
            if (erro != null) { if (manual) Aviso("Não foi possível verificar: " + erro); return; }
            if (info.Nova <= new Version(Versao.Atual)) { if (manual) Aviso("Você já está na versão mais recente (" + Versao.Atual + ")."); return; }
            if (!Confirma("Há uma versão nova: " + info.Nova.ToString(3) + " (você tem a " + Versao.Atual + ").\n\nBaixar e atualizar agora? O Otimizador vai reiniciar.")) return;
            EmSegundoPlano("Baixando a atualização...", () => Atualizacao.Instalar(info), r =>
            {
                if (r != null) { Aviso(r); return; }
                Process.Start(Application.ExecutablePath);
                Close();
            });
        }

        // =================================================================
        // INSTALAÇÃO
        // =================================================================
        static void Atalho(string lnk, string alvo)
        {
            dynamic sh = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
            dynamic s = sh.CreateShortcut(lnk);
            s.TargetPath = alvo; s.WorkingDirectory = Path.GetDirectoryName(alvo); s.Description = "Otimizador de PC para jogos"; s.Save();
        }
        static string AtalhoDesktop { get { return Path.Combine(Util.Desktop(), "Otimizador.lnk"); } }
        static string AtalhoMenu { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "Otimizador.lnk"); } }
        static string ExeInstalado { get { return Path.Combine(App.PastaInstalacao, "Otimizador.exe"); } }

        void PerguntarInstalacao()
        {
            if (App.Config.Get("instalar.perguntado", "0") == "1") return;
            if (Application.ExecutablePath.StartsWith(App.PastaInstalacao, StringComparison.OrdinalIgnoreCase)) return;
            App.Config.Set("instalar.perguntado", "1");
            if (MessageBox.Show(this, "Instalar o Otimizador neste PC?\n\nCopia o programa para a pasta do usuário e cria atalhos na Área de Trabalho e no Menu Iniciar. Não instala nada além disso. Dá para desinstalar pelo menu Otimizador.", "Otimizador", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
                Instalar();
        }

        void Instalar()
        {
            try
            {
                Directory.CreateDirectory(App.PastaInstalacao);
                if (!string.Equals(Application.ExecutablePath, ExeInstalado, StringComparison.OrdinalIgnoreCase)) File.Copy(Application.ExecutablePath, ExeInstalado, true);
                Atalho(AtalhoDesktop, ExeInstalado); Atalho(AtalhoMenu, ExeInstalado);
                App.Log("Instalado em " + App.PastaInstalacao);
                Aviso("Instalado! Use o atalho \"Otimizador\" na Área de Trabalho ou no Menu Iniciar.\nO arquivo que você baixou pode ser apagado.");
            }
            catch (Exception ex) { Aviso("Não foi possível instalar: " + ex.Message); }
        }

        public void Desinstalar()
        {
            var r = MessageBox.Show(this, "Antes de desinstalar, desfazer as mudanças feitas pelo app (otimizações, inicialização, Modo Jogo)?\n\nSim = desfaz e desinstala\nNão = só desinstala\nCancelar = não faz nada", "Desinstalar", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
            if (r == DialogResult.Cancel) return;
            if (r == DialogResult.Yes)
            {
                foreach (var o in Otimizacoes.Todas()) if (Otimizacoes.TemBackup(o.Id)) o.Reverter();
                Inicializacao.RestaurarTudo(); PlacaVideo.RestaurarTudo(); if (ModoJogo.Ativo) ModoJogo.Desativar();
            }
            try { File.Delete(AtalhoDesktop); } catch { }
            try { File.Delete(AtalhoMenu); } catch { }
            try { Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree(Versao.ChaveDesinstalar, false); } catch { }
            App.Log("Desinstalado");
            string apagar = "";
            if (Directory.Exists(App.PastaInstalacao)) apagar += " & rmdir /s /q \"" + App.PastaInstalacao + "\"";
            if (r == DialogResult.Yes && Directory.Exists(App.PastaDados)) apagar += " & rmdir /s /q \"" + App.PastaDados + "\"";
            if (apagar != "")
                Process.Start(new ProcessStartInfo("cmd.exe", "/c timeout /t 2 /nobreak >nul" + apagar) { CreateNoWindow = true, UseShellExecute = false });
            Aviso("Desinstalado. " + (r == DialogResult.No ? "As configurações originais guardadas ficaram em " + App.PastaDados + " (caso queira restaurar depois)." : ""));
            relogio.Stop(); timerJogo.Stop(); EncerrarPartida(false); FormClosing -= AoFechar; Close();
        }

        void AoFechar(object sender, FormClosingEventArgs e)
        {
            if (!ModoJogo.Ativo) { EncerrarPartida(true); return; }
            var r = MessageBox.Show(this, "O Modo Jogo está ligado. Desativar antes de sair (volta o plano de energia)?", "Otimizador", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
            if (r == DialogResult.Cancel) { e.Cancel = true; return; }
            if (r == DialogResult.Yes) DesativarModo(true);
            EncerrarPartida(true);
        }
    }
}
