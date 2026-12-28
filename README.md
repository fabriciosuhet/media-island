# Media Island

Widget nativo e ultra leve para **Windows 10 / 11** (feito em **C# / WPF**, zero Electron) no estilo **Dynamic Island** para controlar o **Spotify Web** (e outros players do navegador) sem precisar dar Alt+Tab — inclusive jogando.

---

## Principais recursos

- **Pílula flutuante estilo Dynamic Island:** fica compacta e discreta no topo da tela e expande suavemente ao passar o mouse.
- **Não rouba foco & não aparece no Alt+Tab:** usa `WS_EX_NOACTIVATE` e `WS_EX_TOOLWINDOW` + reforço de `Topmost`, então clicar nos controles não minimiza jogos em modo **Sem Moldura (Borderless)** e não aparece na lista do Alt+Tab.
- **Pesquisa inline no Spotify Web sem abrir abas:** clique na **lupa** (ou `Ctrl + Alt + F`) para pesquisar músicas e ver a lista com capa e artista **dentro do próprio widget** (sem aumentar o tamanho dele). Ao clicar na música, ela começa a tocar em segundo plano na mesma aba do Spotify Web.
- **Controles completos:** Play/Pause, Próxima, Anterior, **Ordem Aleatória**, **Repetir** (Lista / Uma música), barra de progresso clicável (Seek) e avanço automático ao tocar músicas da busca.
- **Modo "Apenas Spotify Web":** ignora Reels do Instagram, vídeos de outras abas e clientes de jogos (League Client, Riot Client, Valorant, Steam, etc.) e mantém o Spotify fixo mesmo quando pausado.
- **Volume exclusivo do navegador (WASAPI):** role o **scroll do mouse** em qualquer parte do widget para ajustar só o volume do navegador (±5%), ou clique com o **botão do meio** para mutar/desmutar, sem mexer no volume do Discord ou do jogo.
- **Visual vidro fosco escuro + cor dinâmica da capa:** puxa automaticamente a cor predominante da capa do álbum para o brilho ambiente, barra de progresso, equalizador e botões ativos.
- **Bandeja do sistema + Iniciar com o Windows:** ícone discreto perto do relógio com menu rápido, configurações de atalhos e autostart.

---

## Instalação rápida (para usar direto)

### Passo 1 — Baixar o programa
1. Clique aqui para abrir a última versão na página de Releases:
   **[Baixar última versão (Releases)](https://github.com/fabriciosuhet/media-island/releases/latest)**
   *(No GitHub, essa seção também fica na barra lateral direita da página inicial do repositório, em **Releases**.)*
2. Em **Assets**, baixe o arquivo **`MediaIsland-win-x64.zip`**.
3. Extraia o `.zip` em uma pasta fixa do seu PC (por exemplo, `C:\Apps\MediaIsland` — evite deixar dentro do `.zip`).
4. Abra **`MediaIsland.exe`**.
   - *Obs.: como o executável não possui assinatura digital paga, o Windows SmartScreen pode exibir um aviso na primeira vez. Basta clicar em **Mais informações → Executar assim mesmo**.*

### Passo 2 — Ativar a micro-extensão do Spotify Web (10 segundos)
A micro-extensão conecta o widget à sua aba do `open.spotify.com` para pesquisar músicas dentro do widget, controlar Aleatório/Repetir e impedir que Reels/outras abas roubem o widget.

#### No Microsoft Edge
1. Digite `edge://extensions` na barra de endereços e aperte **Enter**.
2. No menu da esquerda, ative **Modo de desenvolvedor**.
3. Clique em **Carregar sem pacote** (ou *Carregar sem compactação*).
4. Selecione a pasta **`browser-extension`** que veio junto no `.zip` *(você também pode abrir essa pasta clicando no ícone de engrenagem ⚙ no widget → **Abrir Pasta**)*.
5. Abra `https://open.spotify.com` em uma aba (ou dê **F5** se já estiver aberto).

#### No Google Chrome ou Brave
1. Digite `chrome://extensions` (ou `brave://extensions`) na barra de endereços e aperte **Enter**.
2. Ative **Modo do desenvolvedor** no canto superior direito.
3. Clique em **Carregar sem compactação** e selecione a pasta **`browser-extension`**.
4. Abra `https://open.spotify.com` (ou dê **F5** se já estiver aberto).

> Para confirmar que conectou: passe o mouse no widget → clique na engrenagem **⚙** → deve aparecer em verde **`Extensão Spotify Web: Conectada ✓`**.

### Passo 3 — Iniciar automaticamente com o Windows (opcional)
- Clique com o **botão direito** no ícone do **Media Island** na bandeja do sistema (perto do relógio) e marque **Iniciar com o Windows**.

---

## Como usar

### Gestos no widget
- **Passar o mouse:** expande os controles; ao tirar o mouse, recolhe sozinho.
- **Arrastar:** clique e arraste em qualquer área livre do widget para mover para onde quiser (tem imã suave no topo central).
- **Scroll do mouse em cima do widget:** sobe/desce o volume **só do navegador** (±5%). *(Quando a lista de pesquisa está aberta, o scroll rola os resultados.)*
- **Clique do meio (rodinha):** muta / desmuta o navegador.
- **Clique direito:** menu rápido (fixar expandido, centralizar, configurações, sair).

### Atalhos globais padrão
Todos os atalhos podem ser personalizados em **Configurações (⚙)**:

| Ação | Atalho padrão |
| --- | --- |
| Play / Pause | `Ctrl + Alt + Space` |
| Próxima música | `Ctrl + Alt + →` |
| Música anterior | `Ctrl + Alt + ←` |
| Volume do navegador +5% | `Ctrl + Alt + ↑` |
| Volume do navegador -5% | `Ctrl + Alt + ↓` |
| Mutar / Desmutar navegador | `Ctrl + Alt + M` |
| Abrir busca de músicas | `Ctrl + Alt + F` |
| Mostrar / Ocultar widget | `Ctrl + Alt + H` |
| Alternar player ativo (modo SMTC) | `Ctrl + Alt + S` |

### Usando em jogos (LoL, CS2, etc.)
- Para o widget aparecer **por cima do jogo**, configure o jogo em modo **Sem Moldura** (*Borderless / Tela cheia em janela*).
- Em modo **Tela Cheia Exclusiva**, o Windows/DirectX bloqueia janelas externas por cima, mas **todos os atalhos globais continuam funcionando normalmente**.
- **Seguro para anti-cheats (Vanguard / VAC):** o Media Island **não** injeta DLL nem acessa a memória de nenhum jogo — usa apenas janelas nativas do Windows e `RegisterHotKey`.

---

## Compilar do código-fonte (para desenvolvedores)

### Requisitos
- Windows 10 (19041+) ou Windows 11
- [.NET 10 SDK](https://dotnet.microsoft.com/download) (ou superior compatível com `net10.0-windows10.0.19041.0`)

### Executar em desenvolvimento
```powershell
dotnet run --project .\MediaIsland.csproj -c Release
```

### Gerar pacote `.zip` pronto para distribuir (GitHub Releases)
O script abaixo compila um executável **autossuficiente** (não exige que quem baixar tenha .NET instalado), copia a pasta `browser-extension/` junto e gera `dist\MediaIsland-win-x64.zip`:

```powershell
.\scripts\build-release.ps1
```

*(Para gerar uma versão bem menor que usa o .NET 10 Desktop Runtime já instalado no PC: `.\scripts\build-release.ps1 -FrameworkDependent`.)*

---

## Privacidade e arquitetura

- **100% local e open-source:** nenhuma telemetria, nenhum servidor externo e nenhum login extra.
- A comunicação entre o widget e a micro-extensão acontece exclusivamente em **`127.0.0.1:47621`** (loopback local).
- As preferências do usuário ficam salvas em `%AppData%\MediaIsland\settings.json`.

### Estrutura do projeto
```text
media-island/
├── MediaIsland.csproj
├── App.xaml / App.xaml.cs
├── Models/
│   ├── AppSettings.cs
│   ├── MediaState.cs
│   └── SearchResultItem.cs
├── Services/
│   ├── ColorExtractor.cs
│   ├── GlobalHotkeyService.cs
│   ├── LocalSearchBridgeService.cs
│   ├── SettingsService.cs
│   ├── SmtcService.cs
│   ├── StartupService.cs
│   ├── TrayIconService.cs
│   └── WasapiVolumeService.cs
├── Windows/
│   ├── MainWindow.xaml / .cs
│   └── SettingsWindow.xaml / .cs
├── browser-extension/
│   ├── manifest.json
│   ├── background.js
│   └── content.js
└── scripts/
    └── build-release.ps1
```
