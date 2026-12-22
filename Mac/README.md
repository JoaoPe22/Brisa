# Brisa

Navegador leve para macOS, em Swift + WKWebView (o motor do Safari). Roda em Intel e Apple Silicon.

A versão para Windows, em C# + WebView2, está em [`Windows/`](../Windows/README.md).

## Requisitos

- macOS 14 ou mais novo
- Pelo Terminal: ferramentas da Apple com o SDK do macOS 26 (`xcode-select --install`)
- Pelo Xcode: versão 26 ou mais nova

O Liquid Glass aparece no macOS 26; no 14 e no 15, a interface usa o material translúcido comum.

## Abrir no Xcode

Abra `Mac/Brisa.xcodeproj` e rode com ⌘R. Arquivos novos em `Sources/Brisa` entram no projeto sozinhos.
Na primeira vez, o Xcode baixa o Sparkle, que cuida das atualizações.
Feche antes qualquer outro Brisa aberto: os dois usam os mesmos dados.

## Compilar pelo Terminal

```bash
cd Mac
bash build.sh            # gera build/Brisa.app
open build/Brisa.app

bash build.sh --install  # também copia para /Applications
bash build.sh --universal  # para Intel e Apple Silicon (precisa do Xcode completo)
```

## Atualizações

Quem tem o Brisa recebe as versões novas sozinho, no Mac (pelo [Sparkle](https://sparkle-project.org)) e
no Windows (pelo [NetSparkle](https://github.com/netsparkleupdater/netsparkle)): uma vez por dia ele
procura, mostra as novidades e instala com um clique. Cada versão é assinada com uma chave que só você
tem; sem essa assinatura, o Brisa recusa a atualização.

**A cada versão**, envie as mudanças para a `main`. O GitHub (`.github/workflows/publicar.yml`):

1. vê se mudou algo no Mac (em `Mac`: `Sources`, `Info.plist`, `Package.swift`, `AppIcon.icns` e `build.sh`) ou no Windows (`Windows`, menos os `.md`);
2. compila só o que mudou e espera a sua aprovação em **Actions > Review deployments**;
3. assina, publica em [Releases](https://github.com/JoaoPe22/Brisa/releases) e avisa quem já usa. Enquanto uma versão espera, as próximas ficam na fila.

- As **novidades** mostradas a quem atualiza são as mensagens dos commits.
- O **último número da versão** sobe sozinho. Para uma mudança grande, suba o do meio no `Mac/Info.plist` ou no `Windows/Brisa.csproj`.
- **Não apague** a release `atualizacoes`: é nela que os aplicativos consultam a versão mais nova.

**Uma vez só**, para criar a chave, em um PC com Windows e o SDK do .NET 10:

1. Crie a chave:

   ```powershell
   dotnet tool install --global NetSparkleUpdater.Tools.AppCastGenerator
   ```

   ```powershell
   netsparkle-generate-appcast --generate-keys
   ```

2. Copie a chave **privada**, sem mostrá-la na tela:

   ```powershell
   Get-Content "$env:LOCALAPPDATA\netsparkle\NetSparkle_Ed25519.priv" | Set-Clipboard
   ```

3. No GitHub, em **Settings > Environments**, crie `publicacao`, com você em **Required reviewers** e só a
   branch `main`. Nele, crie o segredo `CHAVE_ATUALIZACOES` e cole.
4. Guarde outra cópia em um gerenciador de senhas: **sem ela, ninguém recebe versões novas**, e uma chave
   nova não é aceita por quem já tem o Brisa.
5. Ponha a chave **pública** (`NetSparkle_Ed25519.pub`, na mesma pasta) no `SUPublicEDKey` do `Mac/Info.plist`
   e em `ChaveAtualizacoes` do `Windows/Brisa.csproj`. Ela não é secreta.

Se a chave vazar, não há como trocá-la nos aplicativos já instalados. Quem tiver a chave e o acesso ao
repositório pode mandar versões falsas a todos: use a verificação em duas etapas no GitHub. Se acontecer,
tire do ar a release `atualizacoes` e avise quem usa o Brisa para baixar uma versão nova à mão.

Quem tem uma versão anterior à primeira com atualizações precisa baixar esta uma vez, à mão. Como o Brisa
não tem certificado pago da Apple nem da Microsoft, o sistema pede uma confirmação ao abri-lo pela primeira
vez. Em **Ajustes > Geral** a pessoa pode desligar a procura automática ou procurar na hora.

## Importar links

Use **Arquivo > Importar links…** e escolha um arquivo com endereços: texto, HTML ou favoritos
exportados de outro navegador. Os links entram no perfil “Importado”, e repetir a importação não
duplica nada.

## Janela rápida

Como o Little Arc: uma página só, fora das abas. Links clicados em outros apps abrem nela (dá para
desligar em **Ajustes > Geral**). Fechar descarta a página; ⌘O a transforma em aba do perfil.

## Dividir tela

Duas abas lado a lado, como no Arc. Arraste uma aba e solte sobre outra: as duas se juntam.
Soltar no começo da outra (a linha azul aparece em cima) só muda a ordem. Para desfazer, arraste uma das metades para fora do par (um
espaço vazio da lista ou outra aba). Também dá pelo menu **Abas > Dividir tela** (⌃⇧=), que põe ao
lado a última aba usada, ou pelo clique direito em uma aba. Na lista, o par aparece numa linha só,
com moldura na cor do perfil; clicar em qualquer metade abre as duas. A página com a borda colorida recebe
o teclado: clique na outra para trocar. Arraste o espaço entre elas para mudar a proporção.

## Atalhos

São os do Arc, para o que o Brisa também faz.

| Ação | Atalho |
|---|---|
| Nova aba | ⌘T ou ⌘N |
| Fechar / reabrir aba | ⌘W ou botão do meio / ⇧⌘T |
| Fechar abas não fixadas | ⇧⌘K |
| Fixar ou desafixar aba | ⌘D |
| Dividir tela / desfazer | ⌃⇧= |
| Próxima aba / aba anterior | ⌥⌘↓ / ⌥⌘↑ |
| Abas recentes (segure ⌃) | ⌃Tab / ⌃⇧Tab |
| Aba 1 a 8 / última | ⌘1 a ⌘8 / ⌘9 |
| Abrir link em segundo plano | ⌘ + clique |
| Próximo perfil / perfil anterior | ⌥⌘→ / ⌥⌘← |
| Perfil 1 a 9 | ⌃1 a ⌃9 |
| Navegação anônima | ⇧⌘N |
| Nova janela rápida | ⌥⌘N |
| Abrir link em janela rápida | ⌥⌘ + clique |
| Levar a página para o perfil | ⌘O |
| Ir para endereço | ⌘L |
| Voltar / avançar | ⌘[ / ⌘] ou ⌘← / ⌘→ |
| Recarregar / sem cache | ⌘R / ⇧⌘R |
| Parar de carregar | ⌘. |
| Histórico | ⌘Y |
| Pasta Downloads | ⇧⌘J |
| Buscar na página | ⌘F |
| Buscar próximo / anterior | ⌘G / ⇧⌘G |
| Ir para a seleção | ⌘J |
| Copiar endereço | ⇧⌘C |
| Copiar endereço como Markdown | ⌥⇧⌘C |
| Copiar endereço como citação | ⌃⇧⌘C |
| Colar sem formatação | ⇧⌘V |
| Copiar imagem da página | ⇧⌘2 |
| Salvar página | ⇧⌘S |
| Imprimir | ⌘P |
| Ampliar / reduzir / original | ⌘+ / ⌘- / ⌘0 |
| Modo foco (esconde as abas) | ⌘S |
| Barra de navegação | ⇧⌘D |
| Tela cheia | ⌃⌘F |
| Fechar janela | ⇧⌘W |
| Ajustes | ⌘, |
| Inspetor / console | ⌥⌘I / ⌥⌘J |
| Inspecionar elemento / código-fonte | ⌥⌘C / ⌥⌘U |

## Privacidade

O Brisa não tem conta nem telemetria: abas, histórico e logins ficam neste Mac. Por conta própria, ele
só fala com quatro lugares, e cada um vê o endereço IP de quem usa:

- **o GitHub**, uma vez por dia, para saber se há versão nova (dá para desligar em **Ajustes > Geral**);
- **easylist.to**, uma vez por semana, para baixar as listas do bloqueador;
- **o buscador escolhido** (Google, se ninguém mudar), quando a pessoa pesquisa pela barra;
- **clients2.google.com**, da Chrome Web Store, quando a pessoa instala uma extensão da loja.

Para apagar tudo depois de remover o app, feche o Brisa e mova para o Lixo, pelo Finder (⇧⌘G):

- `~/Library/Application Support/Brisa`
- `~/Library/WebKit/br.dev.brisa.navegador`
- `~/Library/Caches/br.dev.brisa.navegador`
- `~/Library/HTTPStorages/br.dev.brisa.navegador`
- `~/Library/Preferences/br.dev.brisa.navegador.plist`

## Feito com

- **Swift**, com **SwiftUI** na interface e **AppKit** em janelas, menus e atalhos
- **WebKit** (`WKWebView`), o motor do Safari, para exibir as páginas
- **Combine**, para atualizar a interface quando os dados mudam
- **[Sparkle](https://sparkle-project.org)**, para as atualizações, instalado pelo **Swift Package Manager**
- **[EasyList e EasyPrivacy](https://easylist.to)**, as listas de bloqueio, baixadas pelo app e não incluídas no código
- **Xcode** para compilar e depurar
- **[Claude Code](https://claude.com/claude-code)**, da Anthropic, como assistente de programação

## Onde fica cada coisa

| Arquivo | Responsabilidade |
|---|---|
| `BrowserStore.swift` | Perfis, abas, seleção, suspensão e sessão |
| `Space.swift` | Um perfil: cor, ícone e logins próprios |
| `Preferences.swift`, `SettingsView.swift` | Ajustes |
| `Tab.swift` | Uma aba e o ciclo de vida da sua WKWebView |
| `WebDelegate.swift` | Navegação, downloads, pop-ups e diálogos das páginas |
| `AddressParser.swift` | Decide entre endereço e pesquisa |
| `ContentBlocker.swift` | Bloqueador: lista mínima, EasyList/EasyPrivacy e exceções por site |
| `FilterList.swift` | Converte listas do Adblock/uBlock em regras do WebKit |
| `LittleWindow.swift` | Janela rápida |
| `Glass.swift` | Liquid Glass e a alternativa para macOS mais antigos |
| `Drafts.swift` | Percebe texto digitado, para a suspensão não apagá-lo |
| `LinkImporter.swift` | Importação de arquivos com links |
| `RootView`, `SidebarView`, `TabViews`, `Profiles`, `PageParts`, `CommandBar` | Interface em SwiftUI |
| `AppDelegate.swift` | Janela, menus e atalhos |
| `Updater.swift` | Atualizações pelo Sparkle |

Os dados ficam em `~/Library/Application Support/Brisa` (abas e histórico, em JSON).

## Licença

Copyright 2026 JoaoPe22. O código do Brisa é aberto, sob a [Apache License 2.0](../LICENSE): você pode
usar, mudar e distribuir, mantendo o aviso de autoria. As bibliotecas de terceiros seguem as licenças delas.
