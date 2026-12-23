// Número da versão: mude AQUI antes de publicar uma atualização (o build.ps1 lê este arquivo).
[assembly: System.Reflection.AssemblyVersion(Otimizador.Versao.Atual + ".0")]
[assembly: System.Reflection.AssemblyFileVersion(Otimizador.Versao.Atual + ".0")]

namespace Otimizador
{
    static class Versao
    {
        public const string Atual = "1.2.0";

        // Onde o app procura atualizações. Vazio = atualização desligada.
        // Com GitHub: "https://github.com/USUARIO/REPOSITORIO/releases/latest/download/"
        public static string UrlBase = "https://raw.githubusercontent.com/50nnyc/Otimizador/atualizacoes/";

        public const string ChaveDesinstalar = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\Otimizador";
    }
}
