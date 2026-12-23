# Como publicar uma atualização

1. Mude o número em `src\Versao.cs` (ex.: 1.1.0 -> 1.2.0).
2. Rode `.\build.ps1`.
3. No GitHub, crie um Release e anexe os três arquivos da pasta `dist\`.

Quem já tem o programa recebe o aviso ao abrir. Quem ainda não tem usa o `Otimizador-Setup.exe`.

- O endereço fica em `UrlBase`, em `src\Versao.cs`. O repositório precisa ser público para os PCs baixarem.
- A chave que assina fica em `%USERPROFILE%\.otimizador\chave-privada.xml`. Faça uma cópia e não a envie a ninguém.
