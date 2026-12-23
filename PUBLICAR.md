# Como publicar uma atualização

1. Mude o número em `src\Versao.cs` (ex.: 1.1.0 -> 1.2.0).
2. Rode `.\publicar.ps1`.

Quem já tem o programa recebe o aviso ao abrir (o GitHub pode levar alguns minutos para mostrar a versão nova).

Instalador para quem ainda não tem:
https://raw.githubusercontent.com/50nnyc/Otimizador/atualizacoes/Otimizador-Setup.exe

A chave que assina fica em `%USERPROFILE%\.otimizador\chave-privada.xml`. Faça uma cópia e não a envie a ninguém.

## Acrescentar uma ameaça nova, sem lançar versão

Edite `regras\regras.txt`, mude a `data` para hoje e rode `.\publicar.ps1`. Quem já tem o programa baixa a lista na próxima verificação.
