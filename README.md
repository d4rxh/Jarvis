<div align="center">

# JARVIS

**A personal AI desktop assistant for Windows that you talk to or type to**

[![Release](https://img.shields.io/github/v/release/d4rxh/Jarvis)](https://github.com/d4rxh/Jarvis/releases/latest)
[![Build](https://img.shields.io/github/actions/workflows/build.yml/badge.svg?branch=main)](https://github.com/d4rxh/Jarvis/actions/workflows/build.yml)
[![Licence: MIT](https://img.shields.io/badge/licence-MIT-blue)](LICENSE)
![Windows 10 and 11](https://img.shields.io/badge/Windows-10%20%7C%2011-0078D4)
![.NET 10](https://img.shields.io/badge/.NET-10-512BD4)

### [Download the installer](https://github.com/d4rxh/Jarvis/releases/latest)

![The JARVIS cockpit](docs/images/cockpit.jpg)

</div>

JARVIS talks with you in English, Hindi or Hinglish, listens hands-free for `"Jarvis"` / `"Hey Jarvis"`, stays active in front until you say `"Sleep Jarvis"`, searches the live web, controls apps, VS Code and browsers, creates visual collages, and renders everything in a glass cockpit over your Windows desktop.

## Key Features

- **Hands-free voice out of the box:** Built-in wake word (`"Jarvis"` / `"Hey Jarvis"`), CPU-based offline Whisper Tiny speech recognition (no 1.3 GB download required), mid-speech interruption/barge-in, and bundled neural **Edge TTS** (both Male & Female voices, English + Hindi).
- **Stay awake until dismissed:** Stays active in front while conversing and returns to standby cleanly when you say `"Sleep Jarvis"` (or `"So jao"` / `"Side ho jao"`).
- **Live web research & visual explainer:** Real-time `web_search` and `web_read` plus visual encyclopedia/diagram cards.
- **Desktop, VS Code & Browser automation:** Opens apps/sites, writes multi-line code cleanly into editors or files, presses shortcuts, controls Chrome/Edge tabs + OCR fallback, seeks YouTube timelines (`"15min timeline pe jao"`), and composes real image collages (`make_collage`).
- **Flexible AI backends:** **NVIDIA NIM**, Google Gemini, OpenAI, Anthropic Claude, OpenRouter, Groq, or any OpenAI-compatible local server (Ollama / LM Studio), plus optional local GPU models.

## Install

1. Download `JARVIS-Setup-1.0.0.exe` from the [latest release](https://github.com/d4rxh/Jarvis/releases/latest) and run it (64-bit Windows 10/11, no admin rights required).
2. If Windows SmartScreen warns about an unsigned binary, choose *More info* → *Run anyway*.
3. Open **Settings → AI**, choose your provider (such as **NVIDIA NIM** or **Gemini**), paste your API key, and test.
4. Reopen Settings anytime from the HUD Dock **Settings** button, Start Menu → **JARVIS Settings**, or by saying/typing `"open jarvis settings"`.

## Shortcuts & Commands

| Input | Action |
|---|---|
| `"Jarvis"` / `"Hey Jarvis"` | Wake up or interrupt mid-speech |
| `"Sleep Jarvis"` / `"Side ho jao"` | Go to standby in the corner |
| `"Female voice lagao"` / `"Male voice lagao"` | Switch Edge TTS + local voice persona |
| `Ctrl+Alt+V` | Toggle microphone |
| `Ctrl+Alt+Space` (`Ctrl+Alt+I`) | Type bar |
| `Ctrl+Alt+H` | Open or close cockpit HUD |
| `Ctrl+Alt+X` | Dismiss everything and stop speaking |
| `Ctrl+Alt+End` | Emergency stop |

## Privacy

Your memory, tasks, and encrypted credentials (Windows DPAPI) stay locally in `%LOCALAPPDATA%\Jarvis`. Prompts go only to the AI provider you configure. See [docs/SECURITY.md](docs/SECURITY.md) for details.

## Build from Source

Requires Windows 10/11, [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0), and Python 3.12 (for packaging `edge-tts.exe`).

```bash
git clone https://github.com/d4rxh/Jarvis.git
cd Jarvis
bash scripts/get-models.sh small
./run.sh
./test.sh
```
