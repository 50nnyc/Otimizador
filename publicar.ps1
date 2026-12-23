# Publica a versao atual: compila, assina e envia os arquivos para o ramo "atualizacoes" do GitHub,
# que e de onde os programas instalados baixam as novidades. O ramo guarda so a ultima versao.
$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot
$git = (Get-Command git -ErrorAction SilentlyContinue).Source
if (-not $git) { $git = (Get-ChildItem "$env:LOCALAPPDATA\GitHubDesktop\app-*\resources\app\git\cmd\git.exe" | Sort-Object LastWriteTime | Select-Object -Last 1).FullName }
if (-not $git) { throw 'Git nao encontrado (instale o GitHub Desktop).' }

function Invoke-Git { $r = & $git @args; if ($LASTEXITCODE -ne 0) { throw "git $($args[0]) falhou" }; $r }

& "$PSScriptRoot\build.ps1"
if (-not (Test-Path dist\atualizacao.txt)) { throw 'Sem atualizacao.txt: a chave privada nao esta neste PC.' }
$versao = [regex]::Match((Get-Content src\Versao.cs -Raw), 'Atual = "([\d.]+)"').Groups[1].Value

# Monta o ramo de publicacao sem trocar o ramo em que voce esta trabalhando.
$env:GIT_INDEX_FILE = "$PSScriptRoot\bin\indice-publicacao"
try {
    Remove-Item $env:GIT_INDEX_FILE -ErrorAction SilentlyContinue
    foreach ($nome in 'Otimizador.exe', 'Otimizador-Setup.exe', 'atualizacao.txt', 'regras.txt', 'regras.sig') {
        $hash = Invoke-Git hash-object -w --no-filters "dist\$nome"
        Invoke-Git update-index --add --cacheinfo "100644,$hash,$nome"
    }
    $arvore = Invoke-Git write-tree
    $commit = Invoke-Git commit-tree $arvore -m "Publicacao $versao"
    Invoke-Git update-ref refs/heads/atualizacoes $commit
}
finally { Remove-Item Env:\GIT_INDEX_FILE }

Invoke-Git push --force origin atualizacoes
Write-Host "Versao $versao publicada."
