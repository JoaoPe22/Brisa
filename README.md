# Brisa

Navegador leve para macOS, em Swift + WKWebView (o motor do Safari). Roda em Intel e Apple Silicon.

A versão para Windows, em C# + WebView2, está em [`Windows/`](Windows/README.md).

## Requisitos

- macOS 14 ou mais novo
- Pelo Terminal: ferramentas da Apple com o SDK do macOS 26 (`xcode-select --install`)
- Pelo Xcode: versão 26 ou mais nova

O Liquid Glass aparece no macOS 26; no 14 e no 15, a interface usa o material translúcido comum.

## Abrir no Xcode

Abra `Brisa.xcodeproj` e rode com ⌘R. Arquivos novos em `Sources/Brisa` entram no projeto sozinhos.
Na primeira vez, o Xcode baixa o Sparkle, que cuida das atualizações.
Feche antes qualquer outro Brisa aberto: os dois usam os mesmos dados.

## Compilar pelo Terminal

```bash
bash build.sh            # gera build/Brisa.app
open build/Brisa.app

bash build.sh --install  # também copia para /Applications
bash build.sh --universal  # para Intel e Apple Silicon (precisa do Xcode completo)
```

## Atualizações

Quem tem o Brisa recebe as versões novas pelo [Sparkle](https://sparkle-project.org): uma vez por dia
ele procura, mostra as novidades e instala com um clique. Cada versão é assinada com uma chave que só
existe no seu Mac; sem essa assinatura, o Brisa recusa a atualização.

Você precisa de um endereço **https** onde possa pôr arquivos (seu site, GitHub Pages, um bucket).

**Uma vez só:**

```bash
bash configurar-atualizacoes.sh https://seu-site.com.br/brisa/appcast.xml
```

Isso cria a chave nas Chaves do macOS e grava o endereço no `Info.plist`. Guarde uma cópia da chave
fora deste Mac, como o script explica: **sem ela, ninguém recebe versões novas**, e uma chave nova não
é aceita por quem já tem o Brisa.

Se a chave se perder ou vazar, não há como trocá-la: o Sparkle só aceita uma chave nova em apps
assinados com Developer ID. Quem tiver a chave e o controle do endereço pode mandar versões falsas a
todos. Nesse caso, tire o `appcast.xml` do ar e avise quem usa o Brisa para baixar uma versão nova à mão.

**A cada versão:**

1. Se quiser, escreva as novidades em `atualizacoes/Brisa-0.7.0.md`.
2. Rode:

   ```bash
   bash publicar.sh 0.7.0
   ```

3. Envie o conteúdo de `atualizacoes/` para a pasta do endereço, com o `appcast.xml` por último.

Quem tem uma versão anterior à primeira com atualizações precisa baixar esta uma vez, à mão. Em
**Ajustes > Geral** a pessoa pode desligar a procura automática ou procurar na hora.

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
só fala com três lugares, e cada um vê o endereço IP de quem usa:

- **o endereço das atualizações**, uma vez por dia, com a versão do Brisa (dá para desligar em **Ajustes > Geral**);
- **easylist.to**, uma vez por semana, para baixar as listas do bloqueador;
- **o buscador escolhido** (Google, se ninguém mudar), quando a pessoa pesquisa pela barra.

Quem publica o Brisa recebe esses IPs nos registros do próprio servidor: diga na página de download por
quanto tempo eles ficam guardados e como falar com você.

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
