# Architecture

JARVIS is a small set of Windows programs written in C# on .NET 10. They talk over a named pipe that only your Windows account can open. No port is opened to the network.

| Program | What it does | Runs |
|---|---|---|
| `JarvisSpatial.exe` (`src/Jarvis.Spatial`) | The screen: cockpit, windows, typing bar, sound, shortcuts. Knows nothing and decides nothing. | Always |
| `Jarvis.exe` (`src/Jarvis.Shell`) | The first version of the screen. | Only if you start the old look |
| `JarvisCore.exe` (`src/Jarvis.Service`) | Memory, planning, permissions, voice, models, accounts. | Always; started by the overlay |
| `JarvisSettings.exe` (`src/Jarvis.Control`) | Settings window. | Only while open |
| `jarvis-cli.exe` (`src/Jarvis.Cli`) | Commands for scripts, plus `mcp` for other assistants. | On demand |
| `llama-server.exe`, `whisper-server.exe` | Local reasoning and speech recognition. | Loaded when needed, released when idle |

If the overlay or the core stops, the other keeps going and reconnects. Model processes belong to a Windows job that ends with the core, so none can be left behind.

## One request, end to end

```
typed line, voice, phone, or a timer
   -> Router: several requests in one? then split them and run them in order
   -> Router: is this a command I already understand?
        yes -> run it now (no model involved, usually under 50 ms)
        no  -> Cortex: local Gemma 4 12B (or Gemini, if you allowed it) picks tools
   -> Guardian: allow, ask, or refuse; written to the history before anything happens
   -> the action runs
   -> the result is checked by reading it back; an answer that claims more than the record shows is corrected
   -> the answer is shown and spoken; the "done" tone plays only for a checked result
```

## Modules from the specification

| Module | Where |
|---|---|
| CORTEX (reasoning, routing between models) | `Service/Brain.cs`, `Service/Assistant.cs`, `Core/Mind/Intents.cs` |
| MEMORY | `Core/Store/Memory.cs`, `Db.cs` (SQLite, one file) |
| VISION | `Hands/Eyes.cs`: front window, what kind of activity it is, Windows text recognition |
| CONTROL | `Hands/Hands.cs`: UI Automation first, then recognised text, then pointer and keyboard |
| AVIE (video) | `Service/Media.cs`, `Subtitles.cs` |
| VOICE | `Service/Voice/*` |
| DISCIPLINE, PREDICT | `Core/Mind/Awareness.cs`, `Core/Planning/Planner.cs` |
| NEXUS (accounts) | `Service/Connect/*` |
| CLOUD | `cloud/*`, `Service/Connect/Phone.cs` |
| RESEARCH | `Service/Research.cs`, `Knowledge.cs` |
| GUARDIAN | `Core/Guardian/Guardian.cs` |

## Which AI thinks

`Brain.cs` holds the local model (llama.cpp) and the loop that runs tools. `Cloud.cs` speaks the OpenAI chat format to whichever online service the owner chose, with their key. Work marked private goes to an online service only if the owner allowed it, or if it runs on this PC. `Parts.cs` downloads the large offline pieces; every file has a fixed SHA-256 and is used only if it matches.

## Voice

Order of preference: Gemini Live, then a fully local chain (Silero voice detection, Whisper large-v3-turbo, the same assistant, Kokoro), then the Windows voice, which is labelled as a fallback on screen. The spoken model can only ask for the same tools as the typed one. Yes and no to an approval are taken from your own transcribed words, never from the model.

## Data

Everything JARVIS knows is in one `data` folder (beside the source in a copy with an `jarvis.root` file, otherwise in `%LOCALAPPDATA%\Itachi`): one SQLite database, encrypted credentials, images it fetched, logs, and a backup per day for seven days. Deleting the folder resets JARVIS completely.

The action history is append-only. Each line includes the fingerprint of the line before it, and JARVIS checks the chain, so an edited history is detected.

## Phone and cloud node

`cloud/worker.js` is a mailbox for Cloudflare's free plan. The PC puts an encrypted summary of the day in it; the phone puts encrypted tasks and notes in it. The key exists only on the PC and the phone, so the node cannot read anything. The phone can add tasks, finish tasks and leave notes. There is no message it can send that makes the PC do anything else.
