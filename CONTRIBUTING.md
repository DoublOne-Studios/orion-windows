# Contributing to Orion for Windows

Orion for Windows is maintained by DoublOne Studios. Contributions are welcome.

## Issues

- Search [existing issues](https://github.com/DoublOne-Studios/orion-windows/issues)
  before opening a new one.
- Pick the [issue form](https://github.com/DoublOne-Studios/orion-windows/issues/new/choose)
  that fits best and fill in what you can. If you built Orion yourself, include
  the commit and the engine (Blink or WebKit).
- Do not report security vulnerabilities in public issues. See
  [SECURITY.md](SECURITY.md).
- Questions about Kagi accounts, Kagi Search, Orion+ or Orion for macOS and
  iOS belong with Kagi support, not here.

## Building

Follow [Building from source](README.md#building-from-source) in the README.
Run the unit tests with `ci\unittest.cmd` before you open a pull request.

## Pull requests

- Keep each pull request to one topic, and explain what it changes and why.
- Build the solution and run the unit tests. Say in the description how you
  tested the change, and on which engine.
- Update the docs your change affects: `README.md`, `CLAUDE.md` or `docs_ai/`.
- Do not edit generated files (`OrionBackend/generated/`,
  `Orion/Interop/Generated/`).

## Sign-off

Every commit must carry a Developer Certificate of Origin sign-off. It
certifies that you wrote the change or have the right to submit it under the
project's license, as described at [developercertificate.org](https://developercertificate.org/).
Add it with:

```
git commit -s
```

## Code style

Follow the conventions in [CLAUDE.md](CLAUDE.md) and `.editorconfig`. Run
`format.sh` to format C# and XAML, or `format.sh --verify` to check without
changing files.
