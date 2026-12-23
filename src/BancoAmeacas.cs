using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace Otimizador
{
    // Regras extras baixadas da internet: somam-se às que já vêm no programa, nunca as substituem.
    class RegrasExtras
    {
        public DateTime Data;
        public List<string> Mineradores = new List<string>(), Comandos = new List<string>();
        public HashSet<int> Portas = new HashSet<int>();

        public static RegrasExtras Ler(byte[] dados)
        {
            var r = new RegrasExtras();
            foreach (var linha in Encoding.UTF8.GetString(dados).Trim('\uFEFF').Split('\n'))
            {
                var p = linha.Trim().Split(new[] { '=' }, 2);
                if (p.Length != 2 || p[0].StartsWith("#")) continue;
                string v = p[1].Trim(); int porta;
                if (p[0] == "data") DateTime.TryParseExact(v, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out r.Data);
                else if (v.Length < 3) continue;   // termo curto demais acusaria quase tudo
                else if (p[0] == "minerador") r.Mineradores.Add(v);
                else if (p[0] == "comando") r.Comandos.Add(v);
                else if (p[0] == "porta" && int.TryParse(v, out porta)) r.Portas.Add(porta);
            }
            return r;
        }

        public int Total { get { return Mineradores.Count + Comandos.Count + Portas.Count; } }
    }

    // ---------------- Atualização do banco de ameaças antes de cada verificação ----------------
    static class BancoAmeacas
    {
        public static RegrasExtras Extras = new RegrasExtras();

        static string Cache { get { return Path.Combine(App.PastaDados, "regras.txt"); } }
        static string CacheAss { get { return Path.Combine(App.PastaDados, "regras.sig"); } }

        // Devolve o que foi atualizado, para aparecer no topo da verificação.
        public static List<Achado> Atualizar()
        {
            return new List<Achado> { Defender_(), Regras_() };
        }

        static Achado Linha(bool ok, string titulo, string detalhe)
        {
            return new Achado { Nivel = ok ? "OK" : "Atenção", Cat = "Atualização", Titulo = titulo, Detalhe = detalhe };
        }

        static Achado Defender_()
        {
            string falha = null;
            try
            {
                string exe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"Windows Defender\MpCmdRun.exe");
                using (var p = Process.Start(new ProcessStartInfo(exe, "-SignatureUpdate") { UseShellExecute = false, CreateNoWindow = true }))
                {
                    if (!p.WaitForExit(180000)) { p.Kill(); falha = "demorou mais de 3 minutos"; }
                    else if (p.ExitCode != 0) falha = "código " + p.ExitCode;
                }
            }
            catch (Exception ex) { falha = ex.Message; }

            DateTime? data = null;
            var st = Defender.Status();
            if (st != null) data = Util.DataWmi(Util.P(st, "AntivirusSignatureLastUpdated"));
            App.Log("Banco do Defender: " + (falha ?? "atualizado"));
            string quando = data == null ? "data desconhecida" : "definições de " + data.Value.ToString("dd/MM/yyyy HH:mm");
            if (falha == null && data != null) return Linha(true, "Banco do Defender conferido agora: " + quando, "Mantido pela Microsoft.");
            return Linha(false, "Não foi possível atualizar o banco do Defender: " + quando,
                (falha ?? "o Windows não informou a data") + ". Confira a internet, ou se outro antivírus está no lugar do Defender.");
        }

        static Achado Regras_()
        {
            string falha = null;
            CarregarCache();
            try
            {
                if (!Atualizacao.Configurada) throw new InvalidOperationException("endereço de atualização não configurado");
                byte[] dados = Atualizacao.Baixar("regras.txt");
                byte[] ass = Convert.FromBase64String(Encoding.ASCII.GetString(Atualizacao.Baixar("regras.sig")).Trim());
                if (!Atualizacao.AssinaturaValida(dados, ass)) falha = "o arquivo baixado não tem a assinatura de quem publica";
                else
                {
                    var novas = RegrasExtras.Ler(dados);
                    // Não troca regras novas por antigas (arquivo velho ainda assinado).
                    if (novas.Data >= Extras.Data)
                    {
                        Directory.CreateDirectory(App.PastaDados);
                        File.WriteAllBytes(Cache, dados); File.WriteAllText(CacheAss, Convert.ToBase64String(ass));
                        Extras = novas;
                    }
                }
            }
            catch (Exception ex) { falha = ex.Message; }

            App.Log("Regras de ameaças: " + (falha ?? "conferidas"));
            string quando = Extras.Data == DateTime.MinValue ? "só as que vêm no programa"
                : "lista de " + Extras.Data.ToString("dd/MM/yyyy") + " (" + Extras.Total + " regra(s) além das do programa)";
            return falha == null ? Linha(true, "Regras do Otimizador conferidas agora: " + quando, "Publicadas por quem mantém o programa.")
                : Linha(false, "Não foi possível baixar as regras novas; usando " + quando, falha);
        }

        // A cópia local também precisa estar assinada: a pasta é gravável pelo usuário e o app roda como administrador.
        static void CarregarCache()
        {
            try
            {
                if (!File.Exists(Cache) || !File.Exists(CacheAss)) return;
                byte[] dados = File.ReadAllBytes(Cache);
                if (Atualizacao.AssinaturaValida(dados, Convert.FromBase64String(File.ReadAllText(CacheAss).Trim()))) Extras = RegrasExtras.Ler(dados);
            }
            catch { }
        }
    }
}
