# Contributing to Matrishka

Thanks for your interest in improving Matrishka! This is a small project, so the process is light.

## Development setup

- Install the **.NET 10 SDK**.
- Clone the repo:
  ```bash
  git clone https://github.com/ultrathinker/matrishka.git
  cd matrishka
  ```
- Build and test:
  ```bash
  dotnet build -c Release
  dotnet test
  ```
- Run the app (GUI with no args, CLI with any args):
  ```bash
  dotnet run --project src/Matrishka.App
  dotnet run --project src/Matrishka.App -- info some.mp4
  ```

Playing a hidden secret requires **mpv** in your `PATH` (or pass `--player`).

## Project layout

- `src/Matrishka.Cli` — all real logic (crypto, container parsers, HTTP loopback, command handlers). Ships as a library-with-`Main`.
- `src/Matrishka.App` — the Avalonia GUI shell and the shipped executable. Dispatches: zero args → GUI, any args → CLI.
- `tests/Matrishka.Tests` — xUnit suite.

## Code style

- Target framework is `net10.0`; nullable reference types and implicit usings are on.
- `InvariantGlobalization` is enabled — don't rely on culture-specific formatting.
- Follow the existing style; an `.editorconfig` is provided and honored by most editors.
- Keep changes focused; match the surrounding code.

## Running tests

```bash
dotnet test                                                   # full suite
dotnet test --filter "FullyQualifiedName~ChunkedAeadTests"    # one class
```

New crypto/format behavior must come with regression tests — see the "Tests" section of the README for what each file already covers.

## Pull request process

1. Fork and create a topic branch.
2. Make your change with tests; ensure `dotnet build` and `dotnet test` are green.
3. Update `README.md` / `CHANGELOG.md` if behavior or the file format changes.
4. Open a PR describing the change and its motivation. Reference any related issue.

## Reporting issues

- **Bugs / features:** open a GitHub issue using the provided templates.
- **Security vulnerabilities:** do **not** open a public issue — see [SECURITY.md](SECURITY.md).
