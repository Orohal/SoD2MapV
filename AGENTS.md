# AGENTS.md

## Projektüberblick
- Windows-only WinForms-App (`net10.0-windows`, `WinExe`) für State of Decay 2. App-Projekt: `app/SoD2MapViewer.csproj` (keine Solution-Datei).
- Tests sind eigenständige Konsolenprojekte, die das App-Projekt referenzieren (kein xUnit, kein `dotnet test`): `tests/SoD2MapViewer.SelfTest/`, `tests/SoD2MapViewer.Characterization/`.
- Vor Strukturänderungen lesen: `docs/Architecture-Refactor.md` (Extraktions-Inventar, Gate-Regeln, Lessons Learned) und bei Paket/Audit-Themen `docs/NuGet-Audit-Waiver.md`.

## Befehle (vom Repo-Root)
- Build: `dotnet build app/SoD2MapViewer.csproj -c Release --nologo`
- SelfTest: `dotnet run --project tests/SoD2MapViewer.SelfTest/SelfTest.csproj -c Release --no-launch-profile`
- Characterization (Golden Master): `dotnet run --project tests/SoD2MapViewer.Characterization/Characterization.csproj -c Release --no-launch-profile`
- Headless-Smoke (braucht lokale SoD2-Installation): `dotnet app/bin/Release/net10.0-windows/SoD2MapViewer.dll --smoke-all "<game dir>"` (weitere CLI-Modi in `app/Program.cs`, z. B. `--diag`, `--bgfit`, `--meshview`).
- Keine Lint/Formatter/Typecheck-Konfiguration; Verifikation in CI ist Build + SelfTest + Characterization.

## Architektur / Guardrails
- `app/MainForm.cs` ist bewusst nur ein dünner Shell/Partial-Rumpf; Verhalten liegt in `MainForm.*.cs`-Partials und in WinForms-freien Services unter `app/*.cs` (flach, kein `app/Services/`). Neue Logik in Services/Partials auslagern, nicht in UI-Event-Handler.
- Extrahierte Services müssen WinForms-frei bleiben. `.github/workflows/refactor-gate.yml` prüft das (explizite Service-Liste), erzwingt `MainForm.cs <= 1962` Zeilen und assertet Mindest-Floors: SelfTest `>= 49`, Characterization `>= 430` (Characterization ist eine Mindestzahl, kein exakter Sollwert).
- Nach einer Service-Extraktion die Call-Sites wirklich umverdrahten (Dead-Seam-Regression, siehe `docs/Architecture-Refactor.md`, „Lesson Learned: `881ad81`“).
- Session-/Laufzeitdaten liegen unter `%LOCALAPPDATA%\SoD2MapViewer\` (z. B. `session.json`), nicht im Repo.

## Tests / Golden-Regeln
- Characterization-Tests sind Golden-Master-Checks (fixieren aktuelles Verhalten). Bei beabsichtigter Verhaltensänderung passende Checks anpassen/ergänzen und den Refactor-Gate-Floor (`>= N`) sowie Zählstellen in `README.md` / `docs/Architecture-Refactor.md` konsistent halten.
- L10n-Key-Parität (`app/lang_de.json` vs. `app/lang_en.json`) wird in Characterization geprüft; neue UI-Texte/Keys in beiden Dateien pflegen.
- Kein einzelner Test-Filter: SelfTest/Characterization laufen als ganze Programme und liefern bei Fehlern Exit-Code != 0.

## Release / CI-Gotchas
- Release ist tag-getrieben (`.github/workflows/release.yml`): Tag `vX.Y.Z` (oder manueller Dispatch mit Tag) baut/testet, prüft `app/SoD2MapViewer.csproj` `<Version>` == Tag, paketiert `SoD2MapV-<tag>.zip` (ohne `.pdb`) + `SHA256SUMS.txt` und erstellt das GitHub-Release.
- ImageSharp/CUE4Parse-Conversion-Waiver ist abgelöst (Conversion entfernt, Texture-Decode über CUE4Parse-Core + AssetRipper.TextureDecoder, WebP über SkiaSharp). NU1902;NU1903-NoWarn ist aktuell nicht gesetzt; die Datumsprüfung in CI/Release bleibt als Stolperdraht, falls der Waiver wieder eingeführt wird. Details: docs/NuGet-Audit-Waiver.md.
- `nightly-smoke.yml` führt `--smoke-all` nur aus, wenn ein Game-Dir (Secret/Input) vorhanden ist; sonst sauberer Skip.
