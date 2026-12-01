# Olly 🦧

A tiny pixel-art orangutan who lives at the top of your Mac screen, hanging from a rope.

![Olly](docs/olly-poses.png)

> **Windows version:** see [windows/README.md](windows/README.md). GitHub builds `Olly.exe` automatically.

## Build & run

```bash
./build.sh            # builds build/Olly.app and launches it
./build.sh install    # also copies it to ~/Applications
```

Requires macOS 13+ and Xcode or the Command Line Tools (`xcode-select --install`).

## What he does

- **First launch:** the screen dims. Drag a line across the top of the screen to hang the rope. Olly drops in and grabs it.
- **On the rope:** he swings, moves hand-over-hand along it, and sometimes hangs one-handed.
- **Grab your cursor:** move the cursor onto him and he grabs it with whichever hand is closer, then dangles from it as you move.
- **Drop him on something solid:** carry him until a free hand or foot touches the rope or a desktop file (or his feet touch the Dock). He grabs on and lets go of your cursor.
- **Click to drop him off:** while carrying him, click on the rope or a file and he grabs it there. Click near the Dock and he drops onto it.
- **Double-click Olly** to chat. If you're carrying him, he hops back to where you picked him up and the chat box opens next to him.
- **Hang spots:** 🦧 → Add Hang Spots… Click anywhere to add a peg, drag to add a branch, click a spot again to remove it, and press Return when done. Spots are saved.
- **Above or behind windows:** 🦧 → Keep Olly on Top of Windows (also in Settings). In "behind" mode he lives on the desktop under your apps and won't grab your cursor through a window.
- **Poop throwing 💩:** every so often he winds up and throws one at your cursor. It flies in a real arc under gravity and spins, then splats on your cursor or bounces once on the floor and splats there. You can dodge it! Set how often in Settings, or use 🦧 → Throw Poop! to see it right away.
- **Fling him:** whip the cursor fast and he lets go and flies off. He'll grab anything he passes, or land on the Dock.
- Clicks always pass through him, so he never gets in the way.

## Menu bar (🦧)

| Item | What it does |
|---|---|
| Talk to Olly… | Chat window. Replies show in his speech bubble. |
| Settings… | Size, swinginess, activity, chattiness, grab options, launch at login, chat API |
| Hide Olly | Hides him and pauses him until you show him again |
| Back to Rope | Drops him back onto the rope |
| Re-hang Rope… | Draw a new rope |
| Add Hang Spots… | Click or drag to add places he can hang; Return when done |
| Clear Hang Spots | Removes all custom spots |
| Keep Olly on Top of Windows | On: above everything. Off: behind your apps, on the desktop |
| Show Grab Spots | Green lines showing everything he can grab (good for calibrating) |
| Set API Key… | Your DeepSeek key (the same one as Quacky works); also in Settings |

## What Olly can look up

Olly's chat can call free APIs, none of which needs a key:

| Tool | Service | Try asking |
|---|---|---|
| Weather | Open-Meteo | "What's the weather in Moga this week?" |
| Facts | Wikipedia | "Tell me about Moga, Punjab" |
| Currency | Frankfurter | "How much is $50 in rupees?" |
| Holidays | Nager.Date | "Is next Monday a holiday in the US?" |
| Dictionary | dictionaryapi.dev | "What does 'serendipity' mean?" |
| Jokes | icanhazdadjoke | "Tell me a joke" |

He also knows today's date and time. To add another API, write one small struct in `Sources/Tools.swift` and add it to `ToolBox.all`.

## Permissions

- **Finder Automation:** the first time, macOS asks to let Olly control Finder. Olly only uses this to read where your desktop icons are. If you deny it, he can't grab files. Fix it later in System Settings → Privacy & Security → Automation.
- Ad-hoc signed builds change on every rebuild, so macOS may ask again after you rebuild.

## Chat settings

```bash
defaults write com.manavsharma.olly apiBase  https://api.deepseek.com   # default
defaults write com.manavsharma.olly apiModel deepseek-chat              # default
```

Any OpenAI-compatible endpoint works, for example OpenRouter or a local Ollama at `http://localhost:11434/v1`.

## Tuning

- Icon hit boxes: `IconBox` in `Sources/World.swift`
- Arm/leg reach and grab feel: `Limb.reachPx` and the constants at the top of `Olly` in `Sources/Olly.swift`
- Fling sensitivity: `Olly.flickSpeed`
- Size, swinginess, etc. are in the Settings window
- Look: `Sources/OllySprite.swift` (colors at the top)

## Roadmap

- [ ] Grab window title bars
- [ ] Multi-monitor
- [ ] Launch at login
