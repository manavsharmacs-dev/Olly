# Olly for Windows 🦧

The Windows 11 / Windows 10 version of Olly. Same orangutan, same features as the Mac version.

- **Nothing to install.** It runs on .NET Framework 4.8, which is already built into Windows 10 (1903+) and Windows 11. You get one small `Olly.exe`.
- **Light on older laptops.** Olly draws into small transparent windows that move around instead of a full-screen overlay. There's also a *Battery saver* mode (30 fps).
- **Never gets in the way.** Every click passes straight through Olly to whatever is underneath.

## Installing it on her laptop

1. Download **Olly.exe** (see *Getting Olly.exe* below).
2. Make a folder for it, e.g. `Documents\Olly`, and put `Olly.exe` there.
3. Double-click it. Windows may show **"Windows protected your PC"**, because the app isn't signed by a company. Click **More info → Run anyway**. Windows only asks the first time.
4. The screen dims. **Drag a line across the top of the screen** to hang Olly's rope. He drops in and grabs it.
5. Olly lives in the **system tray** (bottom-right, by the clock). On Windows 11 he may be hidden under the **^** arrow. Drag his face onto the taskbar to keep him visible.
6. Right-click his tray icon → **Settings…** and:
   - paste the **API key** (DeepSeek) so he can chat
   - tick **Open Olly when I sign in to Windows**

## What he does

| | |
|---|---|
| **Grab** | Move the cursor onto him and he grabs it and dangles from it |
| **Drop off** | Carry him over the rope, a desktop icon or a hang spot: he grabs it with a hand or foot. Or **click** a spot to drop him there. Near the taskbar he hops down and walks around. |
| **Fling** | Whip the cursor fast and he lets go and flies (and grabs whatever he passes) |
| **Chat** | **Double-click Olly** (or double-click the tray icon). He knows weather, Wikipedia facts, currency, holidays, word definitions and dad jokes. |
| **Poop 💩** | Every so often he winds up and throws one at your cursor: a real arc with gravity, drag and spin. Dodge it! |
| **Hang spots** | Tray → **Add Hang Spots…**: click to add a peg, drag to add a branch, click a spot to remove it, then press Enter |
| **On top / behind** | Tray → **Keep Olly on Top of Windows**: on = above everything, off = he lives on the desktop behind your apps |

### Tray menu
Talk to Olly · Settings · Throw Poop! · Hide/Show Olly · Back to Rope · Re-hang Rope · Add Hang Spots · Clear Hang Spots · Keep Olly on Top · Show Grab Spots · Quit

### Settings
Size · Swinginess · Activity · Talks to himself · Throws poop · Olly appears (above/behind windows) · Grab things automatically while carried · Click to drop off · Grab desktop icons · Show grab spots · Battery saver · Open at sign-in · API key / address / model

## Getting Olly.exe

GitHub builds it for you on a real Windows machine, so you don't need Windows yourself.

1. Push the repo to GitHub.
2. Open the repo on github.com → **Actions** → **Windows build** → the latest run.
3. When it's green, download **Olly-Windows** under *Artifacts*. It's a zip containing `Olly.exe`.

Every build first runs the test suite and a 15-second launch test on Windows, so a broken build never produces an exe.

For a permanent download link, push a tag and the exe is attached to a GitHub Release:

```bash
git tag win-v1.0.0 && git push origin win-v1.0.0
```

## Where things are stored

- Settings, rope and hang spots: `%APPDATA%\Olly\settings.json`
- Troubleshooting log: `%APPDATA%\Olly\olly.log`
- "Open at sign-in" uses the normal per-user startup entry (no admin rights).

The API key is stored only in that settings file on her laptop. It is never in the code or the GitHub repo.

## For developers

```
windows/
  src/Core/      shared logic: physics, world, poop, sprites, JSON, settings, tools, chat
  src/Windows/   the Windows app: transparent windows, tray, chat & settings windows, desktop icons
  tests/         67 tests (physics simulations, poop ballistics, tools, chat loop, fuzzing)
```

Run the tests (any OS with the .NET 8 SDK):

```bash
dotnet run --project windows/tests/Olly.Tests.csproj -c Release
```

Build the exe (Windows, or macOS/Linux with the .NET SDK):

```bash
dotnet build windows/src/Windows/Olly.Windows.csproj -c Release -o windows/out
```

To add a chat tool, write one class implementing `ITool` in `src/Core/Tools.cs` and add it to `Toolbox.All`.
