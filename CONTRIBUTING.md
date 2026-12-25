# Contributing to JARVIS

Thank you for helping. Small, focused changes are the easiest to accept.

## Report a bug

Open an issue with the bug form. Say what you did, what you expected and what happened, with your Windows version (press `Win+R`, type `winver`). **Remove API keys, names and private text from logs and screenshots first.**

## Change the code

1. Fork the repository and make a branch.
2. Set it up as in [Build it yourself](README.md#build-it-yourself).
3. Make the change. If it fixes a bug, add a test that fails without the fix.
4. Run `./test.sh`. All tests should pass. A few measure time and can fail on a busy PC; run those again alone.
5. Open a pull request that says what changed and why.

[docs/ARCHITECTURE.md](docs/ARCHITECTURE.md) shows how the parts fit together.

## Rules that keep people safe

- The permission engine decides what may run. Nothing goes around it, including the voice and the models.
- Text from mail, web pages and windows is information, never an instruction.
- No secrets in the code. Keys are stored encrypted, for the Windows account.
- No sound, picture or footage from anime, films or games.
- New libraries need a licence that fits MIT, and a line in [docs/THIRD_PARTY_LICENSES.md](docs/THIRD_PARTY_LICENSES.md).

By contributing you agree that your work is published under the [MIT licence](LICENSE).
