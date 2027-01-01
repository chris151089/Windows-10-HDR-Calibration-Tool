# Windows 10 HDR Calibration Tool

HDR-Kalibrierung für Windows 10, angelehnt an die „Windows HDR Calibration“-App, die es nur für Windows 11 gibt.
Eine einzelne EXE ohne weitere Abhängigkeiten. Die Oberfläche ist deutsch.

## Was es macht

In sechs Schritten mit eigenen Testbildern:

1. Schwarzwert
2. Spitzenhelligkeit auf kleiner Fläche (10 %)
3. Helligkeit im Vollbild
4. Farbsättigung (optional, 80–150 %)
5. Desktop-Helligkeit: derselbe Wert wie „Helligkeitsbalance für SDR-Inhalte“ in Windows
6. Desktop-Gamma (optional, standardmäßig aus): Gamma 1,8 bis 2,6 (Standard 2,2) statt der sRGB-Kurve

Sättigung und Gamma wirken auf das ganze Bild, auch auf HDR-Spiele und HDR-Filme.
Die Gamma-Korrektur gilt für die eingestellte Desktop-Helligkeit. Wird diese später in Windows geändert, über „Nur Desktop“ neu speichern.

Das Ergebnis wird als ICC-Profil mit `MHC2`-Tag installiert und dem Bildschirm als HDR-Profil zugeordnet.
Nach dem Speichern liest das Programm die Werte aus DXGI zurück und zeigt an, ob Windows sie übernommen hat.

## Voraussetzungen

- Windows 10 Version 2004 oder neuer, 64 Bit
- Bildschirm und Grafikkarte mit eingeschaltetem HDR

Microsoft dokumentiert die verwendeten `ColorProfile…`-Funktionen erst ab Build 20348. In Windows 10 22H2 (19045) sind sie vorhanden.
Für das Setzen der Desktop-Helligkeit gibt es in Windows 10 keine dokumentierte Funktion; das Programm nutzt den undokumentierten `DisplayConfigSetDeviceInfo`-Typ `0xFFFFFFEE`.

## Bauen und starten

`build.cmd` ausführen. Es nutzt den C#-Compiler, der mit Windows geliefert wird. Danach `Windows10HdrCalibrationTool.exe` starten.

Bedienung: Maus oder `←`/`→` (mit Umschalt grob), `Enter` weiter, `Rücktaste` zurück, `Esc` beendet.

Vor dem Kalibrieren dynamisches Tone-Mapping am Bildschirm ausschalten oder HGiG wählen. Sonst verschwindet das Muster nie oder zu spät.

### Sättigung mit Referenz abgleichen

Die Sättigung lässt sich nur gegen etwas Bekanntes einstellen. Dazu `HDR-Referenzfarben.png` auf dem Handy im Vollbild öffnen und neben den Bildschirm halten:

1. Am Handy den Farbmodus „Natürlich“ wählen, True Tone, Nachtmodus und automatische Helligkeit ausschalten.
2. Handyhelligkeit so einstellen, dass die weißen Felder gleich hell sind.
3. Regler ziehen, bis Hauttöne und Farben gleich kräftig wirken.

Der Abgleich ist nur so genau wie das Handydisplay. Ohne Referenz 100 % lassen.

### Gamma-Automatik

`Windows10HdrCalibrationTool.exe --automatik` (oder der Knopf „Gamma-Automatik“) startet ein Symbol neben der Uhr.
Es pausiert die Gamma-Korrektur, solange auf einem HDR-Bildschirm ein Programm im Vollbild läuft, und schaltet sie danach wieder ein.

- „Gamma behalten bei“ im Rechtsklick-Menü legt Ausnahmen fest, zum Beispiel Spiele ohne HDR.
- „Mit Windows starten“ trägt das Programm in den Autostart des Benutzers ein (standardmäßig aus).
- Ob ein Programm HDR ausgibt, ist nicht erkennbar; es zählt nur das Vollbild. Videos in einem Fenster werden nicht erkannt.
- Das Programm liest nur Fenstergröße und Programmname und greift nicht in andere Programme ein.

## Entfernen

Programm starten und „Kalibrierung entfernen“ wählen. Das Profil bitte nicht von Hand löschen:
Windows behält die zuletzt geladenen Werte sonst bei. Das Programm lädt deshalb vor dem Entfernen die Originalwerte zurück.

## Tests

- `Windows10HdrCalibrationTool.exe --bilder <Ordner>` rendert alle Seiten unsichtbar und schreibt PNGs und Messwerte.
- `Windows10HdrCalibrationTool.exe --selbsttest <Datei>` installiert kurz ein Testprofil, prüft, ob Windows die Werte übernimmt, und entfernt es wieder. Eine vorhandene Kalibrierung wird danach wiederhergestellt.
