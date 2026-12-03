# Architecture: MainForm → Services (Refactor)

Stand: 2026-12-02. Dieses Dokument beschreibt die Struktur nach PR #1
(`defa5a3`) und die Checks des zugehörigen Gates.

## Ziel und Grenzen

`app/MainForm.cs` war die monolithische Schaltzentrale für Kartenlogik, Session,
Export und UI. Ziel der Extraktion: **reine, WinForms-freie Services** in
`app/*.cs` (flach, kein `app/Services/`-Verzeichnis) mit **DTO-Grenzen** —
Records/Input-Typen statt direkter Zugriffe auf Controls. MainForm bleibt der
Kompositions- und UI-Layer; die Services kennen keine `System.Windows.Forms`-
oder `Control`-Typen und sind dadurch headless testbar.

Die Grenze ist bewusst pragmatisch: Es wurde Behavior **nicht** verändert. Die
Characterization-Tests sind Golden-Master-Checks, keine Wunschtests.

## Inventar der 36 extrahierten Bausteine

Alle Dateien liegen direkt in `app/`; Mapper/Planner teilen sich die Datei mit
ihrem DTO.

| Gruppe | Bausteine | Aufgabe (Kurzform) |
|---|---|---|
| **Domäne / Kartenlogik** (7) | `PlayerMapLocator`, `ObjectFilterQuery`, `FavoritesService`, `MapTreeGrouping`, `UmapEditPatchService`, `EditHistoryService`, `SelectionNameCollector` | Spieler→Kachel-Zuordnung, Filter/Favoriten, Baum-Gruppierung, Edit-Patch, History, Auswahlnamen |
| **Session** (4) | `SessionCapture`, `SessionCaptureMapper`, `SessionRestore` (+ `SessionRestoreMapper`), `SessionRestorePlan` (+ `SessionRestorePlanner`) | Persistenz-Abbildung und Start-Restore als DTOs statt Control-Zugriff |
| **Export / Patch** (10) | `CookedTagsPatchService`, `TgcPatchService`, `SitesUmapPatchService`, `SitePakEntryBuilder`, `PakExportPaths`, `ExportSummaryBuilder`, `ExportIssueReporter`, `ExportSaveSpec`, `ExportStatusBuilder`, `ExportOrchestrator` | Cooked-Tags/tgc/Sites-Patches, PAK-Einträge/-Pfade, Export-Status/Summary/Spec, Orchestrierung mit injizierten Ports |
| **Lade-Steuerung** (1) | `MapLoadCoordinator` | CTS/Sequenz-Guard, Stale/Cancel/Exception/Disposed, UI-Re-Enable |
| **SetMap-View** (7) | `SiteEntryBuilder`, `RegionSitesPlanner`, `SetMapSitesPlanner`, `SetMapViewPlanner`, `MapStatusBuilder`, `LegendBuilder`, `MapDisplayHelpers` | Site-/Regions-Einträge, Region-/SetMap-Sites-Plan, Background/Status/Pending-Plan, Statuszeile, Legende, Kompass/Tile/Site-Labels |
| **UI-State** (5) | `EventLogBuffer`, `SelectionRestoreResolver`, `HeightEditPlanner`, `SelectionIndexMapper`, `EditStatusFormatter` | Status-Ringpuffer, Auswahl-Restore-Matches, Höhen-Änderungsplan, Auswahl-Indizes/Primary, Edit-Aktions-Statuszeilen |
| **Character-Position** (2) | `SaveCandidateSelector`, `CharacterPositionResolver` | Savegame-Auswahl per Delegate, reine `world = save - shift`-Berechnung inkl. Statuszeile |

Jede der 36 Service-Klassen hat eine eigene Datei `app/<Name>.cs`. Die rein
internen Mapper/Planner (`SessionCaptureMapper`, `SessionRestoreMapper`,
`SessionRestorePlanner`) sind weitere Einheiten in denselben Dateien.

## Golden-Test-Mapping — 122 Characterization-Checks

`tests/SoD2MapViewer.Characterization` prüft die **12 bestehenden Goldens** und
die extrahierten Service-Semantiken (inkl. der 9 neuen `SelectionIndexMapper`-
Checks):

| Prüfgruppe | Checks | Fixiert |
|---|---|---|
| PakWriter / Golden-PAK | 4 | SHA256, Tail-Magic, Entry-Count, `StripMount` |
| Savegame GVAS | 3 | Dekompression, leerer Root, oversized Header abgelehnt |
| Lz4Linked (malformed) | 2 | truncated/oversized Input |
| SessionState / UpdateChecker | 3 | Null-Normalisierung, Prerelease, `IsNewer` |
| PlayerMapLocator | 1 | direkter Namensmatch + Regions-Inferenz via Tile-Offsets |
| ObjectFilterQuery | 2 | Textfilter, FavoritesOnly + House-Fallback |
| FavoritesService | 2 | Key-Format/Add-Remove, `BuildEntries` (distinct/sort/display) |
| MapDisplayHelpers | 2 | Kompass-Grenzen, LOD-Tilename, Site-Label, Site-Auswahl-Status |
| EditHistoryService | 1 | Format + Cap 200 (`RemoveAt(0)`) |
| UmapEditPatchService | 1 | Edit/Delete-Patch + Failure-Meldung |
| SiteEntryBuilder | 2 | `BuildForRegion`, `BuildForTile` (Label/Count/Skip) |
| RegionSitesPlanner | 5 | No-Tile/No-TGC/Parse-Fehler/Erfolg, exakte Status-Strings, Entries=BuildForRegion |
| SetMapSitesPlanner | 4 | No-TGC, Erfolg mit Pfad/Offset-Durchreichung, read/find throws -> leere Sites-Fallback |
| SetMapViewPlanner | 4 | Background-Info + Status exakt, Pending gültig/null/out-of-range, Region/Asset format |
| MapStatusBuilder | 3 | ohne BG, mit BG/WorldRect, BG ohne Tile-Offset |
| LegendBuilder | 2 | Gruppierung absteigend, leere Eingabe |
| MapTreeGrouping | 2 | Region-Reihenfolge, Other-Fallback, Filter |
| SessionCapture / SessionRestore | 2 | Null-Listen, frische Listen (keine Aliase) |
| SelectionNameCollector | 1 | Duplikate/Reihenfolge, Newline-Text |
| ExportIssueReporter | 1 | >8 Warnungen, >12 Failures, Statuszeile |
| ExportSummaryBuilder | 2 | Install-Hinweise, cooked/site/carried, Titel |
| TgcPatchService / CookedTagsPatchService | 2 | No-op-Pfade ohne Provider |
| SitesUmapPatchService | 2 | Delegate-Fakes, LOD/Site-Filter, ±200f-Match |
| SitePakEntryBuilder | 1 | Provider=null → Status, keine Entries |
| EventLogBuffer | 2 | `[HH:mm:ss]`-Format, erster Append ohne Newline, Cap 200 |
| EditStatusFormatter | 6 | NothingToUndo/Redo, Move/Rotate/Scale/Delete/Height/Undo/Redo exakte Status-Strings |
| ExportOrchestrator | 10 | NoMap/NoEdits/ReadFail/P02 Nein/Ja/ResolveFail/SaveCancel/Erfolg ohne TGC/TGC+cooked/WriteFail, Trace-Reihenfolge, Baseline nur nach Erfolg |
| SelectionRestoreResolver | 4 | case-insensitive, Duplikate, Primary-Fallback, leere Liste |
| HeightEditPlanner | 3 | Delta 0 = no-op, Deleted-Filter, Owner-Linked-Dedupe |
| SelectionIndexMapper | 9 | `FromObjects`: Reihenfolge, Referenzidentität, leere Auswahl, Primary; `FromGrid`: Zeilen, CurrentRow, Fallback, Grenzen |
| SaveCandidateSelector | 4 | 0 Saves öffnet trotzdem den Picker, 1 Save direkt, n per Delegate, Abbruch ohne Status |
| CharacterPositionResolver | 6 | Kalibrierungs-Vorzeichen, `0.#`-Formate, `calNote`/`mapNote`, Case-Insensitive-Map-Match |
| ExportSaveSpec | 2 | Chunk-Dateiname vs. `mod_<name>_P.pak`, Title/Filter |
| ExportStatusBuilder | 5 | ohne TGC/Sites, TGC±cooked, Sites, Kombination, `N0`-Format |
| MapLoadCoordinator | 17 | Erfolg, Stale-Result verworfen, Cancel, Exception-Status, Disposed-Guard, finally-Re-Enable |

Summe dieser Baseline: 12 + 110 = **122**. Das Gate prüft `>= 122` als Minimum —
die Zahl ist bewusst kein Exact-Match, damit neue Checks den Gate nicht brechen.
`PakExportPaths.Resolve` ist nicht direkt charakterisiert (benötigt echten
`DefaultFileProvider`); `PakWriter.StripMount` ist über den Golden abgedeckt.

## Gate: `.github/workflows/refactor-gate.yml`

Läuft bei PRs auf `app/*.cs`, `app/SoD2MapViewer.csproj`, den Testprojekten,
`ci.yml` und dem Gate selbst sowie manuell (`workflow_dispatch`). Der Build
bleibt unverändert; die Testläufe schreiben Ausgabe und Exit-Code in Dateien,
damit die Assertions **immer** laufen und verständliche Fehlermeldungen liefern.

| Assertion | Bedingung | Zweck |
|---|---|---|
| SelfTest | Ergebnis-Zeile vorhanden, Exit 0, `>= 49 bestanden, 0 fehlgeschlagen` | Bestehendes Verhalten bleibt intakt |
| Characterization | Ergebnis-Zeile vorhanden, Exit 0, `>= 122 bestanden, 0 fehlgeschlagen` | Goldens und Service-Semantiken halten |
| WinForms-Freiheit | 33 explizit gelistete Service-Dateien ohne `System.Windows.Forms` / `Control` | Kein Rückfall in UI-abhängige Services |
| MainForm-Größe | `(Get-Content app/MainForm.cs).Count -le 1962` | Wächter gegen erneutes Aufblähen (Baseline nach PR #1) |

Der optionale Karten-Smoke (`--smoke-all`) bleibt manuell, weil CI-Runner das
Spiel nicht installiert haben. Actions sind auf gepinnte SHAs festgelegt.

## Bewusst zurückgestellte Blöcke

| Block | Grund |
|---|---|
| `MainForm`-Konstruktor | Dichte UI-Wiring (Controls, Events, Toolbar) — Extraktion hätte hohen Rewire-Aufwand ohne Testgewinn |
| `LoadMapPathAsync` | Async-Ladekette mit Progress/Status-Callbacks direkt in Controls |
| `ExportModPakAsync` | Langer Export-Flow mit Dialogen und vielen Patch-Schritten; zuerst die Patch-Services isoliert |
| `SetMap`-UI | Tree-/Canvas-Aktualisierung bleibt WinForms-nah; reine Berechnung ist bereits in `SiteEntryBuilder`/`MapStatusBuilder` |
| Selection-Sync (2D/3D/Grid) | Drei Views teilen mutable Auswahl; Trennung wäre ein eigenes Refactor mit eigenem Golden-Test |

## Lesson Learned: `881ad81`

Commit `03ae160` hatte beim Extrahieren versehentlich die Inline-Varianten von
`FindBestMapForPlayer`, `ApplyFilter` und Favoriten-Logik in MainForm wieder-
hergestellt, während die neuen Services ungenutzt blieben (tote Seams).
`881ad81` ("refactor: rewire dead service seams in MainForm") hat die Call-Sites
auf `PlayerMapLocator`, `ObjectFilterQuery`, `FavoritesService` (und
`MapTreeGrouping`) zurückverdrahtet — ohne Verhaltensänderung.

**Daraus:** Nach jeder Extraktion prüfen, dass die Call-Sites wirklich den
Service aufrufen. Die Characterization deckt Semantik ab, der WinForms-Check
die Dateien — die Verdrahtung selbst bleibt eine manuelle Review-Pflicht.
