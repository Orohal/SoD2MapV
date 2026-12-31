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

## Inventar der extrahierten Bausteine

Alle Dateien liegen direkt in `app/`; Mapper/Planner teilen sich die Datei mit
ihrem DTO.

| Gruppe | Bausteine | Aufgabe (Kurzform) |
|---|---|---|
| **Domäne / Kartenlogik** (7) | `PlayerMapLocator`, `ObjectFilterQuery`, `FavoritesService`, `MapTreeGrouping`, `UmapEditPatchService`, `EditHistoryService`, `SelectionNameCollector` | Spieler→Kachel-Zuordnung, Filter/Favoriten, Baum-Gruppierung, Edit-Patch, History, Auswahlnamen |
| **Session** (4) | `SessionCapture`, `SessionCaptureMapper`, `SessionRestore` (+ `SessionRestoreMapper`), `SessionRestorePlan` (+ `SessionRestorePlanner`) | Persistenz-Abbildung und Start-Restore als DTOs statt Control-Zugriff |
| **Export / Patch** (10) | `CookedTagsPatchService`, `TgcPatchService`, `SitesUmapPatchService`, `SitePakEntryBuilder`, `PakExportPaths`, `ExportSummaryBuilder`, `ExportIssueReporter`, `ExportSaveSpec`, `ExportStatusBuilder`, `ExportOrchestrator` | Cooked-Tags/tgc/Sites-Patches, PAK-Einträge/-Pfade, Export-Status/Summary/Spec, Orchestrierung mit injizierten Ports |
| **Lade-Steuerung** (3) | `MapLoadCoordinator`, `MapLoadSafetyPlanner`, `MapPathCatalog` | CTS/Sequenz-Guard, Stale/Cancel/Exception/Disposed, UI-Re-Enable; defensive RootComponent-/Index-Guards für den Map-Parse; deduplizierter, sortierter `.umap`-Katalog aus Provider-Keys |
| **SetMap-View** (7) | `SiteEntryBuilder`, `RegionSitesPlanner`, `SetMapSitesPlanner`, `SetMapViewPlanner`, `MapStatusBuilder`, `LegendBuilder`, `MapDisplayHelpers` | Site-/Regions-Einträge, Region-/SetMap-Sites-Plan, Background/Status/Pending-Plan, Statuszeile, Legende, Kompass/Tile/Site-Labels |
| **UI-State** (10) | `EventLogBuffer`, `SelectionRestoreResolver`, `HeightEditPlanner`, `SelectionIndexMapper`, `EditStatusFormatter`, `NudgeMapper`, `CameraMoveMapper`, `ShortcutResolver`, `StatusSeverityPlanner`, `TreeViewExpansionPlanner` | Status-Ringpuffer, Auswahl-Restore-Matches, Höhen-Änderungsplan, Auswahl-Indizes/Primary, Edit-Aktions-Statuszeilen, 3D-Nudge-Tasten (WASD/Z) -> Weltachsen-Delta, 3D-Kamera-Tasten (Alt+WASD/Z/Y) -> Kamera-Delta (rein), Shortcut-Scope-Matrix (Text-Input/3D-Viewport/Modifier) -> Aktions-DTO (rein), Severity->Farbe für Statuslabel (Info/Warn/Error, rein) |
| **Accessibility/Policy** (1) | `AccessibilityPolicyPlanner` | Reine A11y-Label-Policy (Normalize/ForControl/ForToggle/ForFavorite) — WinForms-frei, deterministisch |
| **Scene/3D** (13) | `MeshVisibilityPlanner`, `ScenePickGuard`, `ScenePickResolver`, `SceneExpansionPlanner`, `Player3DMarkerPlanner`, `MeshCachePolicyPlanner`, `CanvasSpatialIndex`, `MeshTransformGuard`, `PickIdCodec`, `LandscapeLayerPlanner`, `MapDisplayTransform`, `TextureMipSource`, `MeshConversion` | Mesh-Sichtbarkeits-Policy (VisibleOnly/WholeMap, Skip-Kategorien, AssetState Solid/Unknown/Rejected, Referenz-Selektion, Fallback-Marker-Policy) + 3D-Picking-Guard (WholeMap nur 2D-sichtbare Objekte selektierbar) + 3D-Fallback-Pick-Resolver (Screen-Distanz, behind-camera-Filter, Tiefen-Tie-Break) + Scene-Expansion-Plan (Prefab/Instanced/Foliage/Landscape, Budget/Priorisierung, WholeMap + selektierte Owner in VisibleOnly) + Mesh-Cache-LRU-Policy (Accept/Evict/ResultingBytes, deterministisch) + Canvas-Spatial-Index (Grid, Query/Build/Clear, deterministisch, WinForms-frei) + Mesh-Transform-Guard (Scale-Clamp Extreme, NaN/Inf->1, Quaternion-Normalisierung/Degenerat->Identity) + Pick-ID-Codec (1-basierte 24-Bit GPU-Pick-IDs ohne Versatz) + Landscape-Layer-Auswahl (Top-4, Normalisierung, Token-Matching Layer->Texturparameter, deterministisch) + Owner-relative Anzeige-Transformation (UE-FTransform-Komposition, Zyklus-/Self-Owner-Guard, Fallback auf lokale Werte; Editierwerte bleiben relativ) + externe Texture-Mip-Auswahl (Mip-Kandidaten nach Größen-Cap, Range-Guard gegen die Archivlänge inkl. Fast-Path, generischer `.ubulk`-Fallback; im SelfTest abgedeckt) + Mesh-Konvertierung (StaticMesh-LOD0, Landscape-Heightmap/Weightmaps, Spline-Segment-Deformation) |
| **Character-Position** (3) | `SaveCandidateSelector`, `CharacterPositionResolver`, `PlayerStartupPlanner` | Savegame-Auswahl per Delegate, reine `world = save - shift`-Berechnung inkl. Statuszeile, Start-Plan fuer zuletzt verwendeten Save (Tile/Baum, kein Marker-Autostart) |
| **Region/Multi-Tile** (10) | `RegionMapPlanner`, `TileWorldProjector`, `CrossTileSelectionMapper`, `RegionCompositePlanner`, `RegionTileLoadCoordinator`, `RegionEditRouter`, `RegionDisplayPlanner`, `GridRowCapPlanner`, `RegionGridCapPlanner`, `RegionStabilityPlanner` | Reine Region/Tile-Planung, Tile↔World-Offset-Projektion, tile-übergreifende Objekt-Refs/Restore, reiner Region-Composit-Plan (Tile-Status + World-Projektion + tile-qualifizierte Auswahl), reiner Edit-Router (pro Quell-Tile, Deleted-Vorrang, kein Cross-Tile-Patch), reiner Region-Display-Plan (ObjectsByTile gruppiert, Warnings kopiert, WorldX/Y unverändert, DisplayPosition), generischer Grid-Cap-Plan (Limit/DisplayedCount/Status) für große Objektlisten, Regions-Grid-Cap als kompatibler Wrapper, Region-Stability-Policy (Publish-Guard + NaN/Inf-Skip-Status, rein). |
| **Background/Calibration** (1) | `BackgroundFitPlanner` | Reiner Auto-Fit-Planer (Masken-Rasterisierung/Distanztransform, 4 Orientierungen, Scale/Offset-Suche) für Hintergrund-Kalibrierung — UI übernimmt nur per Preview/Bestätigung. |
| **Config / Validation** (3) | `AppDataPathPlanner`, `AesKeyValidator`, `L10nKeyAudit` | LocalAppData-Pfadplanung/Migration für Override-Dateien, AES-Hex-64-Validierung, L10n-Key-Paritäts-Audit (de/en) |

Jede Service-Klasse hat eine eigene Datei `app/<Name>.cs`. Die rein
internen Mapper/Planner (`SessionCaptureMapper`, `SessionRestoreMapper`,
`SessionRestorePlanner`) sind weitere Einheiten in denselben Dateien.

## Golden-Test-Mapping - 426 Characterization-Checks

`tests/SoD2MapViewer.Characterization` prüft die **12 bestehenden Goldens** und
die extrahierten Service-Semantiken (inkl. der 9 neuen `SelectionIndexMapper`-
Checks):

| Prüfgruppe | Checks | Fixiert |
|---|---|---|
| PakWriter / Golden-PAK | 4 | SHA256, Tail-Magic, Entry-Count, `StripMount` |
| Savegame GVAS | 3 | Dekompression, leerer Root, oversized Header abgelehnt |
| Lz4Linked (malformed) | 2 | truncated/oversized Input |
| SessionState / UpdateChecker | 3 | Null-Normalisierung, Prerelease, `IsNewer` |
| PlayerMapLocator | 7 | direkter Namensmatch + Regions-Inferenz; Containment vor Toleranz-Fallback, Repro x2_y2, Namensmatch-Priorität, Determinismus, TileExtent |
| ObjectFilterQuery | 2 | Textfilter, FavoritesOnly + House-Fallback |
| FavoritesService | 2 | Key-Format/Add-Remove, `BuildEntries` (distinct/sort/display) |
| MapDisplayHelpers | 2 | Kompass-Grenzen, LOD-Tilename, Site-Label, Site-Auswahl-Status |
| EditHistoryService | 1 | Format + Cap 200 (`RemoveAt(0)`) |
| UmapEditPatchService | 1 | Edit/Delete-Hide-Patch + Failure-Meldung |
| Delete-Hide (UmapPatcher) | 6 | Nur XYZ-Location-Patch (X/Y pristine, Z=-5.000.000), Multi-Hit+Warn, Pattern-not-found ohne Zeroing, HasTransform/OOB-Fehler, Konstante |
| SiteEntryBuilder | 2 | `BuildForRegion`, `BuildForTile` (Label/Count/Skip) |
| RegionSitesPlanner | 5 | No-Tile/No-TGC/Parse-Fehler/Erfolg, exakte Status-Strings, Entries=BuildForRegion |
| SetMapSitesPlanner | 4 | No-TGC, Erfolg mit Pfad/Offset-Durchreichung, read/find throws -> leere Sites-Fallback |
| SetMapViewPlanner | 4 | Background-Info + Status exakt, Pending gültig/null/out-of-range, Region/Asset format |
| MapStatusBuilder | 3 | ohne BG, mit BG/WorldRect, BG ohne Tile-Offset |
| LegendBuilder | 2 | Gruppierung absteigend, leere Eingabe |
| MapTreeGrouping | 2 | Region-Reihenfolge, Other-Fallback, Filter |
| MapPathCatalog | 3 | exakte/case-insensitive Duplikate kollabiert (LOD bleibt), null/leer/nicht-.umap ignoriert, leerer Input |
| SessionCapture / SessionRestore | 4 | Null-Listen, frische Listen (keine Aliase), LastPlayerSavePath Roundtrip gesetzt/null |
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
| NudgeMapper | 8 | WASD/Z Weltachsen-Delta (100 cm / Shift 10 cm), Shift+Z runter, unbekannt/null, case-insensitive |
| CameraMoveMapper | 8 | Alt+WASD/Z/Y Kamera-Delta (2m / Shift 0.5m), Richtungen rechts/hoch/vorwärts, unbekannt/null, case-insensitive |
| ShortcutResolver | 11 | Scope-Matrix: Text-Input blockt M/F/Ctrl+Z/Delete und 3D-Navigation, 3D-Navigation nur View3D+fokussiert (Alt=Kamera, sonst Nudge), Ctrl+Z/Y=Undo/Redo, Escape=CancelTransform-vs-ClearSelection, +/- nur View3D, ungemappte Tasten None |
| MeshVisibilityPlanner | 12 | kein Mesh / NonVisual / Deleted+NoTransform+NaN / Unknown+Solid+Rejected / Referenz-Selektion / VisibleOnly-vs-WholeMap(null) / Reihenfolge+Stats / leere Eingabe / WholeMap+Unknown ohne Fallback-Marker / Default-Policy |
| ScenePickGuard | 3 | null -> false, VisibleOnly immer selektierbar, WholeMap nur Referenz-Treffer in 2D-visible (Namens-Zwilling false) |
| ScenePickResolver | 9 | nächster Screen-Treffer, Tie-Break nach Tiefe (kleineres ClipW), behind-camera/invalid ignoriert, außerhalb Radius null, null-Objekt ignoriert, leer null, Welt-Distanz-Schranke (fern verworfen, nah erlaubt, exakter Ursprung immer erlaubt) |
| PickIdCodec | 3 | 1-basierte Pick-ID Round-Trip ohne Versatz (Regression Off-by-one), Byte-Grenzen/24-Bit-Max, 0 bleibt Hintergrund |
| Player3DMarkerPlanner | 7 | World->Render (ToRender-Konvention), Tile-Offset, null-Koordinaten -> null, Size/Default, Determinismus, NaN/Infinity pass-through |
| SceneExpansionPlanner | 21 | VisibleOnly ohne Auswahl leer (ohne Landscape); VisibleOnly+selektierter expandierbarer Prefab expandiert; nicht-expandierbar leer; IsExpandable (Prefab/Instanced/Foliage), uncached Request, cached+ready Instances, assetReady=false pending, Owner/Node-Budget, Selektions-/Distanz-Priorität, Determinismus+Tie-Breaker, Deleted/!HasTransform/NaN gefiltert, Landscape-Actor expandierbar (ClassName, leerer MeshPath) + WholeMap-Owner-Request, Landscape immer Kandidat (VisibleOnly ohne Auswahl, cached+ready und uncached), Landscape zuerst + ohne Owner-Budget (13 nähere Prefabs -> 12 + Landscape), Landscape-Cap (8 -> 6 nächste, Prefab-Budget unberührt, gecachte jenseits Cap ohne Instanzen) |
| LandscapeLayerPlanner | 8 | Top-4 bei 6 Layern + Normalisierung (Summe 1), deterministischer Tie-Break nach Allokationsreihenfolge, fehlende Weightmap -> erster Layer dominant, NaN/Inf/negativ -> 0, Token-Matching (grass/dirt/rock/exposed/hill/gravel/scrub/water), Textur-Fallback PM_Diffuse/Diffuse/erste, Vertex-Blend normalisiert + Guard, BGRA/RGBA-Kanal-Mapping |
| MeshCachePolicyPlanner | 6 | Fit ohne Eviction, LRU-Eviction (oldest first), incoming>max reject, Tie-Breaker Ordinal Key, ungültige max/incoming defensiv, leere Entries deterministisch || SelectionIndexMapper | 9 | `FromObjects`: Reihenfolge, Referenzidentität, leere Auswahl, Primary; `FromGrid`: Zeilen, CurrentRow, Fallback, Grenzen |
| SaveCandidateSelector | 4 | 0 Saves öffnet trotzdem den Picker, 1 Save direkt, n per Delegate, Abbruch ohne Status |
| SessionLayout (Capture/Restore) | 5 | Layout-Felder (3 Ratios + 4 Bools) Round-Trip, null behält Defaults, Ratio-Clamp 0..100 (150/-10/0), corrupt Values kein Crash, SessionRestoreMapper Snapshot |
| CharacterPositionResolver | 6 | Kalibrierungs-Vorzeichen, `0.#`-Formate, `calNote`/`mapNote`, Case-Insensitive-Map-Match |
| PlayerStartupPlanner | 8 | Kein letzter Save -> Session-Map, Save+Pos+bestMap -> Player-Tile laden, bestMap==lastMapPath kein Load aber Tile, kein Breadcrumb/kein Match Fallback, SavePath durchgereicht, deterministisch, defensiv null/leer |
| ExportSaveSpec | 2 | Chunk-Dateiname vs. `mod_<name>_P.pak`, Title/Filter |
| ExportStatusBuilder | 5 | ohne TGC/Sites, TGC±cooked, Sites, Kombination, `N0`-Format |
| MapLoadCoordinator | 17 | Erfolg, Stale-Result verworfen, Cancel, Exception-Status, Disposed-Guard, finally-Re-Enable |
| MapLoadSafetyPlanner | 6 | IsValidComponentIndex (1/0/count+1/negativ), no/null RootComponent, Export out-of-range, Export gültig, Import-Root |
| RegionMapPlanner | 10 | Region-Match/LOD/x-y/Sortierung/Warnungen/Fallback, deterministisch |
| TileWorldProjector | 10 | FromModel(null)->Default, Offset/No-Offset-Frame, World/Local-Roundtrip, Identity ohne Offset, NaN/Infinity-Pass-Through |
| CrossTileSelectionMapper | 6 | Refs+Reihenfolge, Tile-Pfad trennt Namens-Zwillinge, ExportIndex vor Name, Fallback, Skip+Primary |
| RegionCompositePlanner | 11 | Tile-Status/Reihenfolge, World-Offset-Projektion ohne Objektmutation, missing/error, tile-qualifizierte Auswahl (Index vor Name), Duplicate-Warnung, null/leer, Determinismus, NaN/Infinity, Owner-relatives Kind (komponiert tile-lokal + Offset, lokale Werte unverändert) |
| RegionTileLoadCoordinator | 10 | Sequenzieller Multi-Tile-Load: Erfolg/Reihenfolge, Teilfehler isoliert, Cancel/Stale verwerfen, disposed vor/waehrend Load, OCE, leere/null-Pfade, CTS-Dispose |
| RegionEditRouter | 10 | Reiner Edit-Router pro Quell-Tile: Editable/NeedsSourceTileLoad/Blocked, Deleted-Vorrang, fehlender Source-Tile-Warnung+Route, Composite-Reihenfolge, Determinismus, null/leer defensiv |
| RegionDisplayPlanner | 6 | Gruppierung nach Tile (Reihenfolge stabil), case-insensitiver Key, Warnings kopiert (nicht aliasiert), null/leer defensiv, WorldX/Y unverändert + DisplayPosition |
| RegionGridCapPlanner | 6 | DefaultLimit, Cap bei 100000, exakt am Limit, unter Limit, 0/negativ defensiv leer, Custom-Limit |
| GridRowCapPlanner | 6 | DefaultLimit, Cap bei 100000, exakt am Limit, unter Limit, 0/negativ defensiv leer, Custom-Limit |
| RegionStabilityPlanner | 7 | Publish-Guard (regionMode/cancelled/disposed/loadInProgress), NaN/Inf-View-Skip zaehlt + Status, null-Views defensiv, deterministisch |
| BackgroundFitPlanner | 8 | DefaultMaskWidth-Konstante, Roundtrip identity/flipX/flipY/flipXY (Mode+Scale/Offset), leere Sites -> Sentinel ohne Throw, Determinismus, Existing-Start bleibt in Toleranz |
| BackgroundFit-WeightedAnchors | 8 | Konstanten (Site/Actor-Weight), ExtraAnchors-konsistenter Fit, Sites-Dominanz bei abweichenden Extras, ScoreCalibration korrekt<verschoben und extrasensitiv, leere ExtraAnchors unverändert, Determinismus, null/leere Anker defensiv (+inf) |
| BgMap.SourceFlipFor | 4 | Bitmap col0=Widget-minX/row0=Widget-maxY: kein Flip bei positiver Skala, Y-Flip nur bei negativer Y-Skala (Screen-Y ist invertiert zur Welt-Y), X/Y kombiniert |
| AppDataPathPlanner | 5 | existing-local, migrate-from-base, new-local, beide vorhanden, null/leer defensiv |
| AesKeyValidator | 2 | 64 Hex gültig, 63/65/ungültig/null/leer abgelehnt |
| L10nKeyAudit | 7 | 6 Golden (vorhanden/fehlend-de/fehlend-en/unused/null+leer/deterministisch+sortiert) + 1 echter Datei-Paritäts-Check (`app/lang_de.json` + `app/lang_en.json` vs. `L10n.T`-Literale in `app/*.cs`; Missing = Fail, Unused = Info) |
| UmapPatcher NaN/Inf-Guard | 1 | `PatchLocation` NaN/Infinity -> Fehler + Daten unverändert; finite Replacement weiter gültig |
| AccessibilityPolicyPlanner | 6 | Normalize (Mnemonic/Ellipsis/Trim/leer), ForControl (null/Tooltip/leer), ForToggle (aktiv/inaktiv + Hint), ForFavorite (Stern/Description), Determinismus |
| StatusSeverityPlanner | 4 | ForeColor(Info/Warn/Error) unterschiedlich, Error=IndianRed, Warn=Goldenrod, deterministisch |
| TreeViewExpansionPlanner | 4 | BuildPath(Root/Child, Whitespace->#index) + ToSet-Dedupe |
| CanvasSpatialIndex | 6 | Build/Query (3 Punkte + Rect), leeres Rect, Dedup gleicher Punkt/anderer Index, Clear leert Count+Query, cellSize<=0 defensiv kein Crash/korrekte Counts |
| MeshTransformGuard | 6 | GuardScale (Clamp Extremwerte, NaN->1, Infinity->1, pass-through in-range), GuardQuaternion (Normalisierung, degeneriert->Identity, non-finite->Identity) |
| MapDisplayTransform | 8 | Owner-Translation, Owner-Rotation 90°, Owner-Skalierung, fehlender Owner -> unverändert, Self-Owner-Guard, Owner-Zyklus-Guard, Ancestor-Kette, NaN-Owner -> Fallback ohne NaN |
Summe dieser Baseline: 12 + 393 + 1 (Override) = **414**. Das Gate prüft `>= 401` als Minimum -
Der 3D-Nudge im Viewport (WASD/Z, nur bei fokussiertem 3D-Viewport, Weltachsen, Shift=10 cm / normal 100 cm, Shift+Z nach unten) ist damit golden-getestet.
die Zahl ist bewusst kein Exact-Match, damit neue Checks den Gate nicht brechen.
`PakExportPaths.Resolve` ist nicht direkt charakterisiert (benötigt echten
`DefaultFileProvider`); `PakWriter.StripMount` ist über den Golden abgedeckt.

## Gate: `.github/workflows/refactor-gate.yml`

Läuft bei Pushes auf `main`, bei PRs auf `app/*.cs`, `app/SoD2MapViewer.csproj`,
den Testprojekten, `ci.yml` und dem Gate selbst sowie manuell
(`workflow_dispatch`). Der Build
bleibt unverändert; die Testläufe schreiben Ausgabe und Exit-Code in Dateien,
damit die Assertions **immer** laufen und verständliche Fehlermeldungen liefern.

| Assertion | Bedingung | Zweck |
|---|---|---|
| SelfTest | Ergebnis-Zeile vorhanden, Exit 0, `>= 49 bestanden, 0 fehlgeschlagen` | Bestehendes Verhalten bleibt intakt |
| Characterization | Ergebnis-Zeile vorhanden, Exit 0, `>= 394 bestanden, 0 fehlgeschlagen` | Goldens und Service-Semantiken halten |
| WinForms-Freiheit | 68 explizit gelistete Service-Dateien ohne `System.Windows.Forms` / `Control` | Kein Rückfall in UI-abhängige Services |
| MainForm-Größe | `(Get-Content app/MainForm.cs).Count -le 1962` | Wächter gegen erneutes Aufblähen (Baseline nach PR #1) |

Der optionale Karten-Smoke (`--smoke-all`) bleibt manuell, weil CI-Runner das
Spiel nicht installiert haben. Actions sind auf gepinnte SHAs festgelegt.

## Bewusst zurückgestellte Blöcke

| Block | Grund |
|---|---|
| `MainForm`-Konstruktor | Dichte UI-Wiring (Controls, Events, Toolbar) - Extraktion hätte hohen Rewire-Aufwand ohne Testgewinn |
| `SetMap`-UI-Glue | Canvas/Combo-Zuweisungen, `SelectSiteByIndex`, `ApplyFilter`/`RenderLegend`/Restore/Refresh/Save bleiben WinForms-nah; reine Planung ist in `SetMapSitesPlanner`/`SetMapViewPlanner`/`MapStatusBuilder` |
| `ExportModPakAsync`-Adapter | Dialog-/Datei-I/O-Ports bleiben in MainForm; Ablaufentscheidung ist in `ExportOrchestrator` extrahiert |
| `LoadMapPathAsync`-Wrapper | CTS/Sequenz-Guard ist in `MapLoadCoordinator`; MainForm verdrahtet nur UI-Callbacks |
| Selection-Sync (2D/3D/Grid) | Reentranz und View-Mutation bleiben WinForms-nah; Index-/Primary-Mapping ist in `SelectionIndexMapper` |

`MainForm` ist `partial`; die Regions-UI (Toolbar/Display-State/Routing/Filter) liegt in `app/MainForm.Region.cs` (WinForms-nah, bewusst nicht in der WinForms-frei-Liste).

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

## Baseline-Akzeptanz (03.12.2026)

Der Refactor-Stand wurde als neuer main-Baseline akzeptiert.

- **Commit:**  1015fa (ci: run refactor-gate on push to main)
- **CI:** grün (47105778869)
- **Refactor-Gate:** grün auf Push (47105778601), zusätzlich manuell verifiziert
- **Gates:** Build 0 Fehler, 49/49 SelfTest, 122/122 Characterization
- **Gate-Regeln:** >=122 Characterization, 33 WinForms-freie Services, MainForm.cs <= 1962 (aktuell 1770)
- **Manueller Smoke-Test:** bestanden (Start/Laden, MapLoad-Race, Sites/Region, 2D-Edit/Undo, Export inkl. No-Edits/Cancel/Normalpfad, 3D/Mesh/Character, Session-Restore)
- **Nicht Teil der Baseline:** .vscode/settings.json, rtefakte.JPG (lokal/untracked, unverändert)

**Bekannte Restrisiken:** keine volle WinForms-UI-Integrationstestung; Export-Datei-I/O im Orchestrator-Test über Ports gemockt; 890-Map-Smoke nur opt-in mit lokalem Spieleverzeichnis; Refactor-Gate WinForms-Check ist regex-basiert.


## Zwischenstand (05.12.2026, historischer Checkpoint): Lesart A — reine Bausteine fertig

Der Stand wurde nach dem Release `v0.7.5` (`c9a4314`) fortgeschrieben. **Es ist kein neues Release erstellt worden.** Die folgenden Zahlen sind der Stand dieses Checkpoints (historisch).

- **HEAD:** `597b8ba` (`refactor: add RegionEditRouter (Lesart A, pure)`)
- **Commits seit Release:** `b73629e` (WASD/Z-Nudge + Site-Fit-Zoom), `9811cdf` (opt-in WholeMap-3D), `3ac2193` (budgetierte Scene-Expansion), `cb78a8f` (pure Planer), `0f41a25` (`RegionCompositePlanner`), `40c2a39` (`RegionTileLoadCoordinator`), `597b8ba` (`RegionEditRouter`)
- **CI/Refactor-Gate:** grün auf Push (`597b8ba`)
- **Gates:** Build 0 Fehler, 49/49 SelfTest, **205/205 Characterization**
- **Gate-Regeln:** `>=205` Characterization, 43 WinForms-freie Services, Inventar 46 Bausteine, `MainForm.cs <= 1962` (aktuell 1800)
- **Lesart-A-Bausteine (alle rein, golden-first, ohne UI-Wiring):** `RegionMapPlanner`, `TileWorldProjector`, `CrossTileSelectionMapper`, `RegionCompositePlanner`, `RegionTileLoadCoordinator`, `RegionEditRouter`
- **3D-Erweiterungen (bereits verdrahtet, opt-in):** `MeshVisibilityPlanner`, `ScenePickGuard`, `SceneExpansionPlanner`; WholeMap-Modus standardmäßig aus, körperlose Actoren erzeugen keine 3D-Marker/Meshes
- **Nächster offener Schritt:** UI-Wiring für Lesart A — Regionsknoten lädt Basis-Tiles, zeigt den Compositverbund, Bearbeitung wird über `RegionEditRouter` auf das Quell-Tile geroutet. Erster Schritt mit sichtbarer Verhaltensänderung (opt-in; Einzel-Tile-Default bleibt).
- **Nicht Teil des Stands:** `.vscode/settings.json`, `artefakte.JPG` (lokal/untracked, unverändert)
