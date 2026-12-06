# NuGet-Audit-Waiver (P07)

Stand: 2026-12-06 · **Waiver aufgelöst** — `NoWarn` für `NU1902;NU1903` wurde aus
`app/SoD2MapViewer.csproj` entfernt.

## Auflösung (2026-12-06)

`CUE4Parse-Conversion` wurde vollständig abgelöst und aus dem App-Projekt entfernt.
Damit ist auch die einzige Quelle von `SixLabors.ImageSharp 3.1.12` (transitiv)
aus dem Abhängigkeitsgraphen verschwunden.

- **Verifikation:** `dotnet restore app/SoD2MapViewer.csproj -p:NoWarn= --force -v:m`
  meldet keine `NU1902`/`NU1903`-Warnung mehr. Dasselbe gilt für beide Testprojekte
  (`SoD2MapViewer.SelfTest` und `SoD2MapViewer.Characterization`); deren
  gleichlautendes `NoWarn` wurde ebenfalls entfernt.
  `dotnet list app/SoD2MapViewer.csproj package --include-transitive` enthält weder
  `SixLabors.ImageSharp` noch `CUE4Parse-Conversion` (und damit auch kein
  `SharpGLTF.*`, `Detex` oder `Crunch`).
- **Ersatz für Texture-Dekodierung:** `AssetRipper.TextureDecoder 2.6.2` (MIT,
  abhängigkeitsfrei) für das `--maptex`-Tool; `SkiaSharp 2.88.9` (MIT) bleibt direkt
  referenziert für die eingebetteten WebP-Basemaps.
- **Ersatz für Mesh-Extraktion:** StaticMesh-LOD0 und Landscape-Geometrie lesen nur
  noch Core-CUE4Parse-Daten (`app/Scene3D/MeshConversion.cs`).
- **CI/Release:** Die Datumsprüfung in `.github/workflows/ci.yml` und `release.yml`
  bleibt als Stolperdraht bestehen. Sie schlägt nur noch an, wenn künftig wieder
  `NU1902;NU1903` im csproj steht. Es wird kein neues Waiver-Datum benötigt.

## Historie: Review 2026-12-05 und Nachprüfung 2026-12-06 (überholt)

Vor der Ablösung galt: `CUE4Parse-Conversion 1.2.2.202611` pinnt
`SixLabors.ImageSharp [3.1.12]` (exakt) und `SkiaSharp [2.88.9]` (exakt),
`CUE4Parse 1.2.2.202611` pinnt `Microsoft.Bcl.Memory 9.0.0`.

- `Microsoft.Bcl.Memory` wurde auf **9.0.14** angehoben (Advisory
  `GHSA-73j8-2gch-69rq`, CVE-2026-26127, behoben in 9.0.14). Der transitive Pin
  von CUE4Parse (9.0.0) wird überschrieben.
- `SixLabors.ImageSharp` blieb bei **3.1.12**: 3.2.0 (in der die Advisories
  `GHSA-jjfr-hcj7-qf5w`, `GHSA-v76p-62qx-wwq2`, `GHSA-j3p4-wp97-rph4`,
  `GHSA-j9gm-c75j-xc9q` behoben sind) erfordert eine **kommerzielle
  Six-Labors-Lizenz** (Build-Fehler „No Six Labors license found").
- `CUE4Parse-Conversion` pinnte ImageSharp exakt `[3.1.12]`; ein Upgrade war
  deshalb ohne Lizenzerwerb oder Ablösung nicht möglich.

## Historie: konkrete, damals ausgeblendete Advisories

| Paket | Version | Schweregrad | Advisory |
|---|---|---|---|
| SixLabors.ImageSharp | 3.1.12 | Hoch | GHSA-jjfr-hcj7-qf5w |
| SixLabors.ImageSharp | 3.1.12 | Hoch | GHSA-v76p-62qx-wwq2 |
| SixLabors.ImageSharp | 3.1.12 | Hoch | GHSA-j3p4-wp97-rph4 |
| SixLabors.ImageSharp | 3.1.12 | Hoch | GHSA-j9gm-c75j-xc9q |
| SixLabors.ImageSharp | 3.1.12 | Mittel | GHSA-wmxv-xphr-5c9g |
| SixLabors.ImageSharp | 3.1.12 | Mittel | GHSA-gwg2-r3hj-4w44 |
| ~~Microsoft.Bcl.Memory~~ | ~~9.0.0~~ | ~~Hoch~~ | ~~GHSA-73j8-2gch-69rq~~ (aufgelöst via 9.0.14-Override) |

Alle ImageSharp-Einträge sind mit der Ablösung von `CUE4Parse-Conversion`
entfallen (2026-12-06).

## Regeln

1. Kein blindes Verlängern eines Waivers über einen Review-Termin hinaus.
2. Bei einem CUE4Parse-Update: `dotnet restore -p:NoWarn= --force` prüfen und nur
   tatsächlich nicht behebbare Advisories erneut aufnehmen — mit neuem Datum.
3. Advisories betreffen das Parsen von **Spielassets** (lokal, offline). Keine
   Netzwerkdienste, keine Benutzereingaben aus dem Internet.
4. `SixLabors.ImageSharp` 3.2.0+ erfordert eine kommerzielle Lizenz; vor jedem
   erneuten Hinzufügen prüfen, ob eine freie Alternative existiert.
