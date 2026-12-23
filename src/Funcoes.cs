using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Management;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace Otimizador
{
    class ItemDiag { public string Status, Item, Valor, Recomendacao; }
    class Achado { public string Nivel, Cat, Titulo, Detalhe; }

    // =====================================================================
    // OTIMIZAÇÕES (todas reversíveis: o valor original fica guardado)
    // =====================================================================
    class Otim
    {
        public string Id, Nome, Descricao;
        public bool Reiniciar;
        public Func<bool> Ativa;
        public Func<string> Aplicar;   // devolve null = ok, ou mensagem de erro
        public Func<string> Reverter;
    }

    static class Otimizacoes
    {
        public const string GuidAlto = "8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c";
        public const string GuidMaximo = "e9a42b02-d5df-448d-aa00-03f14749eb61";
        const string OverlayMelhorDesempenho = "ded574b5-45a0-4f42-8737-46345c09c238";
        static readonly Regex ReGuid = new Regex("[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}", RegexOptions.IgnoreCase);

        public static string PlanoAtivo(out string nome)
        {
            string o = Util.Run("powercfg", "/getactivescheme", 10000);
            var m = Regex.Match(o, @"([0-9a-f]{8}-[0-9a-f-]{27})\s*\(([^)]*)\)", RegexOptions.IgnoreCase);
            nome = m.Success ? m.Groups[2].Value : "";
            return m.Success ? m.Groups[1].Value.ToLower() : "";
        }

        public static bool PlanoEhDesempenho()
        {
            string n; string g = PlanoAtivo(out n);
            return g == GuidAlto || g == GuidMaximo || g == App.Config.Get("energia.guid", "x")
                || Regex.IsMatch(n, "desempenho|performance|ultimate|m[aá]ximo", RegexOptions.IgnoreCase);
        }

        public static string AtivarPlanoMaximo()
        {
            string guid = App.Config.Get("energia.guid", "");
            string lista = Util.Run("powercfg", "/list", 10000);
            if (guid == "" || lista.IndexOf(guid, StringComparison.OrdinalIgnoreCase) < 0)
            {
                string o = Util.Run("powercfg", "-duplicatescheme " + GuidMaximo, 15000);
                var m = ReGuid.Matches(o).Cast<Match>().Select(x => x.Value.ToLower()).FirstOrDefault(x => x != GuidMaximo);
                guid = m ?? "";
                if (guid != "") App.Config.Set("energia.guid", guid);
            }
            string n;
            if (guid != "") { Util.Run("powercfg", "/setactive " + guid, 10000); if (PlanoAtivo(out n) == guid) { NuncaDesligarNemSuspender(guid); return null; } }
            Util.Run("powercfg", "/setactive " + GuidAlto, 10000);
            if (PlanoAtivo(out n) == GuidAlto) { NuncaDesligarNemSuspender(GuidAlto); return null; }
            // Notebooks com "Modern Standby": só aceitam o modo de energia sobreposto.
            string r = Util.Run("powercfg", "/overlaysetactive " + OverlayMelhorDesempenho, 10000);
            if (!r.StartsWith("ERRO") && r.Trim().Length == 0) return null;
            return "O Windows não aceitou trocar o plano de energia. Ajuste em Configurações > Sistema > Energia > Modo de energia: Melhor desempenho.";
        }

        // O plano de desempenho nasce com monitor/suspensão em 10 min (3 min na bateria).
        // Aqui tudo vira "nunca" (0), na tomada e na bateria, e o plano é reativado para valer.
        static void NuncaDesligarNemSuspender(string guid)
        {
            foreach (var cfg in new[] { "monitor-timeout", "standby-timeout", "hibernate-timeout", "disk-timeout" })
                foreach (var fonte in new[] { "ac", "dc" })
                    Util.Run("powercfg", "/change " + cfg + "-" + fonte + " 0", 10000);
            Util.Run("powercfg", "/setactive " + guid, 10000);
        }

        public static void AtivarPlano(string guid) { if (!string.IsNullOrEmpty(guid)) Util.Run("powercfg", "/setactive " + guid, 10000); }

        static void Mudar(string id, RegistryHive h, string caminho, string nome, int valor)
        {
            string chave = "reg|" + id + "|" + (h == RegistryHive.LocalMachine ? "HKLM" : "HKCU") + "|" + caminho + "|" + nome;
            object atual = Util.RegGet(h, caminho, nome);
            App.Backup.SetSeNovo(chave, atual == null ? "(ausente)" : Convert.ToString(atual));
            Util.RegSet(h, caminho, nome, valor, RegistryValueKind.DWord);
        }

        static void Desfazer(string id)
        {
            foreach (var k in App.Backup.Chaves("reg|" + id + "|"))
            {
                var p = k.Split('|');
                var h = p[2] == "HKLM" ? RegistryHive.LocalMachine : RegistryHive.CurrentUser;
                string v = App.Backup.Get(k, "(ausente)");
                if (v == "(ausente)") Util.RegDel(h, p[3], p[4]);
                else Util.RegSet(h, p[3], p[4], int.Parse(v), RegistryValueKind.DWord);
                App.Backup.Del(k);
            }
        }

        // Usados só pelo autoteste, numa chave própria de teste.
        public static void MudarTeste(string chave) { Mudar("teste", RegistryHive.CurrentUser, chave, "Valor", 5); }
        public static void DesfazerTeste() { Desfazer("teste"); }

        static int Dword(RegistryHive h, string c, string n, int padrao)
        {
            object v = Util.RegGet(h, c, n); if (v == null) return padrao;
            try { return Convert.ToInt32(v); } catch { return padrao; }
        }

        static Func<string> Tentar(Action a, string nome)
        {
            return () =>
            {
                try { a(); App.Log(nome); return null; }
                catch (UnauthorizedAccessException) { return "Sem permissão. Abra o Otimizador como administrador."; }
                catch (Exception ex) { return ex.Message; }
            };
        }

        public static List<Otim> Todas()
        {
            const string dvr = @"Software\Microsoft\Windows\CurrentVersion\GameDVR", gcs = @"System\GameConfigStore";
            const string gb = @"Software\Microsoft\GameBar", gd = @"SYSTEM\CurrentControlSet\Control\GraphicsDrivers";
            var l = new List<Otim>();
            l.Add(new Otim
            {
                Id = "energia",
                Nome = "Plano de energia: Desempenho Máximo",
                Descricao = "Deixa o processador sempre pronto em frequência alta, sem economizar energia. Ganho real, principalmente em notebooks. Em notebook na bateria, a bateria dura menos.",
                Ativa = PlanoEhDesempenho,
                Aplicar = () =>
                {
                    string n; App.Backup.SetSeNovo("energia.anterior", PlanoAtivo(out n));
                    string r = AtivarPlanoMaximo(); App.Log("Plano de energia máximo: " + (r ?? "ok")); return r;
                },
                Reverter = () =>
                {
                    AtivarPlano(App.Backup.Get("energia.anterior", "381b4222-f694-41f0-9685-ff5bb260df2e"));   // padrão: Equilibrado
                    App.Backup.Del("energia.anterior"); App.Log("Plano de energia restaurado"); return null;
                }
            });
            l.Add(new Otim
            {
                Id = "gamedvr",
                Nome = "Desligar gravação em segundo plano do Xbox Game Bar",
                Descricao = "O Game Bar pode ficar gravando os últimos minutos o tempo todo, gastando placa de vídeo e disco. Quem grava com OBS não precisa disso. O Game Bar continua abrindo normalmente (Win+G).",
                Ativa = () => Dword(RegistryHive.CurrentUser, dvr, "AppCaptureEnabled", 1) == 0 && Dword(RegistryHive.CurrentUser, gcs, "GameDVR_Enabled", 1) == 0,
                Aplicar = Tentar(() => { Mudar("gamedvr", RegistryHive.CurrentUser, dvr, "AppCaptureEnabled", 0); Mudar("gamedvr", RegistryHive.CurrentUser, gcs, "GameDVR_Enabled", 0); }, "Gravação do Game Bar desligada"),
                Reverter = Tentar(() => Desfazer("gamedvr"), "Gravação do Game Bar restaurada")
            });
            l.Add(new Otim
            {
                Id = "gamemode",
                Nome = "Ligar o Modo de Jogo do Windows",
                Descricao = "Dá prioridade ao jogo e evita que o Windows Update instale drivers ou mostre avisos durante a partida.",
                Ativa = () => Dword(RegistryHive.CurrentUser, gb, "AutoGameModeEnabled", 1) != 0,
                Aplicar = Tentar(() => Mudar("gamemode", RegistryHive.CurrentUser, gb, "AutoGameModeEnabled", 1), "Modo de Jogo ligado"),
                Reverter = Tentar(() => Desfazer("gamemode"), "Modo de Jogo restaurado")
            });
            l.Add(new Otim
            {
                Id = "hags",
                Nome = "Agendamento de GPU acelerado por hardware (HAGS)",
                Descricao = "A própria placa de vídeo organiza o trabalho dela, reduzindo um pouco a latência. Ganho modesto em placas NVIDIA RTX/GTX 10 em diante e AMD RX 5000 em diante. Precisa reiniciar.",
                Reiniciar = true,
                Ativa = () => Dword(RegistryHive.LocalMachine, gd, "HwSchMode", 1) == 2,
                Aplicar = Tentar(() => Mudar("hags", RegistryHive.LocalMachine, gd, "HwSchMode", 2), "HAGS ligado"),
                Reverter = Tentar(() => Desfazer("hags"), "HAGS restaurado")
            });
            return l;
        }

        public static bool TemBackup(string id)
        {
            if (id == "energia") return App.Backup.Tem("energia.anterior");
            return App.Backup.Chaves("reg|" + id + "|").Any();
        }
    }

    // =====================================================================
    // PROGRAMAS QUE INICIAM COM O WINDOWS (mesmo método do Gerenciador de Tarefas)
    // =====================================================================
    class ItemInicio
    {
        public string Origem, Nome, Comando, AprovPath, Nivel, Motivo;
        public RegistryHive AprovHive;
        public bool Habilitado;
    }

    static class Inicializacao
    {
        const string Aprov = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\";
        const string Run = @"Software\Microsoft\Windows\CurrentVersion\Run";

        public static List<ItemInicio> Listar()
        {
            var l = new List<ItemInicio>();
            LerRun(l, RegistryHive.CurrentUser, RegistryView.Registry64, "Registro (este usuário)", RegistryHive.CurrentUser, Aprov + "Run");
            LerRun(l, RegistryHive.LocalMachine, RegistryView.Registry64, "Registro (todos os usuários)", RegistryHive.LocalMachine, Aprov + "Run");
            LerRun(l, RegistryHive.LocalMachine, RegistryView.Registry32, "Registro (todos, 32 bits)", RegistryHive.LocalMachine, Aprov + "Run32");
            LerPasta(l, Environment.GetFolderPath(Environment.SpecialFolder.Startup), "Pasta Inicializar (este usuário)", RegistryHive.CurrentUser);
            LerPasta(l, Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup), "Pasta Inicializar (todos)", RegistryHive.LocalMachine);
            foreach (var i in l)
            {
                i.Habilitado = EstaHabilitado(i);
                var a = Regras.AvaliarComando(i.Nome, i.Comando); i.Nivel = a[0]; i.Motivo = a[1];
            }
            return l;
        }

        static void LerRun(List<ItemInicio> l, RegistryHive h, RegistryView v, string origem, RegistryHive ah, string ap)
        {
            try
            {
                using (var b = RegistryKey.OpenBaseKey(h, v)) using (var k = b.OpenSubKey(Run))
                {
                    if (k == null) return;
                    foreach (var n in k.GetValueNames())
                        if (n != "") l.Add(new ItemInicio { Origem = origem, Nome = n, Comando = Convert.ToString(k.GetValue(n)), AprovHive = ah, AprovPath = ap });
                }
            }
            catch { }
        }

        static void LerPasta(List<ItemInicio> l, string pasta, string origem, RegistryHive ah)
        {
            try
            {
                if (!Directory.Exists(pasta)) return;
                foreach (var f in Directory.GetFiles(pasta))
                {
                    string nome = Path.GetFileName(f);
                    if (nome.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)) continue;
                    l.Add(new ItemInicio { Origem = origem, Nome = nome, Comando = f, AprovHive = ah, AprovPath = Aprov + "StartupFolder" });
                }
            }
            catch { }
        }

        static bool EstaHabilitado(ItemInicio i)
        {
            var v = Util.RegGet(i.AprovHive, i.AprovPath, i.Nome) as byte[];
            if (v == null || v.Length == 0) return true;
            return (v[0] & 1) == 0;
        }

        public static string Definir(ItemInicio i, bool habilitar)
        {
            try
            {
                string chave = "ini|" + (i.AprovHive == RegistryHive.LocalMachine ? "HKLM" : "HKCU") + "|" + i.AprovPath + "|" + i.Nome;
                var atual = Util.RegGet(i.AprovHive, i.AprovPath, i.Nome) as byte[];
                App.Backup.SetSeNovo(chave, atual == null ? "(ausente)" : BitConverter.ToString(atual));
                var b = new byte[12];
                b[0] = (byte)(habilitar ? 2 : 3);
                if (!habilitar) BitConverter.GetBytes(DateTime.Now.ToFileTimeUtc()).CopyTo(b, 4);
                Util.RegSet(i.AprovHive, i.AprovPath, i.Nome, b, RegistryValueKind.Binary);
                i.Habilitado = habilitar;
                App.Log((habilitar ? "Inicialização reativada: " : "Inicialização desativada: ") + i.Nome);
                return null;
            }
            catch (UnauthorizedAccessException) { return "Sem permissão. Abra o Otimizador como administrador."; }
            catch (Exception ex) { return ex.Message; }
        }

        public static int RestaurarTudo()
        {
            int n = 0;
            foreach (var k in App.Backup.Chaves("ini|"))
            {
                try
                {
                    var p = k.Split(new[] { '|' }, 4);
                    var h = p[1] == "HKLM" ? RegistryHive.LocalMachine : RegistryHive.CurrentUser;
                    string v = App.Backup.Get(k, "(ausente)");
                    if (v == "(ausente)") Util.RegDel(h, p[2], p[3]);
                    else Util.RegSet(h, p[2], p[3], v.Split('-').Select(x => Convert.ToByte(x, 16)).ToArray(), RegistryValueKind.Binary);
                    App.Backup.Del(k); n++;
                }
                catch { }
            }
            return n;
        }
    }

    // =====================================================================
    // WINDOWS DEFENDER (via WMI, sem abrir PowerShell)
    // =====================================================================
    class Ameaca { public string Nome, Quando, Situacao, Recursos; public DateTime Data; public bool Ativa; }

    static class Defender
    {
        const string NS = @"\\.\root\Microsoft\Windows\Defender";

        public static ManagementObject Status() { var l = Util.Wmi(NS, "SELECT * FROM MSFT_MpComputerStatus"); return l.Count > 0 ? l[0] : null; }

        public static List<string[]> Exclusoes()
        {
            var l = new List<string[]>();
            var p = Util.Wmi(NS, "SELECT * FROM MSFT_MpPreference");
            if (p.Count == 0) return l;
            foreach (var v in Util.Lista(Util.P(p[0], "ExclusionPath"))) if (!v.StartsWith("N/A")) l.Add(new[] { "Pasta/arquivo", v });
            foreach (var v in Util.Lista(Util.P(p[0], "ExclusionProcess"))) if (!v.StartsWith("N/A")) l.Add(new[] { "Processo", v });
            foreach (var v in Util.Lista(Util.P(p[0], "ExclusionExtension"))) if (!v.StartsWith("N/A")) l.Add(new[] { "Extensão", v });
            return l;
        }

        static string Invocar(string classe, string metodo, Action<ManagementBaseObject> parametros)
        {
            try
            {
                using (var mc = new ManagementClass(NS + ":" + classe))
                {
                    ManagementBaseObject p = null;
                    if (parametros != null) { p = mc.GetMethodParameters(metodo); parametros(p); }
                    var r = mc.InvokeMethod(metodo, p, null);
                    object rv = r == null ? null : Util.P(r, "ReturnValue");
                    if (rv == null || Convert.ToInt64(rv) == 0) return null;
                    return "O Defender devolveu o código " + rv + ".";
                }
            }
            catch (ManagementException ex) { return "O Defender recusou: " + ex.Message + (App.Admin ? "" : " (abra como administrador)"); }
            catch (Exception ex) { return ex.Message; }
        }

        public static string RemoverExclusao(string tipo, string valor)
        {
            string campo = tipo == "Processo" ? "ExclusionProcess" : tipo == "Extensão" ? "ExclusionExtension" : "ExclusionPath";
            string r = Invocar("MSFT_MpPreference", "Remove", p => p[campo] = new[] { valor });
            App.Log("Remover exclusão " + valor + ": " + (r ?? "ok"));
            return r;
        }

        public static string RemoverAmeacasAtivas()
        {
            string r = Invocar("MSFT_MpThreat", "Remove", null);
            App.Log("Remover ameaças ativas: " + (r ?? "ok"));
            return r;
        }

        // Verificação personalizada de um arquivo/pasta. Bloqueia até terminar: chamar fora da tela.
        public static string Verificar(string caminho)
        {
            string r = Invocar("MSFT_MpScan", "Start", p => { p["ScanPath"] = caminho; p["ScanType"] = (byte)3; });
            App.Log("Verificação de " + caminho + ": " + (r ?? "ok"));
            return r;
        }

        public static List<Ameaca> Ameacas()
        {
            var info = new Dictionary<string, ManagementObject>();
            foreach (var t in Util.Wmi(NS, "SELECT * FROM MSFT_MpThreat")) info[Util.S(t, "ThreatID")] = t;
            var l = new List<Ameaca>();
            foreach (var d in Util.Wmi(NS, "SELECT * FROM MSFT_MpThreatDetection"))
            {
                ManagementObject t; info.TryGetValue(Util.S(d, "ThreatID"), out t);
                var dt = Util.DataWmi(Util.P(d, "InitialDetectionTime")) ?? DateTime.MinValue;
                bool ativa = t != null && Convert.ToBoolean(Util.P(t, "IsActive") ?? false);
                bool ok = Convert.ToBoolean(Util.P(d, "ActionSuccess") ?? false);
                l.Add(new Ameaca
                {
                    Nome = t != null ? Util.S(t, "ThreatName") : "ID " + Util.S(d, "ThreatID"),
                    Data = dt,
                    Quando = dt == DateTime.MinValue ? "" : dt.ToString("dd/MM/yyyy HH:mm"),
                    Ativa = ativa,
                    Situacao = ativa ? "ATIVA" : ok ? "Removida / em quarentena" : "Ação falhou",
                    Recursos = string.Join("; ", Util.Lista(Util.P(d, "Resources")))
                });
            }
            return l.OrderByDescending(a => a.Data).ToList();
        }
    }

    // =====================================================================
    // TAREFAS AGENDADAS (API do Agendador de Tarefas)
    // =====================================================================
    class Tarefa { public string Nome, Pasta, Estado, Acao, Nivel, Motivo; public bool Habilitada; }

    static class Tarefas
    {
        static dynamic Servico()
        {
            dynamic s = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service"));
            s.Connect(); return s;
        }

        public static List<Tarefa> Listar()
        {
            var l = new List<Tarefa>();
            try { dynamic s = Servico(); Percorrer(s.GetFolder("\\"), l); }
            catch (Exception ex) { App.Log("Erro ao listar tarefas: " + ex.Message); }
            return l.OrderBy(t => t.Nivel == "Alto" ? 0 : t.Nivel == "Médio" ? 1 : 2).ThenBy(t => t.Nome).ToList();
        }

        static void Percorrer(dynamic pasta, List<Tarefa> l)
        {
            string caminho = pasta.Path;
            if (caminho.StartsWith("\\Microsoft", StringComparison.OrdinalIgnoreCase)) return;
            foreach (dynamic t in pasta.GetTasks(1))
            {
                try
                {
                    string nome = t.Name; string acao = Acoes(t); int estado = t.State; bool hab = t.Enabled;
                    var a = Regras.AvaliarComando(nome, acao);
                    l.Add(new Tarefa { Nome = nome, Pasta = caminho, Habilitada = hab, Estado = EstadoTexto(estado), Acao = acao, Nivel = a[0], Motivo = a[1] });
                }
                catch { }
            }
            foreach (dynamic f in pasta.GetFolders(0)) Percorrer(f, l);
        }

        static string Acoes(dynamic t)
        {
            var partes = new List<string>();
            foreach (dynamic a in t.Definition.Actions)
            {
                int tipo = a.Type;
                if (tipo == 0) { string p = a.Path; string arg = a.Arguments; partes.Add(((p ?? "") + " " + (arg ?? "")).Trim()); }
            }
            return string.Join(" ; ", partes);
        }

        static string EstadoTexto(int e)
        {
            switch (e) { case 1: return "Desativada"; case 2: return "Na fila"; case 3: return "Pronta"; case 4: return "Rodando"; default: return "Desconhecido"; }
        }

        static dynamic Obter(Tarefa x, out dynamic pasta)
        {
            dynamic s = Servico(); pasta = s.GetFolder(x.Pasta); return pasta.GetTask(x.Nome);
        }

        public static string Detalhes(Tarefa x)
        {
            var sb = new StringBuilder();
            dynamic pasta; dynamic t = Obter(x, out pasta);
            sb.AppendLine("TAREFA: " + (x.Pasta == "\\" ? "\\" : x.Pasta + "\\") + x.Nome);
            DateTime ult = t.LastRunTime, prox = t.NextRunTime;
            sb.AppendLine("Estado: " + x.Estado + " | Última execução: " + Data(ult) + " | Próxima: " + Data(prox));
            string usuario = t.Definition.Principal.UserId; int nivel = t.Definition.Principal.RunLevel;
            sb.AppendLine("Executa como: " + usuario + (nivel == 1 ? " (com privilégios máximos)" : ""));
            foreach (dynamic a in t.Definition.Actions)
            {
                int tipo = a.Type; if (tipo != 0) continue;
                string p = a.Path, arg = a.Arguments;
                sb.AppendLine(); sb.AppendLine("PROGRAMA:   " + p); sb.AppendLine("ARGUMENTOS: " + arg);
            }
            if (!string.IsNullOrEmpty(x.Motivo)) { sb.AppendLine(); sb.AppendLine("ALERTA (" + x.Nivel + "): " + x.Motivo); }
            foreach (var c in Util.CaminhosNoComando(x.Acao))
            {
                var f = new FileInfo(c);
                sb.AppendLine(); sb.AppendLine("=== ARQUIVO: " + c);
                sb.AppendLine("Tamanho: " + f.Length + " bytes | Criado: " + f.CreationTime.ToString("dd/MM/yyyy HH:mm") + " | Modificado: " + f.LastWriteTime.ToString("dd/MM/yyyy HH:mm"));
                try { using (var fs = File.OpenRead(c)) using (var sha = SHA256.Create()) sb.AppendLine("SHA256: " + BitConverter.ToString(sha.ComputeHash(fs)).Replace("-", "")); } catch { }
                sb.AppendLine("Assinatura: " + Util.Assinatura(c));
                try
                {
                    byte[] bytes;
                    using (var fs = File.OpenRead(c)) { bytes = new byte[Math.Min(3000, f.Length)]; fs.Read(bytes, 0, bytes.Length); }
                    if (bytes.Contains((byte)0)) sb.AppendLine("(arquivo binário, sem prévia de texto)");
                    else { sb.AppendLine("--- início do conteúdo (somente leitura, nada é executado) ---"); sb.AppendLine(Encoding.UTF8.GetString(bytes)); }
                }
                catch (Exception ex) { sb.AppendLine("(não foi possível ler: " + ex.Message + ")"); }
            }
            string xml = t.Xml;
            sb.AppendLine(); sb.AppendLine("=== DEFINIÇÃO COMPLETA (XML) ==="); sb.AppendLine(xml);
            return sb.ToString();
        }

        static string Data(DateTime d) { return d.Year > 2000 ? d.ToString("dd/MM/yyyy HH:mm") : "nunca"; }

        public static string SalvarEvidencia(Tarefa x)
        {
            string dir = Path.Combine(Util.Desktop(), "Evidencias-Otimizador", DateTime.Now.ToString("yyyyMMdd-HHmmss") + "-" + Regex.Replace(x.Nome, @"[^\w\-]", "_"));
            Directory.CreateDirectory(dir);
            dynamic pasta; dynamic t = Obter(x, out pasta);
            string xml = t.Xml;
            File.WriteAllText(Path.Combine(dir, "tarefa.xml"), xml, Encoding.UTF8);
            foreach (var c in Util.CaminhosNoComando(x.Acao))
                try { File.Copy(c, Path.Combine(dir, Path.GetFileName(c) + ".bloqueado"), true); } catch { }
            return dir;
        }

        public static void Desativar(Tarefa x) { dynamic pasta; dynamic t = Obter(x, out pasta); t.Enabled = false; App.Log("Tarefa desativada: " + x.Pasta + " " + x.Nome); }
        public static void Remover(Tarefa x) { dynamic pasta; Obter(x, out pasta); pasta.DeleteTask(x.Nome, 0); App.Log("Tarefa removida: " + x.Pasta + " " + x.Nome); }

        public static List<string> ArquivosApagaveis(Tarefa x)
        {
            return Util.CaminhosNoComando(x.Acao).Where(c => Regras.Apagavel.IsMatch(c) && !Regras.Proibido.IsMatch(c)).ToList();
        }
    }

    // =====================================================================
    // VERIFICAÇÃO DE SEGURANÇA (mineração, vírus, persistência)
    // =====================================================================
    static class Seguranca
    {
        static readonly Regex ReDnsPool = new Regex(@"[\w.-]*(xmr|monero|nicehash|f2pool|ethermine|2miners|hashvault|unmineable|herominers|c3pool|minergate|nanopool|supportxmr|moneroocean)[\w.-]*", RegexOptions.IgnoreCase);

        static int Nivel(string n) { return n == "Alto" ? 0 : n == "Médio" ? 1 : 2; }

        public static List<Achado> Verificar()
        {
            var atualizacoes = BancoAmeacas.Atualizar();   // primeiro o banco de ameaças, depois a busca
            var l = new List<Achado>();
            string win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            var exclusoes = Defender.Exclusoes();
            var pastasExcl = exclusoes.Where(e => e[0] == "Pasta/arquivo").Select(e => e[1].TrimEnd('\\')).ToList();
            int eu = Process.GetCurrentProcess().Id;

            // Processos
            var nomePorPid = new Dictionary<int, string>();
            foreach (var o in Util.Wmi(@"\\.\root\cimv2", "SELECT ProcessId,Name,ExecutablePath,CommandLine FROM Win32_Process"))
            {
                int pid = Convert.ToInt32(Util.P(o, "ProcessId"));
                string nome = Path.GetFileNameWithoutExtension(Util.S(o, "Name")), cam = Util.S(o, "ExecutablePath"), cmd = Util.S(o, "CommandLine");
                nomePorPid[pid] = nome;
                if (pid == eu || pid <= 4) continue;
                if (cam.StartsWith(@"\\?\")) cam = cam.Substring(4);
                var motivos = new List<string>(); string nivel = "";
                if (Regras.EhMinerador(nome + " " + cmd)) { motivos.Add("nome/parâmetros típicos de minerador"); nivel = "Alto"; }
                if (cam != "" && Regras.NomesSistema.Contains(nome, StringComparer.OrdinalIgnoreCase) && !cam.StartsWith(win, StringComparison.OrdinalIgnoreCase)) { motivos.Add("nome de processo do Windows rodando fora da pasta do Windows (disfarce)"); nivel = "Alto"; }
                if (Regras.Interpretador.IsMatch(cmd)) { motivos.Add("interpretador rodando arquivo de ProgramData/AppData/Temp"); nivel = "Alto"; }
                if (cam != "" && !cam.StartsWith(win, StringComparison.OrdinalIgnoreCase))
                {
                    bool emExcl = pastasExcl.Any(e => cam.StartsWith(e + "\\", StringComparison.OrdinalIgnoreCase) || cam.Equals(e, StringComparison.OrdinalIgnoreCase));
                    bool emTemp = Regras.LocalTemp.IsMatch(cam);
                    if (emExcl || emTemp)
                    {
                        string sig = Util.Assinatura(cam);
                        if (!Util.Assinado(sig))
                        {
                            if (emExcl) { motivos.Add("sem assinatura e rodando de pasta EXCLUÍDA do Defender (não é verificado)"); nivel = "Alto"; }
                            else { motivos.Add("sem assinatura e rodando de pasta temporária/Downloads"); if (nivel == "") nivel = "Médio"; }
                        }
                    }
                }
                if (Regras.EhComandoSuspeito(cmd) && nivel == "") { motivos.Add("linha de comando típica de malware"); nivel = "Médio"; }
                if (nivel != "") l.Add(new Achado { Nivel = nivel, Cat = "Processo", Titulo = nome + " (PID " + pid + ")", Detalhe = string.Join("; ", motivos) + " | " + cam + " | " + cmd });
            }

            // Rede: conexões para portas típicas de pools de mineração
            foreach (var linha in Util.Run("netstat", "-ano -p TCP", 20000).Split('\n'))
            {
                var m = Regex.Match(linha, @"^\s*TCP\s+\S+\s+(\S+):(\d+)\s+\S+\s+(\d+)\s*$");
                if (!m.Success) continue;
                string ip = m.Groups[1].Value; int porta = int.Parse(m.Groups[2].Value); int pid = int.Parse(m.Groups[3].Value);
                if (ip == "0.0.0.0" || ip.StartsWith("127.") || ip == "[::]" || porta == 0) continue;
                if (Regras.EhPortaSuspeita(porta))
                {
                    string nome; nomePorPid.TryGetValue(pid, out nome);
                    l.Add(new Achado { Nivel = "Médio", Cat = "Rede", Titulo = (nome ?? "?") + " (PID " + pid + ") → " + ip + ":" + porta, Detalhe = "Porta típica de pool de mineração." });
                }
            }
            foreach (var host in ReDnsPool.Matches(Util.Run("ipconfig", "/displaydns", 20000)).Cast<Match>().Select(x => x.Value.ToLower()).Distinct())
                l.Add(new Achado { Nivel = "Médio", Cat = "Rede", Titulo = "Endereço de pool de mineração consultado: " + host, Detalhe = "Esse nome apareceu no cache de DNS do computador." });

            // O que inicia sozinho
            foreach (var i in Inicializacao.Listar().Where(i => i.Nivel != ""))
                l.Add(new Achado { Nivel = i.Nivel, Cat = "Inicialização", Titulo = i.Origem + ": " + i.Nome, Detalhe = i.Motivo + " | " + i.Comando });
            foreach (var t in Tarefas.Listar().Where(t => t.Nivel != ""))
                l.Add(new Achado { Nivel = t.Nivel, Cat = "Tarefa agendada", Titulo = (t.Pasta == "\\" ? "\\" : t.Pasta + "\\") + t.Nome, Detalhe = t.Motivo + " | " + t.Acao + " (resolva na aba Segurança > Tarefas agendadas)" });
            foreach (var s in Util.Wmi(@"\\.\root\cimv2", "SELECT Name,PathName,State FROM Win32_Service"))
            {
                string cmd = Util.S(s, "PathName");
                if (cmd == "" || Regex.IsMatch(cmd, @"^""?[a-z]:\\(windows|program files)", RegexOptions.IgnoreCase)) continue;
                var a = Regras.AvaliarComando(Util.S(s, "Name"), cmd);
                if (a[0] != "") l.Add(new Achado { Nivel = a[0], Cat = "Serviço", Titulo = Util.S(s, "Name") + " (" + Util.S(s, "State") + ")", Detalhe = a[1] + " | " + cmd });
            }
            foreach (var w in Util.Wmi(@"\\.\root\subscription", "SELECT Name FROM __EventConsumer"))
                if (Util.S(w, "Name") != "SCM Event Log Consumer")
                    l.Add(new Achado { Nivel = "Alto", Cat = "Inicialização", Titulo = "Assinatura WMI persistente: " + Util.S(w, "Name"), Detalhe = "Técnica de persistência usada por malware; raramente legítima em PC doméstico." });

            // Defender
            var st = Defender.Status();
            if (st != null && !Convert.ToBoolean(Util.P(st, "RealTimeProtectionEnabled") ?? true))
                l.Add(new Achado { Nivel = "Médio", Cat = "Antivírus", Titulo = "Proteção em tempo real do Defender DESLIGADA", Detalhe = "Malware costuma desligar isso. Pode ser normal se houver outro antivírus instalado." });
            foreach (var e in exclusoes)
            {
                string n = Regex.IsMatch(e[1], @"temp|appdata|programdata|downloads|^[a-z]:\\?$", RegexOptions.IgnoreCase) ? "Alto" : "Médio";
                l.Add(new Achado { Nivel = n, Cat = "Antivírus", Titulo = "Exclusão do Defender: " + e[1], Detalhe = "Esse local não é verificado. Vírus e cracks costumam pedir para ser excluídos. Remova em Segurança > Exclusões se não souber por que está ali." });
            }
            foreach (var a in Defender.Ameacas().Where(a => a.Ativa || a.Data > DateTime.Now.AddDays(-30)))
                l.Add(new Achado { Nivel = a.Ativa ? "Alto" : "Médio", Cat = "Antivírus", Titulo = (a.Ativa ? "Ameaça ATIVA: " : "Ameaça detectada recentemente: ") + a.Nome, Detalhe = a.Quando + " | " + a.Situacao + " | " + a.Recursos });
            int semAssin = 0; string exemplo = "";
            foreach (var p in pastasExcl)
                foreach (var f in Executaveis(p, 3, 200))
                    if (!Util.Assinado(Util.Assinatura(f))) { semAssin++; if (exemplo == "") exemplo = f; }
            if (semAssin > 0) l.Add(new Achado { Nivel = "Alto", Cat = "Antivírus", Titulo = semAssin + " executável(is) sem assinatura dentro de pasta excluída do Defender", Detalhe = "Ex.: " + exemplo + ". Remova a exclusão e mande o Defender verificar a pasta." });

            // Arquivo hosts
            try
            {
                foreach (var h in File.ReadAllLines(Path.Combine(win, @"System32\drivers\etc\hosts")))
                {
                    string t = h.Trim();
                    if (t == "" || t.StartsWith("#") || Regex.IsMatch(t, @"\.docker\.internal|\blocalhost\b", RegexOptions.IgnoreCase)) continue;
                    string n = Regex.IsMatch(t, "defender|microsoft|windowsupdate|malwarebytes|kaspersky|avast|avg|eset|norton|mcafee|bitdefender", RegexOptions.IgnoreCase) ? "Alto" : "Médio";
                    l.Add(new Achado { Nivel = n, Cat = "Arquivo hosts", Titulo = "Linha personalizada: " + t, Detalhe = "Malware usa o hosts para bloquear antivírus/atualizações ou redirecionar sites." });
                }
            }
            catch { }

            App.Config.Set("seg.ultima", DateTime.Now.ToString("yyyy-MM-dd"));
            return atualizacoes.Concat(l.OrderBy(a => Nivel(a.Nivel)).ThenBy(a => a.Cat)).ToList();
        }

        static IEnumerable<string> Executaveis(string pasta, int profundidade, int limite)
        {
            var r = new List<string>();
            var fila = new Queue<KeyValuePair<string, int>>();
            fila.Enqueue(new KeyValuePair<string, int>(pasta, 0));
            while (fila.Count > 0 && r.Count < limite)
            {
                var atual = fila.Dequeue();
                try
                {
                    foreach (var f in Directory.GetFiles(atual.Key))
                        if (Regex.IsMatch(f, @"\.(exe|dll|scr|bat|ps1|vbs)$", RegexOptions.IgnoreCase)) { r.Add(f); if (r.Count >= limite) break; }
                    if (atual.Value < profundidade) foreach (var d in Directory.GetDirectories(atual.Key)) fila.Enqueue(new KeyValuePair<string, int>(d, atual.Value + 1));
                }
                catch { }
            }
            return r;
        }
    }

    // =====================================================================
    // DIAGNÓSTICO
    // =====================================================================
    static class Diagnostico
    {
        static void Add(List<ItemDiag> l, string st, string item, string valor, string rec) { l.Add(new ItemDiag { Status = st, Item = item, Valor = valor, Recomendacao = rec }); }

        public static string NvidiaSmi()
        {
            foreach (var c in new[] { Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "nvidia-smi.exe"), Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"NVIDIA Corporation\NVSMI\nvidia-smi.exe") })
                if (File.Exists(c)) return c;
            return null;
        }

        public static List<ItemDiag> Executar()
        {
            var l = new List<ItemDiag>();

            // Memória RAM
            var mods = Util.Wmi(@"\\.\root\cimv2", "SELECT Capacity,Speed,ConfiguredClockSpeed,SMBIOSMemoryType,PartNumber FROM Win32_PhysicalMemory");
            ulong totalRam = 0; foreach (var m in mods) totalRam += Convert.ToUInt64(Util.P(m, "Capacity") ?? 0UL);
            if (mods.Count > 0)
            {
                var m0 = mods[0];
                int tipo = Convert.ToInt32(Util.P(m0, "SMBIOSMemoryType") ?? 0);
                int vel = Convert.ToInt32(Util.P(m0, "Speed") ?? 0), cfg = Convert.ToInt32(Util.P(m0, "ConfiguredClockSpeed") ?? 0);
                string ddr = tipo == 26 ? "DDR4" : tipo == 34 ? "DDR5" : tipo == 24 ? "DDR3" : "DDR";
                int anunciada = 0;
                foreach (var m in mods) foreach (Match x in Regex.Matches(Util.S(m, "PartNumber"), @"(?<!\d)(2[4-9]\d\d|[3-8]\d\d\d)(?!\d)")) anunciada = Math.Max(anunciada, int.Parse(x.Value));
                string valor = Util.Fmt(totalRam) + " " + ddr + " em " + mods.Count + " pente(s), rodando a " + cfg + " MT/s";
                if (anunciada > cfg + 100) Add(l, "Problema", "Velocidade da memória (XMP/EXPO)", valor + " (o código do pente indica " + anunciada + ")", "A memória está mais lenta do que foi vendida. Ative o perfil XMP (Intel) ou EXPO/DOCP (AMD) na BIOS. Costuma render 10–20% de FPS em jogos que usam muito o processador.");
                else if (vel > cfg + 100) Add(l, "Atenção", "Velocidade da memória (XMP/EXPO)", valor + " (suporta " + vel + ")", "Ative o XMP/EXPO na BIOS para a memória rodar na velocidade máxima.");
                else if ((tipo == 26 && cfg <= 2666) || (tipo == 34 && cfg <= 4800)) Add(l, "Atenção", "Velocidade da memória (XMP/EXPO)", valor, "Essa é a velocidade padrão de fábrica do " + ddr + ". Se o pente foi vendido como mais rápido (ex.: 3200/3600 ou 6000), ative o XMP/EXPO na BIOS.");
                else Add(l, "OK", "Velocidade da memória", valor, "");
                if (mods.Count == 1) Add(l, "Atenção", "Canais da memória", "1 pente só (single channel)", "Com um pente só a memória trabalha pela metade da largura. Dois pentes iguais (dual channel) dão ganho real em jogos.");
                if (totalRam < 15UL * 1073741824) Add(l, "Atenção", "Quantidade de RAM", Util.Fmt(totalRam), "Para jogos atuais o recomendado é 16 GB ou mais.");
            }

            // Processador
            foreach (var c in Util.Wmi(@"\\.\root\cimv2", "SELECT Name,NumberOfCores,NumberOfLogicalProcessors FROM Win32_Processor"))
                Add(l, "Info", "Processador", Util.S(c, "Name").Trim() + " (" + Util.S(c, "NumberOfCores") + " núcleos / " + Util.S(c, "NumberOfLogicalProcessors") + " threads)", "");

            // Energia
            string nomePlano; Otimizacoes.PlanoAtivo(out nomePlano);
            bool notebook = Util.Wmi(@"\\.\root\cimv2", "SELECT Name FROM Win32_Battery").Count > 0;
            if (Otimizacoes.PlanoEhDesempenho()) Add(l, "OK", "Plano de energia", nomePlano, "");
            else Add(l, "Atenção", "Plano de energia", nomePlano, "Ative \"Desempenho Máximo\" na aba Otimizações." + (notebook ? " Em notebook, jogue com o carregador ligado." : ""));

            // Otimizações do Windows
            foreach (var o in Otimizacoes.Todas().Where(o => o.Id != "energia"))
                Add(l, o.Ativa() ? "OK" : "Atenção", o.Nome, o.Ativa() ? "Aplicado" : "Não aplicado", o.Ativa() ? "" : "Aplique na aba Otimizações.");

            // Placa de vídeo
            foreach (var g in Util.Wmi(@"\\.\root\cimv2", "SELECT Name,DriverVersion,DriverDate FROM Win32_VideoController"))
            {
                string nome = Util.S(g, "Name");
                if (Regex.IsMatch(nome, "Microsoft|Virtual|Remote|Parsec|Meta", RegexOptions.IgnoreCase)) continue;
                var data = Util.DataWmi(Util.P(g, "DriverDate"));
                string valor = nome + " | driver " + Util.S(g, "DriverVersion") + (data.HasValue ? " de " + data.Value.ToString("dd/MM/yyyy") : "");
                if (data.HasValue && data.Value < DateTime.Now.AddMonths(-6)) Add(l, "Atenção", "Driver de vídeo", valor, "Driver com mais de 6 meses. Atualize pelo NVIDIA App / AMD Adrenalin / Intel. Drivers novos costumam trazer ganho em jogos recentes.");
                else Add(l, "OK", "Driver de vídeo", valor, "");
            }
            var placas = PlacaVideo.Placas();
            if (PlacaVideo.TemDuasPlacas(placas))
            {
                string dedicada = placas.First(x => x.Dedicada).Nome;
                foreach (var j in PlacaVideo.Jogos(placas))
                {
                    bool atencao = j.NaIntegrada || (!j.Forcado && j.UsandoPlaca == "");
                    Add(l, atencao ? "Atenção" : "OK", "Placa de vídeo do jogo", PlacaVideo.Descrever(j, dedicada), atencao ? "Veja a aba Modo Jogo, em \"Placa de vídeo do jogo\"." : "");
                }
            }
            string smi = NvidiaSmi();
            if (smi != null)
            {
                string o = Util.Run(smi, "--query-gpu=name,temperature.gpu,utilization.gpu,power.draw,clocks_throttle_reasons.active --format=csv,noheader,nounits", 15000);
                foreach (var linha in o.Split('\n').Where(x => x.Contains(",")))
                {
                    var p = linha.Split(',').Select(x => x.Trim()).ToArray();
                    double temp; Sessao.Numero(p[1], out temp);
                    string valor = p[0] + ": " + temp.ToString("N0") + " °C, uso " + p[2] + "%, " + p[3] + " W";
                    if (temp >= 83) Add(l, "Problema", "Temperatura da placa de vídeo", valor, "Quente demais: a placa reduz a velocidade sozinha. Limpe o pó, melhore a ventilação do gabinete.");
                    else Add(l, "OK", "Temperatura da placa de vídeo", valor, temp == 0 ? "" : "Confira de novo durante um jogo.");
                }
            }

            // Discos
            var sistema = new DriveInfo(Path.GetPathRoot(Environment.GetFolderPath(Environment.SpecialFolder.Windows)));
            double livrePct = 100.0 * sistema.AvailableFreeSpace / sistema.TotalSize;
            string vd = Util.Fmt(sistema.AvailableFreeSpace) + " livres de " + Util.Fmt(sistema.TotalSize) + " (" + livrePct.ToString("N0") + "%) em " + sistema.Name;
            if (livrePct < 5) Add(l, "Problema", "Espaço no disco do Windows", vd, "Quase cheio: o Windows fica lento e atualizações falham. Libere espaço (Configurações > Sistema > Armazenamento).");
            else if (livrePct < 15) Add(l, "Atenção", "Espaço no disco do Windows", vd, "Mantenha pelo menos 15% livre.");
            else Add(l, "OK", "Espaço no disco do Windows", vd, "");
            foreach (var d in Util.Wmi(@"\\.\root\Microsoft\Windows\Storage", "SELECT FriendlyName,MediaType,BusType,Size FROM MSFT_PhysicalDisk"))
            {
                int mt = Convert.ToInt32(Util.P(d, "MediaType") ?? 0), bus = Convert.ToInt32(Util.P(d, "BusType") ?? 0);
                string tipo = bus == 17 ? "SSD NVMe" : mt == 4 ? "SSD" : mt == 3 ? "HD (disco mecânico)" : "disco";
                string valor = Util.S(d, "FriendlyName") + " — " + tipo + ", " + Util.Fmt(Convert.ToDouble(Util.P(d, "Size") ?? 0));
                Add(l, mt == 3 ? "Atenção" : "Info", "Disco", valor, mt == 3 ? "Jogos instalados em HD mecânico carregam bem mais devagar e podem travar. Prefira instalar no SSD." : "");
            }

            // Inicialização e tempo ligado
            int ativos = Inicializacao.Listar().Count(i => i.Habilitado);
            Add(l, ativos > 8 ? "Atenção" : "OK", "Programas que abrem com o Windows", ativos + " ativos", ativos > 8 ? "Desative o que não precisa abrir sozinho na aba Inicialização." : "");
            var os = Util.Wmi(@"\\.\root\cimv2", "SELECT LastBootUpTime FROM Win32_OperatingSystem");
            if (os.Count > 0)
            {
                var boot = Util.DataWmi(Util.P(os[0], "LastBootUpTime"));
                if (boot.HasValue)
                {
                    double dias = (DateTime.Now - boot.Value).TotalDays;
                    Add(l, dias > 7 ? "Atenção" : "OK", "Tempo ligado sem reiniciar", dias.ToString("N1") + " dias", dias > 7 ? "Reinicie o PC: muito tempo ligado acumula memória presa e atualizações pendentes. (Desligar com inicialização rápida não conta como reiniciar.)" : "");
                }
            }

            // Segurança (resumo)
            var st = Defender.Status();
            if (st != null)
            {
                bool rt = Convert.ToBoolean(Util.P(st, "RealTimeProtectionEnabled") ?? false);
                Add(l, rt ? "OK" : "Problema", "Proteção em tempo real (Defender)", rt ? "Ligada" : "Desligada", rt ? "" : "Ligue em Segurança do Windows, a menos que use outro antivírus.");
            }
            int excl = Defender.Exclusoes().Count, ativas = Defender.Ameacas().Count(a => a.Ativa);
            Add(l, excl > 0 ? "Atenção" : "OK", "Exclusões do Defender", excl + "", excl > 0 ? "Confira na aba Segurança > Exclusões." : "");
            Add(l, ativas > 0 ? "Problema" : "OK", "Ameaças ativas", ativas + "", ativas > 0 ? "Remova na aba Segurança > Ameaças." : "");
            return l;
        }
    }

    // =====================================================================
    // RELATÓRIO
    // =====================================================================
    static class Relatorio
    {
        public static string Gerar(List<ItemDiag> diag, List<Achado> achados)
        {
            var sb = new StringBuilder();
            sb.Append("<!DOCTYPE html><html lang=\"pt-BR\"><head><meta charset=\"utf-8\"><title>Relatório - " + Util.Html(Environment.MachineName) + "</title><style>")
              .Append("body{font-family:Segoe UI,Arial,sans-serif;margin:24px;color:#222;background:#fafafa}table{border-collapse:collapse;width:100%;font-size:13px;background:#fff;margin-bottom:24px}")
              .Append("th,td{border:1px solid #ddd;padding:5px 8px;text-align:left;vertical-align:top;word-break:break-word}th{background:#eee}")
              .Append(".Alto,.Problema{background:#f8c9c9}.Médio,.Atenção{background:#fde7b0}.OK{background:#d7f0d7}</style></head><body>")
              .Append("<h1>Relatório do Otimizador</h1><p>Computador: <b>" + Util.Html(Environment.MachineName) + "</b> | Gerado em " + DateTime.Now.ToString("dd/MM/yyyy HH:mm") + "</p>");
            if (diag != null)
            {
                sb.Append("<h2>Diagnóstico</h2><table><tr><th>Status</th><th>Item</th><th>Valor</th><th>Recomendação</th></tr>");
                foreach (var d in diag) sb.Append("<tr><td class=\"" + d.Status + "\">" + Util.Html(d.Status) + "</td><td>" + Util.Html(d.Item) + "</td><td>" + Util.Html(d.Valor) + "</td><td>" + Util.Html(d.Recomendacao) + "</td></tr>");
                sb.Append("</table>");
            }
            if (achados != null)
            {
                sb.Append("<h2>Segurança (" + achados.Count + " achados)</h2>");
                if (achados.Count == 0) sb.Append("<p>Nenhum sinal de mineração ou malware encontrado por estes testes (não é garantia de que está limpo).</p>");
                else
                {
                    sb.Append("<table><tr><th>Nível</th><th>Categoria</th><th>Item</th><th>Detalhe</th></tr>");
                    foreach (var a in achados) sb.Append("<tr><td class=\"" + a.Nivel + "\">" + Util.Html(a.Nivel) + "</td><td>" + Util.Html(a.Cat) + "</td><td>" + Util.Html(a.Titulo) + "</td><td>" + Util.Html(a.Detalhe) + "</td></tr>");
                    sb.Append("</table>");
                }
            }
            sb.Append("<p style=\"font-size:12px;color:#666\">Análise por indícios, não é prova. Nenhuma ação foi executada ao gerar este relatório e nada foi enviado pela internet.</p></body></html>");
            string arq = Path.Combine(Util.Desktop(), "Relatorio-Otimizador-" + Environment.MachineName + "-" + DateTime.Now.ToString("yyyyMMdd-HHmm") + ".html");
            File.WriteAllText(arq, sb.ToString(), new UTF8Encoding(true));
            return arq;
        }
    }

    // =====================================================================
    // MODO JOGO
    // =====================================================================
    static class ModoJogo
    {
        public static bool Ativo { get { return App.Config.Get("mj.ativo", "0") == "1"; } }

        // Executa fora da tela (pode demorar alguns segundos fechando programas).
        public static string Ativar(bool energia, IEnumerable<string> fechar)
        {
            var log = new List<string>();
            if (energia)
            {
                string n; App.Config.Set("mj.energiaAnterior", Otimizacoes.PlanoAtivo(out n));
                string r = Otimizacoes.AtivarPlanoMaximo();
                log.Add(r == null ? "Plano de energia no máximo." : r);
            }
            var reabrir = new List<string>();
            int fechados = 0;
            foreach (var nome in fechar)
            {
                if (Regras.IntocaveisJogo.Contains(nome, StringComparer.OrdinalIgnoreCase) || nome.Equals(App.Config.Get("mj.jogo", ""), StringComparison.OrdinalIgnoreCase)) continue;   // nunca fecha jogo/anticheat
                foreach (var p in Process.GetProcessesByName(nome))
                {
                    try
                    {
                        string cam = null; try { cam = p.MainModule.FileName; } catch { }
                        if (cam != null && !reabrir.Contains(cam) && p.MainWindowHandle != IntPtr.Zero) reabrir.Add(cam);
                        if (!p.CloseMainWindow() || !p.WaitForExit(4000)) { if (!p.HasExited) p.Kill(); }
                        fechados++;
                    }
                    catch { }
                }
            }
            App.Config.Set("mj.reabrir", string.Join("|", reabrir));
            App.Config.Set("mj.ativo", "1");
            log.Add(fechados + " processo(s) fechados.");
            App.Log("Modo Jogo ativado: " + string.Join(" ", log));
            return string.Join(" ", log);
        }

        public static List<string> Desativar()
        {
            string ant = App.Config.Get("mj.energiaAnterior", "");
            if (ant != "") { Otimizacoes.AtivarPlano(ant); App.Config.Del("mj.energiaAnterior"); }
            var reabrir = App.Config.Get("mj.reabrir", "").Split(new[] { '|' }, StringSplitOptions.RemoveEmptyEntries).ToList();
            App.Config.Del("mj.reabrir");
            App.Config.Set("mj.ativo", "0");
            App.Log("Modo Jogo desativado");
            return reabrir;
        }
    }
}
