# Windows 10 HDR Calibration Tool

HDR-Kalibrierung für Windows 10, angelehnt an die „Windows HDR Calibration“-App, die es nur für Windows 11 gibt.
Eine einzelne EXE ohne weitere Abhängigkeiten. Die Oberfläche ist deutsch.

## Was es macht

In vier Schritten werden mit HDR-Testbildern ermittelt:

1. Schwarzwert
2. Spitzenhelligkeit auf kleiner Fläche (10 %)
3. Helligkeit im Vollbild
4. Farbsättigung (optional, 80–150 %)

Das Ergebnis wird als ICC-Profil mit `MHC2`-Tag installiert und dem Bildschirm als HDR-Profil zugeordnet.
Nach dem Speichern liest das Programm die Werte aus DXGI zurück und zeigt an, ob Windows sie übernommen hat.

## Voraussetzungen

- Windows 10 Version 2004 oder neuer, 64 Bit
- Bildschirm und Grafikkarte mit eingeschaltetem HDR

Microsoft dokumentiert die verwendeten `ColorProfile…`-Funktionen erst ab Build 20348. In Windows 10 22H2 (19045) sind sie vorhanden.

## Bauen und starten

`build.cmd` ausführen. Es nutzt den C#-Compiler, der mit Windows geliefert wird. Danach `Windows10HdrCalibrationTool.exe` starten.

Bedienung: Maus oder `←`/`→` (mit Umschalt grob), `Enter` weiter, `Rücktaste` zurück, `Esc` beendet.

Vor dem Kalibrieren dynamisches Tone-Mapping am Bildschirm ausschalten oder HGiG wählen. Sonst verschwindet das Muster nie oder zu spät.

## Entfernen

Programm starten und „Kalibrierung entfernen“ wählen. Das Profil bitte nicht von Hand löschen:
Windows behält die zuletzt geladenen Werte sonst bei. Das Programm lädt deshalb vor dem Entfernen die Originalwerte zurück.

## Tests

- `Windows10HdrCalibrationTool.exe --bilder <Ordner>` rendert alle Seiten unsichtbar und schreibt PNGs und Messwerte.
- `Windows10HdrCalibrationTool.exe --selbsttest <Datei>` installiert kurz ein Testprofil, prüft, ob Windows die Werte übernimmt, und entfernt es wieder.
