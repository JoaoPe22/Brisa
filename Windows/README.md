# Brisa para Windows

A mesma ideia do Brisa para Mac, em C# + WPF. As páginas são mostradas pelo **WebView2**, o motor do
Edge (Chromium), que já vem no Windows 10 e 11.

## Requisitos

- Windows 10 ou 11
- [SDK do .NET 10](https://dotnet.microsoft.com/download), ou o Visual Studio 2026 com “Desenvolvimento para desktop com .NET”

## Abrir e rodar

No Visual Studio, abra `Brisa.csproj` e rode com F5. Na primeira vez ele baixa o pacote do WebView2.

Pelo terminal, nesta pasta:

```powershell
dotnet run
```

Na versão de depuração, o Brisa confere ao abrir a regra que separa endereço de pesquisa e para se
ela estiver errada.

## Gerar o .exe

```powershell
dotnet publish -c Release -r win-x64 --self-contained -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true
```

O arquivo sai em `bin\Release\net10.0-windows\win-x64\publish\Brisa.exe` e roda sem instalar nada,
porque leva o .NET junto. Para PCs com processador ARM, troque `win-x64` por `win-arm64`.

## O que já tem

- Abas na barra lateral, carregadas só quando abertas; as escondidas pedem ao motor para gastar menos memória
- Barra de endereço com a mesma regra do Mac para decidir entre endereço e pesquisa (Google)
- Perfis com cor própria; os perfis novos têm logins e cookies separados
- Pop-ups e links em nova janela abrem como aba ao lado
- Sessão salva e restaurada
- Busca na página, impressão, zoom, downloads e inspetor vêm do próprio WebView2 (Ctrl+F, Ctrl+P, Ctrl+roda, F12)

## Atalhos

| Ação | Atalho |
|---|---|
| Nova aba | Ctrl+T |
| Fechar / reabrir aba | Ctrl+W ou botão do meio / Ctrl+Shift+T |
| Próxima aba / aba anterior | Ctrl+Tab / Ctrl+Shift+Tab |
| Ir para endereço | Ctrl+L |
| Voltar / avançar | Alt+← / Alt+→ |
| Recarregar | F5 |

## Ainda falta, em relação ao Mac

Bloqueador (EasyList), atualizações automáticas, ícone, ajustes (inclusive escolher o buscador),
navegação anônima, abas fixadas, dividir tela, janela rápida, histórico e importar links.

## Dados

Ficam em `%LOCALAPPDATA%\Brisa`: as abas em `sessao.json` e os cookies e logins em `WebView2`.
Feche o Brisa antes de abrir outro: os dois usariam os mesmos dados.
