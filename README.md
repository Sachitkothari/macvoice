# MacVoice

Mac-style Voice Control for Windows 11. No installer, works offline. Keep the `engine` folder next to `MacVoice.exe`: it holds the speech model.

## Setting up from a fresh clone

The speech model is too large for GitHub, so it and the built app are not in the repository. From this folder:

    powershell -ExecutionPolicy Bypass -File get-engine.ps1
    powershell -ExecutionPolicy Bypass -File build.ps1

The first downloads the speech engine (about 500 MB) and checks it. The second builds `MacVoice.exe` with the compiler built into Windows; close MacVoice before rebuilding. Then run `MacVoice.exe`.

## Everyday use

| Say | What happens |
|---|---|
| Show numbers | Every clickable item gets a number. They stay up and renumber as the screen changes |
| 12, or Click 12 | Clicks it. Also: double click, right click, command click, drag 5 to 9, hover 7 |
| Hide numbers | Removes them |
| Click Save | Clicks by name. If several match, they are numbered so you can choose |
| Show names / Show grid / Show window grid | The other overlays |
| Open Finder, Switch to Chrome, Quit Notepad | Apps. Mac names open the Windows equivalent |
| Press Command Shift T | Command = Ctrl, Option = Alt. Command Q, Command Tab and Command Space do the Windows equivalent |
| Stop listening / Start listening | Pause and resume. "Go to sleep" and "Wake up" also work |
| (just talk) | If the cursor is in a text field, anything that isn't a command is typed |
| Command mode / Dictation mode | Stop typing ordinary speech, and turn it back on |
| Spelling mode | Letters only: "alfa bravo" types ab |
| Show commands | The full, searchable list |

The bar is the small dark strip at the top centre of the screen with the microphone circle. Click it to pause, drag it to move it, click the three dots for the menu (also on the tray icon). "Hide bar" removes it.

## Your own commands

Say "Edit custom commands". One per line, saved changes apply within a few seconds:

    sign off = type Kind regards,\n
    save and close = press command s; press command w

## Good to know

- Windows blocks ordinary apps from clicking windows that run as administrator. Use "Restart as Administrator" in the menu if you need that.
- Speech is recognised on this PC by NVIDIA's Parakeet unified English model (0.6B, int8), run by sherpa-onnx 2.0.4. Without the `engine` folder the app falls back to Windows' old recogniser, which copes badly with accents. Nothing is recorded or sent anywhere, apart from what you search for with "Search for ...".
- Settings and custom commands live in `%APPDATA%\MacVoice`.
- For scripts: `MacVoice.exe --do show numbers` sends a command to the running copy. `MacVoice.exe --selftest result.txt` checks recognition using synthetic voices.
