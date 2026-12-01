# Olly 🦧

A tiny pixel-art orangutan who lives at the top of your Mac screen, hanging from a rope.

![Olly](docs/olly-poses.png)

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
- **Fling him:** whip the cursor fast and he lets go and flies off. He'll grab anything he passes, or land on the Dock.
- Clicks always pass through him, so he never gets in the way.

## Menu bar (🦧)

| Item | What it does |
|---|---|
| Talk to Olly… | Chat window. Replies show in his speech bubble. |
| Back to Rope | Drops him back onto the rope |
| Re-hang Rope… | Draw a new rope |
| Show Grab Spots | Green lines showing everything he can grab (good for calibrating) |
| Set API Key… | Your DeepSeek key (the same one as Quacky works) |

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
- Look: `Sources/OllySprite.swift` (colors at the top)

## Roadmap

- [ ] Poop throwing toward the cursor 💩
- [ ] Grab window title bars
- [ ] Multi-monitor
- [ ] Launch at login
- [ ] Windows version
