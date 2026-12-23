using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows.Forms;
using Microsoft.Win32;

[assembly: AssemblyTitle("Instalador do Otimizador")]
[assembly: AssemblyProduct("Otimizador")]

namespace Otimizador
{
    // Instalador por usuário: copia o programa (embutido neste .exe), cria os atalhos e registra
    // em "Aplicativos instalados". Não precisa de administrador.
    static class Setup
    {
        [STAThread]
        static void Main()
        {
            Application.EnableVisualStyles();
            string pasta = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Otimizador");
            string exe = Path.Combine(pasta, "Otimizador.exe");
            if (MessageBox.Show("Instalar o Otimizador " + Versao.Atual + "?\n\nPasta: " + pasta + "\nCria atalhos na Área de Trabalho e no Menu Iniciar.", "Instalador", MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;
            try
            {
                // Não rebaixar uma instalação que já foi atualizada.
                if (File.Exists(exe) && new Version(FileVersionInfo.GetVersionInfo(exe).FileVersion) > new Version(Versao.Atual + ".0"))
                {
                    MessageBox.Show("Já existe uma versão mais nova instalada.", "Instalador"); return;
                }
                Directory.CreateDirectory(pasta);
                using (var origem = Assembly.GetExecutingAssembly().GetManifestResourceStream("Otimizador.exe"))
                using (var destino = File.Create(exe)) origem.CopyTo(destino);

                foreach (var onde in new[] { Environment.SpecialFolder.DesktopDirectory, Environment.SpecialFolder.Programs })
                    Atalho(Path.Combine(Environment.GetFolderPath(onde), "Otimizador.lnk"), exe);

                using (var k = Registry.CurrentUser.CreateSubKey(Versao.ChaveDesinstalar))
                {
                    k.SetValue("DisplayName", "Otimizador");
                    k.SetValue("DisplayVersion", Versao.Atual);
                    k.SetValue("DisplayIcon", exe);
                    k.SetValue("InstallLocation", pasta);
                    k.SetValue("UninstallString", "\"" + exe + "\" --desinstalar");
                    k.SetValue("NoModify", 1); k.SetValue("NoRepair", 1);
                }
            }
            catch (Exception ex) { MessageBox.Show("Não foi possível instalar (o Otimizador está aberto?): " + ex.Message, "Instalador"); return; }

            if (MessageBox.Show("Instalado. Abrir o Otimizador agora?", "Instalador", MessageBoxButtons.YesNo) == DialogResult.Yes)
                try { Process.Start(exe); } catch { }   // o usuário pode recusar o pedido de administrador
        }

        static void Atalho(string lnk, string alvo)
        {
            var tipo = Type.GetTypeFromProgID("WScript.Shell");
            object sh = Activator.CreateInstance(tipo);
            object s = tipo.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, sh, new object[] { lnk });
            var t = s.GetType();
            t.InvokeMember("TargetPath", BindingFlags.SetProperty, null, s, new object[] { alvo });
            t.InvokeMember("WorkingDirectory", BindingFlags.SetProperty, null, s, new object[] { Path.GetDirectoryName(alvo) });
            t.InvokeMember("Save", BindingFlags.InvokeMethod, null, s, null);
        }
    }
}
