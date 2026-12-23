# Compila o Otimizador com o compilador C# que já vem no Windows (.NET Framework 4.x).
# Gera: Otimizador.exe (pede administrador ao abrir) e bin\Otimizador-teste.exe (sem pedir, só para testes).
$ErrorActionPreference = 'Stop'
$raiz = $PSScriptRoot
$csc = "$env:windir\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
$fontes = Get-ChildItem "$raiz\src\*.cs" | ForEach-Object { $_.FullName }
$refs = '/r:System.dll', '/r:System.Core.dll', '/r:System.Drawing.dll', '/r:System.Windows.Forms.dll', '/r:System.Management.dll', '/r:Microsoft.CSharp.dll'
New-Item -ItemType Directory -Force "$raiz\bin" | Out-Null

foreach ($alvo in @(@{ Nivel = 'requireAdministrator'; Saida = "$raiz\Otimizador.exe" }, @{ Nivel = 'asInvoker'; Saida = "$raiz\bin\Otimizador-teste.exe" })) {
    $man = "$raiz\bin\app-$($alvo.Nivel).manifest"
    (Get-Content "$raiz\src\app.manifest" -Raw).Replace('NIVEL', $alvo.Nivel) | Set-Content $man -Encoding UTF8
    & $csc /nologo /target:winexe /optimize+ /platform:anycpu /codepage:65001 "/win32manifest:$man" "/out:$($alvo.Saida)" $refs $fontes
    if ($LASTEXITCODE -ne 0) { throw "Falha ao compilar $($alvo.Saida)" }
}
Get-Item "$raiz\Otimizador.exe", "$raiz\bin\Otimizador-teste.exe" | Select-Object Name, @{ n = 'KB'; e = { [math]::Round($_.Length / 1KB) } }
