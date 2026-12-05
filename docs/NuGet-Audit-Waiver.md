# NuGet-Audit-Waiver (P07)

Stand: 2026-12-05 · **Review-Termin: 2026-12-19 (abgeschlossen)**

## Ergebnis des Reviews (2026-12-05)

- `Microsoft.Bcl.Memory` wurde auf **9.0.14** (explizite PackageReference) angehoben — Advisory
  `GHSA-73j8-2gch-69rq` (CVE-2026-26127, fixed in 9.0.14) damit aufgelöst. Der transitive Pin
  von CUE4Parse (9.0.0) wird überschrieben.
- `SixLabors.ImageSharp` **bleibt bei 3.1.12**. Version 3.2.0 (in der die Advisories
  `GHSA-jjfr-hcj7-qf5w`, `GHSA-v76p-62qx-wwq2`, `GHSA-j3p4-wp97-rph4`, `GHSA-j9gm-c75j-xc9q`
  behoben sind) erfordert ab 3.2.0 eine **kommerzielle Six-Labors-Lizenz** (Build-Fehler
  „No Six Labors license found"). Ein Upgrade ist daher ohne Lizenzerwerb nicht möglich.
- `CUE4Parse` bleibt bei `1.2.2.202611`; ein Upgrade auf `1.2.2.202612` wurde nicht getestet,
  da die ImageSharp-Lizenzblockade unabhängig davon besteht.
- **Konsequenz:** `NoWarn=NU1902;NU1903` bleibt für die **ImageSharp 3.1.12**-Advisories bestehen.
  Die Waiver-Regeln (kein blindes Verlängern; bei CUE4Parse-Update `NoWarn` entfernen und neu
  prüfen) gelten weiter. Risiko bleibt begrenzt: lokale Offline-Asset-Parsing, keine
  Netzwerkdienste, keine Benutzereingaben aus dem Internet.

## Warum (Ausgangslage)

`CUE4Parse 1.2.2.202611` pinnt `Microsoft.Bcl.Memory 9.0.0` und `SixLabors.ImageSharp 3.1.12`.
Ein Upgrade würde den Parser brechen bzw. (ab 3.2.0) eine Lizenz erfordern, deshalb sind die
bekannten Advisories vorübergehend per `NoWarn` (NU1902/NU1903) ausgeblendet. **Das Audit selbst
ist wieder aktiv** — neue Advisories anderer Pakete erscheinen weiterhin.

## Konkrete, aktuell ausblendete Advisories

| Paket | Version | Schweregrad | Advisory |
|---|---|---|---|
| SixLabors.ImageSharp | 3.1.12 | Hoch | GHSA-jjfr-hcj7-qf5w |
| SixLabors.ImageSharp | 3.1.12 | Hoch | GHSA-v76p-62qx-wwq2 |
| SixLabors.ImageSharp | 3.1.12 | Hoch | GHSA-j3p4-wp97-rph4 |
| SixLabors.ImageSharp | 3.1.12 | Hoch | GHSA-j9gm-c75j-xc9q |
| SixLabors.ImageSharp | 3.1.12 | Mittel | GHSA-wmxv-xphr-5c9g |
| SixLabors.ImageSharp | 3.1.12 | Mittel | GHSA-gwg2-r3hj-4w44 |
| ~~Microsoft.Bcl.Memory~~ | ~~9.0.0~~ | ~~Hoch~~ | ~~GHSA-73j8-2gch-69rq~~ (aufgelöst via 9.0.14-Override) |

## Regeln

1. Kein blindes Verlängern des Waivers über den Review-Termin hinaus.
2. Bei einem CUE4Parse-Update: `NoWarn` entfernen, `dotnet restore` prüfen, nur noch tatsächlich
   nicht behebbare Advisories erneut aufnehmen — mit neuem Datum.
3. Die Advisories betreffen das Parsen von **Spielassets** (lokal, offline). Keine Netzwerkdienste,
   keine Benutzereingaben aus dem Internet.
4. ImageSharp 3.2.0+ erfordert eine kommerzielle Lizenz — vor jedem Upgrade prüfen, ob eine
   freie Alternative (z. B. neuere CUE4Parse-Version mit ImageSharp 3.1.x) verfügbar ist.
