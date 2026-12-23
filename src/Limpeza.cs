using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;

namespace Otimizador
{
    // ---------------- Limpeza de cache de aplicativos (Spotify, Deezer, TIDAL, Discord) ----------------
    class AppLimpavel
    {
        public string Nome, Apaga, Mantem;
        public string[] Processos;
        public List<string> Pastas = new List<string>();   // só pastas de cache que existem
        public long Bytes;
        public bool Aberto { get { return Processos.Any(n => Process.GetProcessesByName(n).Length > 0); } }
    }

    static class Limpeza
    {
        // Trocadas só no autoteste, para nunca apagar dados reais durante o teste.
        public static string Local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        public static string Roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);

        // Pastas de cache de um app baseado em Chromium/Electron. Login, configurações e "Local Storage" ficam de fora.
        static readonly string[] CacheChromium = { "Cache", "Code Cache", "GPUCache", "DawnCache", "DawnGraphiteCache", "DawnWebGPUCache", "GrShaderCache", "ShaderCache" };

        public static List<AppLimpavel> Detectar()
        {
            var lista = new List<AppLimpavel>();

            var spotify = new AppLimpavel
            {
                Nome = "Spotify", Processos = new[] { "Spotify" },
                Apaga = "Cache de músicas (trechos já ouvidos, guardados para não baixar de novo) e cache da interface (capas, imagens e arquivos temporários). Músicas baixadas para ouvir offline, se houver, também podem ser apagadas: será preciso baixar de novo.",
                Mantem = "Login, configurações, playlists e curtidas."
            };
            var raizesSpotify = new List<string> { Path.Combine(Local, "Spotify") };
            raizesSpotify.AddRange(Pacotes("SpotifyAB.SpotifyMusic_*").Select(p => Path.Combine(p, @"LocalCache\Spotify")));
            var subSpotify = new List<string> { "Data" };
            foreach (var perfil in new[] { "Browser", "Default" }) subSpotify.AddRange(CacheChromium.Select(c => perfil + "\\" + c));
            subSpotify.AddRange(new[] { "GrShaderCache", "ShaderCache" });
            Juntar(lista, spotify, raizesSpotify, subSpotify);

            var raizesDeezer = new List<string> { Path.Combine(Roaming, "deezer-desktop") };
            raizesDeezer.AddRange(Pacotes("*Deezer*").Select(p => Path.Combine(p, @"LocalCache\Roaming\deezer-desktop")));
            Juntar(lista, Chromium("Deezer", "Deezer"), raizesDeezer, CacheChromium);

            Juntar(lista, Chromium("TIDAL", "TIDAL"), new List<string> { Path.Combine(Roaming, "TIDAL") }, CacheChromium);

            foreach (var d in new[] { new[] { "Discord", "discord", "Discord" }, new[] { "Discord PTB", "discordptb", "DiscordPTB" }, new[] { "Discord Canary", "discordcanary", "DiscordCanary" } })
            {
                var a = Chromium(d[0], d[2]);
                a.Apaga = "Cache de imagens, vídeos, GIFs e figurinhas já vistos nas conversas, e arquivos temporários da interface. Tudo é baixado de novo quando você abrir a conversa.";
                a.Mantem = "Login, mensagens, servidores e configurações.";
                Juntar(lista, a, new List<string> { Path.Combine(Roaming, d[1]) }, CacheChromium);
            }
            return lista;
        }

        static AppLimpavel Chromium(string nome, string processo)
        {
            return new AppLimpavel
            {
                Nome = nome, Processos = new[] { processo },
                Apaga = "Cache de músicas, capas e imagens e arquivos temporários da interface.",
                Mantem = "Login, configurações e playlists."
            };
        }

        static IEnumerable<string> Pacotes(string padrao)
        {
            string dir = Path.Combine(Local, "Packages");
            return Directory.Exists(dir) ? Directory.GetDirectories(dir, padrao) : new string[0];
        }

        // O app entra na lista quando a pasta dele existe, mesmo que o cache esteja vazio.
        static void Juntar(List<AppLimpavel> lista, AppLimpavel app, List<string> raizes, IEnumerable<string> subpastas)
        {
            var existentes = raizes.Where(Directory.Exists).ToList();
            if (existentes.Count == 0) return;
            foreach (var r in existentes)
                foreach (var s in subpastas)
                {
                    string p = Path.Combine(r, s);
                    if (Directory.Exists(p) && !EhAtalho(p)) app.Pastas.Add(p);
                }
            app.Bytes = app.Pastas.Sum(p => Arquivos(p).Sum(f => Tamanho(f)));
            lista.Add(app);
        }

        // Junção/link simbólico: nunca seguir, para não apagar nada fora da pasta de cache.
        static bool EhAtalho(string pasta) { try { return (File.GetAttributes(pasta) & FileAttributes.ReparsePoint) != 0; } catch { return true; } }

        static IEnumerable<string> Arquivos(string pasta)
        {
            string[] arquivos, subs;
            try { arquivos = Directory.GetFiles(pasta); subs = Directory.GetDirectories(pasta); }
            catch { yield break; }
            foreach (var f in arquivos) yield return f;
            foreach (var s in subs)
                if (!EhAtalho(s))
                    foreach (var f in Arquivos(s)) yield return f;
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
            foreach (var pasta in app.Pastas)
                foreach (var f in Arquivos(pasta).ToList())
                {
                    long t = Tamanho(f);
                    try { File.Delete(f); liberado += t; } catch { falhas++; }
                }
            App.Log("Limpeza " + app.Nome + ": " + Util.Fmt(liberado) + (falhas > 0 ? " (" + falhas + " arquivo(s) em uso)" : ""));
            return liberado;
        }
    }
}
