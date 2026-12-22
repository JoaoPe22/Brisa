# Brisa para Windows

A mesma ideia do Brisa para Mac, em C# + WPF. As páginas são mostradas pelo **WebView2**, o motor do
Edge (Chromium), que já vem no Windows 10 e 11.

## Requisitos

- Windows 10 ou 11
- [SDK do .NET 10](https://dotnet.microsoft.com/download), ou o Visual Studio 2026 com “Desenvolvimento para desktop com .NET”

## Abrir e rodar

No Visual Studio, abra `Brisa.csproj` e rode com F5. Na primeira vez ele baixa os
pacotes do WebView2 e do NetSparkle.

Pelo terminal, nesta pasta:

```powershell
dotnet run
```

Na versão de depuração, o Brisa confere ao abrir as regras que separam endereço de pesquisa e que
leem as listas do bloqueador, e para se uma delas estiver errada.

Para testar sem mexer nas suas abas e logins, aponte os dados para outra pasta:

```powershell
$env:BRISA_DADOS = "$env:TEMP\brisa-teste"; dotnet run
```

## Gerar o instalador

Com o [Inno Setup 6.7](https://jrsoftware.org/isdl.php) instalado, nesta pasta:

```powershell
dotnet publish -c Release -r win-x64 --self-contained -p:PublishSingleFile=true
```

Depois, abra o `instalador.iss` no Inno Setup e clique em **Compile**. O `BrisaInstalador.exe` sai nesta
pasta e põe o Brisa em `Arquivos de Programas`, com atalho no menu Iniciar.

O instalador ainda não tem assinatura de desenvolvedor. Por isso, o Windows avisa que não o reconhece:
clique em **Mais informações > Executar assim mesmo**.

## O que já tem

- **Abas** na barra lateral ou no topo, com fixadas em grade ou lista, arrastar para reordenar, abas recentes com miniaturas (Ctrl+Tab) e suspensão das paradas
- **Dividir tela**: arraste uma aba e solte sobre outra, ou use Ctrl+Shift+=
- **Perfis** com cor, ícone e, se quiser, logins próprios; navegação anônima, que não é salva
- **Janela rápida** para links de outros apps, com opção de levar a página para o perfil
- **Barra de comandos** com histórico e abas abertas, usando Google ou DuckDuckGo
- **Bloqueador** com EasyList e EasyPrivacy, que o escudo desliga por site
- **Extensões** da Chrome Web Store, de um arquivo `.zip`/`.crx` ou de uma pasta
- **Busca na página**, histórico, downloads na lista de abas, impressão, zoom, inspetor e código-fonte
- **Modo foco**, tela cheia, tema claro ou escuro e janela na cor do perfil
- **Importar links**, exportar abas em Markdown e limpar os dados de um perfil
- **Navegador padrão**, em **Ajustes > Geral**
- **Atualizações automáticas** pelo GitHub

## Atalhos

O menu **⋯** (Alt+F) mostra todos os comandos, e **Ajustes** tem a lista completa.

| Ação | Atalho |
|---|---|
| Nova aba | Ctrl+T ou Ctrl+N |
| Fechar / reabrir aba | Ctrl+W, Ctrl+F4 ou botão do meio / Ctrl+Shift+T |
| Fechar abas não fixadas | Ctrl+Shift+K |
| Fixar ou desafixar aba | Ctrl+D |
| Dividir tela / desfazer | Ctrl+Shift+= |
| Próxima aba | Ctrl+Alt+↓, Ctrl+PgDn ou Ctrl+Shift+] |
| Aba anterior | Ctrl+Alt+↑, Ctrl+PgUp ou Ctrl+Shift+[ |
| Abas recentes (segure Ctrl) | Ctrl+Tab / Ctrl+Shift+Tab |
| Aba 1 a 8 / última | Ctrl+1 a Ctrl+8 / Ctrl+9 |
| Abrir link em segundo plano / em nova aba | Ctrl+clique / Ctrl+Shift+clique |
| Próximo perfil / perfil anterior | Ctrl+Alt+→ / Ctrl+Alt+← |
| Perfil 1 a 9 | Alt+1 a Alt+9 |
| Navegação anônima | Ctrl+Shift+N |
| Nova janela rápida | Ctrl+Alt+N |
| Abrir link em janela rápida | Ctrl+Alt+clique |
| Levar a página para o perfil | Ctrl+O |
| Ir para endereço | Ctrl+L, Alt+D ou F6 |
| Voltar / avançar | Alt+← ou Ctrl+[ / Alt+→ ou Ctrl+] |
| Recarregar / sem cache | F5 ou Ctrl+R / Ctrl+F5 ou Ctrl+Shift+R |
| Parar de carregar | Ctrl+. |
| Histórico | Ctrl+H |
| Pasta Downloads | Ctrl+J |
| Buscar na página | Ctrl+F |
| Buscar próximo / anterior | F3 ou Ctrl+G / Shift+F3 ou Ctrl+Shift+G |
| Ir para a seleção | Ctrl+Alt+J |
| Copiar endereço | Ctrl+Shift+C |
| Copiar endereço como Markdown | Ctrl+Alt+Shift+C |
| Copiar endereço como citação | Ctrl+Alt+Shift+Q |
| Colar sem formatação | Ctrl+Shift+V |
| Copiar imagem da página | Ctrl+Shift+2 |
| Salvar página | Ctrl+Shift+S |
| Imprimir | Ctrl+P |
| Ampliar / reduzir / original | Ctrl+= / Ctrl+- / Ctrl+0 |
| Modo foco (esconde as abas) | Ctrl+S |
| Barra de navegação | Ctrl+Shift+D |
| Tela cheia | F11 |
| Fechar janela | Ctrl+Shift+W |
| Menu do Brisa | Alt+F |
| Ajustes | Ctrl+, |
| Inspetor / console | F12 ou Ctrl+Shift+I / Ctrl+Shift+J |
| Código-fonte | Ctrl+U |

Nos atalhos com Ctrl+Alt, vale o Alt **da esquerda**: o da direita é o AltGr, que digita símbolos em
teclados como o ABNT2.

## Atualizações automáticas

Uma vez por dia o Brisa procura versões novas no GitHub, mostra as novidades e, com um clique, baixa e
abre o instalador, que pede permissão de administrador, troca o Brisa e o abre de novo com as mesmas
abas. Em **Ajustes > Geral** dá para desligar a procura ou procurar na hora.

Publicar é só enviar para a `main`: o [README do Mac](../Mac/README.md#atualizações) explica o fluxo e
como criar a chave, que é a mesma do Mac. Quem confere a assinatura aqui é o
[NetSparkle](https://github.com/netsparkleupdater/netsparkle), com o endereço e a chave pública do `Brisa.csproj`.

Na versão de depuração, as atualizações ficam desligadas.

## Privacidade

O Brisa não tem conta nem telemetria: abas, histórico e logins ficam neste PC. Em instalações novas, o
histórico é apagado depois de um ano sem visita, prazo que muda em **Ajustes > Privacidade**.

As páginas são abertas pelo WebView2, da **Microsoft**, que recebe:

- pelo **Microsoft Defender SmartScreen**, que avisa de sites e downloads perigosos, informações de quem usa, como endereços de sites e dados dos arquivos baixados;
- **dados de diagnóstico** do WebView2, conforme a escolha nas Configurações do Windows, em **Privacidade e segurança > Diagnóstico e comentários**.

O que a Microsoft faz com eles está na [Política de Privacidade](https://aka.ms/privacy) dela.

Por conta própria, o Brisa só fala com quatro lugares, e cada um vê o endereço IP de quem usa:

- **o GitHub**, uma vez por dia, para saber se há versão nova (dá para desligar em **Ajustes > Geral**);
- **easylist.to**, uma vez por semana, para baixar as listas do bloqueador;
- **o buscador escolhido** (Google, se ninguém mudar), quando a pessoa pesquisa pela barra;
- **clients2.google.com**, da Chrome Web Store, quando a pessoa instala uma extensão da loja.

Para apagar tudo, desinstale o Brisa nas Configurações do Windows e apague a pasta `%LOCALAPPDATA%\Brisa`.

## Diferenças em relação ao Mac

- Extensões que só reagem ao clique no ícone, sem abrir uma janelinha, não respondem: o WebView2 não oferece isso.
- “Inspecionar elemento” fica no botão direito da página, sem atalho.
- O destaque da aba escolhida não desliza de uma para a outra.

## Dados

Ficam em `%LOCALAPPDATA%\Brisa`:

| Arquivo ou pasta | O que guarda |
|---|---|
| `sessao.json` | Perfis e abas |
| `ajustes.json` | Ajustes |
| `historico*.json` | Histórico, um arquivo por conjunto de logins |
| `extensoes.json`, `Extensoes` | Extensões instaladas |
| `Listas` | Listas do bloqueador |
| `WebView2` | Cookies, logins e cache |

Só um Brisa roda por vez: abrir outro, ou clicar em um link de outro app, usa o que já está aberto.

## Licença

Copyright 2026 JoaoPe22. O código do Brisa é aberto, sob a [Apache License 2.0](../LICENSE): você pode
usar, mudar e distribuir, mantendo o aviso de autoria. As bibliotecas de terceiros seguem as licenças delas.
