# Compila o Otimizador com o compilador C# que já vem no Windows (.NET Framework 4.x).
# Gera:
#   Otimizador.exe                 (pede administrador ao abrir)
#   bin\Otimizador-teste.exe       (sem pedir, só para testes)
#   dist\Otimizador-Setup.exe      (instalador, para quem ainda não tem o programa)
#   dist\Otimizador.exe + dist\atualizacao.txt  (o que se publica para atualizar quem já tem)
$ErrorActionPreference = 'Stop'
$raiz = $PSScriptRoot
$csc = "$env:windir\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
$chave = "$env:USERPROFILE\.otimizador\chave-privada.xml"   # fora do projeto: nunca vai para o Git
$publica = "$raiz\src\ChavePublica.cs"
New-Item -ItemType Directory -Force "$raiz\bin", "$raiz\dist" | Out-Null

function New-Rsa { $r = New-Object System.Security.Cryptography.RSACryptoServiceProvider 3072, (New-Object System.Security.Cryptography.CspParameters 24); $r.PersistKeyInCsp = $false; $r }

# Primeira compilação: cria o par de chaves que assina as atualizações.
if (-not (Test-Path $publica)) {
    $rsa = New-Rsa
    if (Test-Path $chave) { $rsa.FromXmlString((Get-Content $chave -Raw)) }
    else {
        New-Item -ItemType Directory -Force (Split-Path $chave) | Out-Null
        Set-Content $chave $rsa.ToXmlString($true) -Encoding ASCII
        Write-Host "Chave de publicação criada em $chave  (FAÇA UMA CÓPIA: sem ela não dá para publicar atualizações)"
    }
    Set-Content $publica "namespace Otimizador { static class ChavePublica { public const string Xml = `"$($rsa.ToXmlString($false))`"; } }" -Encoding UTF8
}

$fontes = Get-ChildItem "$raiz\src\*.cs" | ForEach-Object { $_.FullName }
$refs = '/r:System.dll', '/r:System.Core.dll', '/r:System.Drawing.dll', '/r:System.Windows.Forms.dll', '/r:System.Management.dll', '/r:Microsoft.CSharp.dll'

function Build-Exe($nivel, $saida, $codigo, $extra) {
    $man = "$raiz\bin\app-$nivel.manifest"
    (Get-Content "$raiz\src\app.manifest" -Raw).Replace('NIVEL', $nivel) | Set-Content $man -Encoding UTF8
    & $csc /nologo /target:winexe /optimize+ /platform:anycpu /codepage:65001 "/win32manifest:$man" "/out:$saida" $refs $extra $codigo
    if ($LASTEXITCODE -ne 0) { throw "Falha ao compilar $saida" }
}

Build-Exe 'requireAdministrator' "$raiz\Otimizador.exe" $fontes @()
Build-Exe 'asInvoker' "$raiz\bin\Otimizador-teste.exe" $fontes @()
Build-Exe 'asInvoker' "$raiz\dist\Otimizador-Setup.exe" @("$raiz\instalador\Setup.cs", "$raiz\src\Versao.cs") @("/resource:$raiz\Otimizador.exe,Otimizador.exe")
Copy-Item "$raiz\Otimizador.exe" "$raiz\dist\Otimizador.exe" -Force

$versao = [regex]::Match((Get-Content "$raiz\src\Versao.cs" -Raw), 'Atual = "([\d.]+)"').Groups[1].Value
if (Test-Path $chave) {
    $rsa = New-Rsa; $rsa.FromXmlString((Get-Content $chave -Raw))
    $ass = [Convert]::ToBase64String($rsa.SignData([IO.File]::ReadAllBytes("$raiz\dist\Otimizador.exe"), 'SHA256'))
    Copy-Item "$raiz\regras\regras.txt" "$raiz\dist\regras.txt" -Force
    Set-Content "$raiz\dist\regras.sig" ([Convert]::ToBase64String($rsa.SignData([IO.File]::ReadAllBytes("$raiz\dist\regras.txt"), 'SHA256'))) -Encoding ASCII
    Set-Content "$raiz\dist\atualizacao.txt" "versao=$versao", "arquivo=Otimizador.exe", "assinatura=$ass" -Encoding ASCII
} else {
    Remove-Item "$raiz\dist\atualizacao.txt" -ErrorAction SilentlyContinue
    Write-Warning "Chave privada não encontrada: compilado, mas sem atualizacao.txt (não dá para publicar deste PC)."
}

Write-Host "Versão $versao"
Get-Item "$raiz\Otimizador.exe", "$raiz\dist\*" | Select-Object Name, @{ n = 'KB'; e = { [math]::Round($_.Length / 1KB) } }
