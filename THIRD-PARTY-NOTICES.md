# Third-party notices

Matrishka is distributed as a self-contained single-file binary that bundles the following
third-party components. Each is used under its own license; all are permissive and compatible
with Matrishka's MIT license.

| Component | License | Project |
|---|---|---|
| Avalonia (Avalonia, Avalonia.Desktop, Avalonia.Themes.Fluent, Avalonia.Fonts.Inter) | MIT | https://github.com/AvaloniaUI/Avalonia |
| Tmds.DBus.Protocol (transitive, Linux) | MIT | https://github.com/tmds/Tmds.DBus |
| Konscious.Security.Cryptography.Argon2 | MIT | https://github.com/kmaragon/Konscious.Security.Cryptography |
| NLog | BSD-3-Clause | https://github.com/NLog/NLog |
| System.CommandLine | MIT | https://github.com/dotnet/command-line-api |
| Inter typeface (via Avalonia.Fonts.Inter) | SIL Open Font License 1.1 | https://github.com/rsms/inter |

Assets:

- The application icon is a derivative of the OpenMoji "Nesting Dolls" emoji (U+1FA86),
  © OpenMoji contributors, licensed **CC BY-SA 4.0**. See
  `src/Matrishka.App/Assets/icon/NOTICE.md` for details.

Full license texts are available from each project's repository. This list covers direct and
notable transitive dependencies; run `dotnet list package --include-transitive` for the complete graph.
