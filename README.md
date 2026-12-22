# Brisa

Navegador leve e de código aberto para **Windows** e **macOS**, com abas na lateral, perfis e bloqueador
de anúncios. Não tem conta nem telemetria.

Cada sistema tem um aplicativo próprio, que usa o motor de páginas que já vem nele: o do Edge no Windows
e o do Safari no macOS.

**[Baixar o Brisa](https://github.com/JoaoPe22/Brisa/releases)** · [Guia do Windows](Windows/README.md) · [Guia do macOS](Mac/README.md)

## O que ele faz

- **Abas** na barra lateral, com fixadas, abas recentes e suspensão das que estão paradas
- **Perfis** com cor, ícone e, se quiser, logins próprios
- **Dividir tela**: duas páginas lado a lado
- **Janela rápida** para links abertos por outros aplicativos
- **Barra de comandos** para pesquisar e achar abas e páginas do histórico
- **Bloqueador** de anúncios e rastreadores, com EasyList e EasyPrivacy
- **Extensões** da Chrome Web Store, de um arquivo `.zip`/`.crx` ou de uma pasta (no Mac, a partir do macOS 15.4)
- **Navegação anônima**, que não é salva
- **Importar links** e exportar abas em Markdown
- **Atualizações automáticas**, com assinatura conferida antes de instalar

## Instalar

As versões prontas ficam em [Releases](https://github.com/JoaoPe22/Brisa/releases). A release “Listas de
atualização” é só para uso do aplicativo.

| Sistema | Requisito | Arquivo |
|---|---|---|
| Windows | Windows 10 ou 11, de 64 bits | `BrisaInstalador.exe`, em “Brisa … para Windows” |
| macOS | macOS 14 ou mais novo, Intel ou Apple Silicon | `Brisa.zip`, em “Brisa … para Mac” |
| Linux | Não há versão | |

O Brisa ainda não tem certificado pago da Microsoft nem da Apple. Por isso, o sistema pede uma confirmação
na primeira vez:

- **Windows:** clique em **Mais informações > Executar assim mesmo**.
- **macOS:** extraia o `.zip`, mova o Brisa para **Aplicativos** e tente abri-lo. Depois, vá em **Ajustes do
  Sistema > Privacidade e Segurança** e clique em **Abrir Mesmo Assim**.

## Rodar pelo código

Primeiro, baixe o projeto:

```bash
git clone https://github.com/JoaoPe22/Brisa.git
```

```bash
cd Brisa
```

### Windows

Você precisa do **Windows 10 ou 11** e do [SDK do .NET 10](https://dotnet.microsoft.com/download).

```powershell
cd Windows
```

```powershell
dotnet run
```

Na primeira vez, o .NET baixa as bibliotecas sozinho. Se preferir o **Visual Studio 2026**, instale
“Desenvolvimento para desktop com .NET”, abra `Windows/Brisa.csproj` e use F5.

Para gerar o instalador, veja o [guia do Windows](Windows/README.md#gerar-o-instalador).

### macOS

Você precisa do **macOS 14 ou mais novo** e das ferramentas da Apple com o SDK do macOS 26:

```bash
xcode-select --install
```

Depois, compile e abra:

```bash
cd Mac
```

```bash
bash build.sh
```

```bash
open build/Brisa.app
```

Se preferir o **Xcode 26 ou mais novo**, abra `Mac/Brisa.xcodeproj` e use ⌘R.

Outras opções do `build.sh`:

- `--install` também copia o Brisa para Aplicativos, no lugar do que estiver lá.
- `--universal` compila para Intel e Apple Silicon, e precisa do Xcode completo.

## Tecnologias

| | Windows | macOS |
|---|---|---|
| **Linguagem** | C# | Swift |
| **Plataforma** | .NET 10 | macOS 14 ou mais novo |
| **Interface** | WPF (XAML) | SwiftUI e AppKit |
| **Motor das páginas** | WebView2 (Chromium) | WebKit (`WKWebView`) |
| **Atualizações** | NetSparkle | Sparkle |
| **Pacotes** | NuGet | Swift Package Manager |
| **Empacotamento** | Inno Setup | `build.sh` |

### Bibliotecas

| Biblioteca | Versão | Para que serve |
|---|---|---|
| [Microsoft.Web.WebView2](https://www.nuget.org/packages/Microsoft.Web.WebView2) | 1.0.4402.50 | Mostrar as páginas no Windows |
| [NetSparkle](https://github.com/netsparkleupdater/netsparkle) | 3.1.0 | Atualizar o Brisa no Windows |
| [Sparkle](https://sparkle-project.org) | 2.11.0 | Atualizar o Brisa no macOS |

O bloqueador usa as listas [EasyList e EasyPrivacy](https://easylist.to), que o aplicativo baixa e que não
fazem parte deste código.

### Ferramentas

- **Visual Studio** ou o SDK do .NET, para o Windows
- **Xcode** ou as ferramentas de linha de comando da Apple, para o macOS
- **[Inno Setup 6.7](https://jrsoftware.org/isinfo.php)**, para o instalador do Windows
- **GitHub Actions**, para compilar, assinar as atualizações e publicar
- **[Claude Code](https://claude.com/claude-code)**, da Anthropic, como assistente de programação

## Pastas

| Caminho | O que tem |
|---|---|
| [`Windows/`](Windows) | Aplicativo para Windows e o instalador |
| [`Mac/`](Mac) | Aplicativo para macOS |
| [`.github/workflows/publicar.yml`](.github/workflows/publicar.yml) | Compilação e publicação automáticas |

## Publicar uma versão

Cada envio para a `main` compila e publica, **sem pedir aprovação**, o aplicativo que mudou. Quem já usa o
Brisa recebe o aviso da versão nova. O [guia do macOS](Mac/README.md#atualizações) explica o fluxo e a chave
que assina as atualizações dos dois sistemas.

## Privacidade

Abas, histórico e logins ficam no seu computador. O Brisa só acessa por conta própria o GitHub, o easylist.to,
o buscador escolhido e, ao instalar uma extensão da loja, a Chrome Web Store.

No Windows, o WebView2 também envia dados à Microsoft, como os usados pelo SmartScreen para avisar de sites
perigosos.

Os detalhes, e como apagar tudo, estão nos guias do [Windows](Windows/README.md#privacidade) e do
[macOS](Mac/README.md#privacidade).

## Problemas e sugestões

Conte em [Issues](https://github.com/JoaoPe22/Brisa/issues) qual é o seu sistema, a versão do Brisa e o que
aconteceu.

## Licença

Copyright 2026 JoaoPe22. O código do Brisa é aberto, sob a [Apache License 2.0](LICENSE): você pode usar,
mudar e distribuir, mantendo o aviso de autoria. As bibliotecas de terceiros seguem as licenças delas.
