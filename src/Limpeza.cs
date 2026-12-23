using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;

namespace Otimizador
{
    // ---------------- Limpeza de cache e arquivos temporários ----------------
    class AppLimpavel
    {
        public string Nome, Apaga, Mantem;
        public string[] Processos = new string[0];
        public List<string> Pastas = new List<string>();   // só pastas de cache que existem
        public long Bytes;
        public string Filtro = "*";          // limita os arquivos apagados (ex.: miniaturas)
        public int IdadeMinimaHoras;         // poupa arquivos recentes (temporários em uso)
        public bool ExigeFechado;            // não fecha o programa à força: pede para o usuário fechar
        public string ComoLimpar;            // preenchido = só mostra o tamanho e ensina a limpar
        public bool Aberto { get { return Processos.Any(n => Process.GetProcessesByName(n).Length > 0); } }
    }

    static class Limpeza
    {
        // Trocadas só no autoteste, para nunca apagar dados reais durante o teste.
        public static string Local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        public static string Roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        public static string Windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);

        // Pastas de cache de um app baseado em Chromium/Electron. Login, configurações e "Local Storage" ficam de fora.
        static readonly string[] CacheChromium = { "Cache", "Code Cache", "GPUCache", "DawnCache", "DawnGraphiteCache", "DawnWebGPUCache", "GrShaderCache", "ShaderCache" };

        public static List<AppLimpavel> Detectar()
        {
            var lista = new List<AppLimpavel>();
            MusicaEConversa(lista);
            Navegadores(lista);
            Outros(lista);
            return lista.OrderByDescending(a => a.Bytes).ToList();
        }

        static void MusicaEConversa(List<AppLimpavel> lista)
        {
            var spotify = new AppLimpavel
            {
                Nome = "Spotify", Processos = new[] { "Spotify" },
                Apaga = "Cache de músicas (trechos já ouvidos, guardados para não baixar de novo) e cache da interface (capas, imagens e arquivos temporários). Músicas baixadas para ouvir offline, se houver, também podem ser apagadas: será preciso baixar de novo.",
                Mantem = "Login, configurações, playlists e curtidas."
            };
            var raizes = new List<string> { Path.Combine(Local, "Spotify") };
            raizes.AddRange(Pacotes("SpotifyAB.SpotifyMusic_*").Select(p => Path.Combine(p, @"LocalCache\Spotify")));
            var sub = new List<string> { "Data" };
            foreach (var perfil in new[] { "Browser", "Default" }) sub.AddRange(CacheChromium.Select(c => perfil + "\\" + c));
            sub.AddRange(new[] { "GrShaderCache", "ShaderCache" });
            Juntar(lista, spotify, raizes, sub);

            var deezer = new List<string> { Path.Combine(Roaming, "deezer-desktop") };
            deezer.AddRange(Pacotes("*Deezer*").Select(p => Path.Combine(p, @"LocalCache\Roaming\deezer-desktop")));
            Juntar(lista, Musica("Deezer"), deezer, CacheChromium);
            Juntar(lista, Musica("TIDAL"), new List<string> { Path.Combine(Roaming, "TIDAL") }, CacheChromium);

            foreach (var d in new[] { new[] { "Discord", "discord", "Discord" }, new[] { "Discord PTB", "discordptb", "DiscordPTB" }, new[] { "Discord Canary", "discordcanary", "DiscordCanary" } })
                Juntar(lista, new AppLimpavel
                {
                    Nome = d[0], Processos = new[] { d[2] },
                    Apaga = "Cache de imagens, vídeos, GIFs e figurinhas já vistos nas conversas, e arquivos temporários da interface. Tudo é baixado de novo quando você abrir a conversa.",
                    Mantem = "Login, mensagens, servidores e configurações."
                }, new List<string> { Path.Combine(Roaming, d[1]) }, CacheChromium);

            var teams = Pacotes("MSTeams_*").SelectMany(p => Perfis(Path.Combine(p, @"LocalCache\Microsoft\MSTeams\EBWebView"))).ToList();
            Juntar(lista, new AppLimpavel
            {
                Nome = "Microsoft Teams", Processos = new[] { "ms-teams" },
                Apaga = "Cache de imagens e arquivos temporários da interface do Teams.",
                Mantem = "Login, conversas, arquivos e configurações."
            }, teams, CacheChromium);

            var zap = new AppLimpavel
            {
                Nome = "WhatsApp", Processos = new[] { "WhatsApp" },
                Apaga = "Nada por aqui: apagar as pastas do WhatsApp pode fazer você perder fotos, áudios e documentos.",
                Mantem = "Tudo.",
                ComoLimpar = "Abra o WhatsApp > Configurações > Armazenamento e dados > Gerenciar armazenamento, e apague o que não quiser mais (vídeos e arquivos grandes primeiro)."
            };
            Juntar(lista, zap, Pacotes("*WhatsAppDesktop_*").ToList(), new[] { "LocalCache", "LocalState" });
        }

        static void Navegadores(List<AppLimpavel> lista)
        {
            var navegadores = new[]
            {
                new { Nome = "Google Chrome", Processo = "chrome", Pastas = Perfis(Path.Combine(Local, @"Google\Chrome\User Data")) },
                new { Nome = "Microsoft Edge", Processo = "msedge", Pastas = Perfis(Path.Combine(Local, @"Microsoft\Edge\User Data")) },
                new { Nome = "Brave", Processo = "brave", Pastas = Perfis(Path.Combine(Local, @"BraveSoftware\Brave-Browser\User Data")) },
                new { Nome = "Opera GX", Processo = "opera", Pastas = Perfis(Path.Combine(Local, @"Opera Software\Opera GX Stable")).Concat(Perfis(Path.Combine(Roaming, @"Opera Software\Opera GX Stable"))).ToList() },
                new { Nome = "Opera", Processo = "opera", Pastas = Perfis(Path.Combine(Local, @"Opera Software\Opera Stable")).Concat(Perfis(Path.Combine(Roaming, @"Opera Software\Opera Stable"))).ToList() },
            };
            foreach (var n in navegadores)
                Juntar(lista, new AppLimpavel
                {
                    Nome = n.Nome, Processos = new[] { n.Processo }, ExigeFechado = true,
                    Apaga = "Cache de páginas, imagens e scripts já visitados. Os sites carregam um pouco mais devagar na primeira visita.",
                    Mantem = "Senhas, histórico, favoritos, cookies (você continua logado) e extensões."
                }, n.Pastas, CacheChromium);
        }

        static void Outros(List<AppLimpavel> lista)
        {
            Juntar(lista, new AppLimpavel
            {
                Nome = "Sombreadores de vídeo (NVIDIA, AMD, DirectX)",
                Apaga = "Cache de efeitos gráficos já preparados pelos jogos. ATENÇÃO: os jogos podem engasgar nas primeiras partidas até recriar. Vale a pena só se houver falhas visuais, travamentos ou falta de espaço.",
                Mantem = "Jogos, saves e configurações."
            }, new List<string> { Local }, new[] { @"NVIDIA\DXCache", @"NVIDIA\GLCache", @"AMD\DxCache", "D3DSCache" });

            Juntar(lista, new AppLimpavel
            {
                Nome = "Steam (loja interna)", Processos = new[] { "steam" }, ExigeFechado = true,
                Apaga = "Cache das páginas da loja e da comunidade dentro da Steam.",
                Mantem = "Jogos instalados, saves, login e configurações."
            }, Perfis(Path.Combine(Local, @"Steam\htmlcache")), CacheChromium);

            Juntar(lista, new AppLimpavel
            {
                Nome = "Cache de programação (pip e npm)",
                Apaga = "Pacotes de Python e Node já baixados. Serão baixados de novo quando um projeto precisar (exige internet).",
                Mantem = "Pacotes instalados e seus projetos."
            }, new List<string> { Local }, new[] { @"pip\cache", @"npm-cache\_cacache" });

            Juntar(lista, new AppLimpavel
            {
                Nome = "Arquivos temporários", IdadeMinimaHoras = 24,
                Apaga = "Sobras das pastas Temp (do usuário e do Windows) com mais de 1 dia. Arquivos em uso são pulados. Feche instaladores antes.",
                Mantem = "Documentos, downloads e arquivos recentes."
            }, new List<string> { Path.Combine(Local, "Temp"), Path.Combine(Windows, "Temp") }, new[] { "" });

            Juntar(lista, new AppLimpavel
            {
                Nome = "Miniaturas do Explorador de Arquivos", Filtro = "thumbcache_*.db",
                Apaga = "Prévia das fotos e vídeos nas pastas. O Windows recria quando você abrir a pasta. O que estiver em uso fica.",
                Mantem = "Suas fotos, vídeos e arquivos."
            }, new List<string> { Local }, new[] { @"Microsoft\Windows\Explorer" });

            var erros = new AppLimpavel
            {
                Nome = "Relatórios de erro",
                Apaga = "Despejos de memória gerados quando programas ou o Windows travaram. Só servem para quem está investigando a falha.",
                Mantem = "Todo o resto."
            };
            Juntar(lista, erros, new List<string> { Path.Combine(Local, "CrashDumps"), Path.Combine(Windows, "Minidump") }, new[] { "" });
        }

        static AppLimpavel Musica(string nome)
        {
            return new AppLimpavel
            {
                Nome = nome, Processos = new[] { nome },
                Apaga = "Cache de músicas, capas e imagens e arquivos temporários da interface.",
                Mantem = "Login, configurações e playlists."
            };
        }

        static IEnumerable<string> Pacotes(string padrao)
        {
            string dir = Path.Combine(Local, "Packages");
            return Directory.Exists(dir) ? Directory.GetDirectories(dir, padrao) : new string[0];
        }

        // A própria pasta e cada perfil dentro dela (Default, Profile 1...).
        static List<string> Perfis(string raiz)
        {
            var l = new List<string>();
            if (!Directory.Exists(raiz) || EhAtalho(raiz)) return l;
            l.Add(raiz);
            try { l.AddRange(Directory.GetDirectories(raiz).Where(d => !EhAtalho(d))); } catch { }
            return l;
        }

        // O item entra na lista quando há o que medir nele.
        static void Juntar(List<AppLimpavel> lista, AppLimpavel app, List<string> raizes, IEnumerable<string> subpastas)
        {
            foreach (var r in raizes.Where(Directory.Exists))
                foreach (var s in subpastas)
                {
                    string p = s == "" ? r : Path.Combine(r, s);
                    if (Directory.Exists(p) && !EhAtalho(p)) app.Pastas.Add(p);
                }
            if (app.Pastas.Count == 0) return;
            app.Bytes = app.Pastas.Sum(p => Alvos(app, p).Sum(f => Tamanho(f)));
            lista.Add(app);
        }

        // Junção/link simbólico: nunca seguir, para não apagar nada fora da pasta de cache.
        static bool EhAtalho(string pasta) { try { return (File.GetAttributes(pasta) & FileAttributes.ReparsePoint) != 0; } catch { return true; } }

        static IEnumerable<string> Arquivos(string pasta, string filtro)
        {
            string[] arquivos, subs;
            try { arquivos = Directory.GetFiles(pasta, filtro); subs = Directory.GetDirectories(pasta); }
            catch { yield break; }
            foreach (var f in arquivos) yield return f;
            foreach (var s in subs)
                if (!EhAtalho(s))
                    foreach (var f in Arquivos(s, filtro)) yield return f;
        }

        static IEnumerable<string> Alvos(AppLimpavel app, string pasta)
        {
            var todos = Arquivos(pasta, app.Filtro);
            if (app.IdadeMinimaHoras == 0) return todos;
            var limite = DateTime.UtcNow.AddHours(-app.IdadeMinimaHoras);
            return todos.Where(f => { try { return File.GetLastWriteTimeUtc(f) < limite && File.GetCreationTimeUtc(f) < limite; } catch { return false; } });
        }

        static long Tamanho(string arquivo) { try { return new FileInfo(arquivo).Length; } catch { return 0; } }

        public static void Fechar(AppLimpavel app)
        {
            foreach (var nome in app.Processos)
                foreach (var p in Process.GetProcessesByName(nome))
                    try { p.Kill(); p.WaitForExit(5000); } catch { }
            System.Threading.Thread.Sleep(800);
        }

        // Apaga os arquivos (mantém as pastas). Arquivo em uso é pulado e contado.
        public static long Limpar(AppLimpavel app, out int falhas)
        {
            long liberado = 0; falhas = 0;
            if (app.ComoLimpar != null) return 0;   // só informativo: nunca apaga
            foreach (var pasta in app.Pastas)
                foreach (var f in Alvos(app, pasta).ToList())
                {
                    long t = Tamanho(f);
                    try { File.Delete(f); liberado += t; } catch { falhas++; }
                }
            App.Log("Limpeza " + app.Nome + ": " + Util.Fmt(liberado) + (falhas > 0 ? " (" + falhas + " arquivo(s) em uso)" : ""));
            return liberado;
        }

        public static long TotalLiberado
        {
            get { long v; return long.TryParse(App.Config.Get("limpeza.total", "0"), out v) ? v : 0; }
            set { App.Config.Set("limpeza.total", value.ToString()); }
        }
    }
}
