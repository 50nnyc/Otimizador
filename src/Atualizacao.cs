using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Windows.Forms;
using Microsoft.Win32;

namespace Otimizador
{
    class InfoAtualizacao { public Version Nova; public string Arquivo; public byte[] Assinatura; }

    // ---------------- Atualização pela internet ----------------
    // O app roda como administrador, então só aceita um .exe assinado com a chave de quem publica
    // (a parte pública está em ChavePublica.cs; a privada fica fora do projeto).
    static class Atualizacao
    {
        public static bool Configurada { get { return Versao.UrlBase != ""; } }

        public static byte[] Baixar(string nome)
        {
            ServicePointManager.SecurityProtocol |= (SecurityProtocolType)3072;   // TLS 1.2
            using (var w = new WebClient())
            {
                w.Headers[HttpRequestHeader.UserAgent] = "Otimizador";
                return w.DownloadData(new Uri(new Uri(Versao.UrlBase), nome));
            }
        }

        public static InfoAtualizacao Consultar()
        {
            var d = Encoding.UTF8.GetString(Baixar("atualizacao.txt")).Trim('\uFEFF').Split('\n')
                .Select(l => l.Trim().Split(new[] { '=' }, 2)).Where(p => p.Length == 2).ToDictionary(p => p[0], p => p[1]);
            string arquivo = Path.GetFileName(d["arquivo"]);
            return new InfoAtualizacao { Nova = new Version(d["versao"]), Arquivo = arquivo, Assinatura = Convert.FromBase64String(d["assinatura"]) };
        }

        public static bool AssinaturaValida(byte[] dados, byte[] assinatura)
        {
            using (var rsa = new RSACryptoServiceProvider(new CspParameters(24)))
            {
                rsa.PersistKeyInCsp = false;
                rsa.FromXmlString(ChavePublica.Xml);
                return rsa.VerifyData(dados, "SHA256", assinatura);
            }
        }

        public static string Instalar(InfoAtualizacao info) { return Instalar(info, Application.ExecutablePath); }

        // Devolve null se trocou o programa, ou o motivo da falha.
        public static string Instalar(InfoAtualizacao info, string alvo)
        {
            byte[] dados = Baixar(info.Arquivo);
            if (!AssinaturaValida(dados, info.Assinatura)) return "O arquivo baixado não tem a assinatura de quem publica o Otimizador. Atualização recusada.";
            string novo = alvo + ".new", velho = alvo + ".old";
            File.WriteAllBytes(novo, dados);
            var v = FileVersionInfo.GetVersionInfo(novo);
            var versao = new Version(v.FileMajorPart, v.FileMinorPart, v.FileBuildPart);
            // Impede que uma versão antiga (também assinada) seja oferecida como se fosse nova.
            if (versao != new Version(info.Nova.Major, info.Nova.Minor, info.Nova.Build) || versao <= new Version(FileVersionInfo.GetVersionInfo(alvo).FileVersion).Cortar())
            {
                File.Delete(novo);
                return "O arquivo baixado não é a versão anunciada. Atualização recusada.";
            }
            if (File.Exists(velho)) File.Delete(velho);
            File.Move(alvo, velho);   // o Windows deixa renomear um programa aberto
            try { File.Move(novo, alvo); }
            catch { File.Move(velho, alvo); throw; }
            using (var k = Registry.CurrentUser.OpenSubKey(Versao.ChaveDesinstalar, true)) if (k != null) k.SetValue("DisplayVersion", versao.ToString(3));
            App.Log("Atualizado para " + versao.ToString(3));
            return null;
        }

        static Version Cortar(this Version v) { return new Version(v.Major, v.Minor, v.Build); }

        public static void LimparSobras()
        {
            foreach (var f in new[] { Application.ExecutablePath + ".old", Application.ExecutablePath + ".new" })
                try { if (File.Exists(f)) File.Delete(f); } catch { }
        }

        public static string AutoTeste()
        {
            bool aceitou = AssinaturaValida(new byte[] { 1, 2, 3 }, new byte[384]);
            return "assinatura falsa " + (aceitou ? "ACEITA (ERRADO)" : "recusada (correto)") + ", endereço " + (Configurada ? Versao.UrlBase : "não configurado");
        }
    }
}
