# PartyPlayer W11

Ein portabler MP3-Player für Windows, der alle MP3-Dateien eines Ordners **ohne Pause, mit einstellbarer Überblendung** abspielt – ideal für Partys.

Eine einzelne `PartyPlayer.exe` (~92 KB): keine Installation, keine zusätzlichen DLLs. Einfach starten, z. B. vom USB-Stick.

![PartyPlayer – Wiedergabe mit Anzeige des nächsten Titels](docs/screenshot-main.png)

Während der Überblendung zeigt die Kopfzeile den Übergang an; der neue Titel läuft bereits, der alte wird ausgeblendet:

![PartyPlayer – Überblendung zwischen zwei Titeln](docs/screenshot-crossfade.png)

## Funktionen

- Spielt alle `.mp3` eines Ordners, optional **inkl. Unterordner**
- Reihenfolge: Dateiname, Ordner + Dateiname, Titel, Interpret, Datum – oder **Shuffle**
- **Überblendung** (Crossfade) zwischen den Titeln, 0–30 Sekunden einstellbar. Die Zeit teilt sich in zwei Hälften: erst wird das neue Lied eingeblendet, während das alte noch voll läuft, dann wird das alte ausgeblendet (z. B. 16 s = 2 × 8 s, 6 s = 2 × 3 s)
- Anzeige von **aktuellem und nächstem Titel** (aus ID3-Tags, sonst aus dem Dateinamen `Interpret - Titel.mp3`)
- **Albumcover** des aktuellen (pink umrandet) und des nächsten Titels (blau umrandet) – aus den MP3-Tags oder aus `cover.jpg`/`folder.jpg` im Ordner
- **Cover und Album online nachschlagen**: Fehlen Cover oder Album im MP3, sucht PartyPlayer sie bei [MusicBrainz](https://musicbrainz.org) und im [Cover Art Archive](https://coverartarchive.org) – erst wenn ein Titel läuft bzw. als Nächstes dran ist, nicht beim Einlesen des Ordners. So bleibt die Abfrage im Rahmen von MusicBrainz (max. 1 Anfrage pro Sekunde), und das Cover des nächsten Titels ist schon da, wenn die Überblendung beginnt. Ergebnisse werden in `%LOCALAPPDATA%\PartyPlayer\Online` zwischengespeichert, jeder Titel wird nur einmal abgefragt. Vor der Suche werden Tracknummern, YouTube-IDs und Zusätze wie „(Official Video)“ entfernt; bei Samplern mit Interpret „Various“ wird der echte Interpret aus dem Titel genommen. Übertragen werden nur Interpret und Titel; abschaltbar über „Cover online suchen“. Was gesucht und gefunden wurde, steht in `lookup.log` im selben Ordner
- **Countdown** bis zum nächsten Titel mit Fortschrittsbalken, während der Überblendung mit Verlauf; dazu „Titel x von y“ und Restzeit der Playlist
- **Crossfader im Mischpult-Look**: zeigt die beiden Decks A und B mit Titel und Pegel; der Regler wandert während der Überblendung sichtbar von einem Deck zum anderen – wie beim DJ
- **Überblend-Zonen auf dem Fortschrittsbalken**: Ende des Titels blau (hier beginnt der nächste), Anfang pink (Einblendung vom vorherigen Titel); beide folgen sofort der eingestellten Überblendungszeit
- Einheitliche Farben: **Pink** = läuft gerade, **Blau** = kommt als Nächstes (Kopfzeile, Detail-Box, Playlist)
- **Detail-Box** mit Album, Jahr, Genre, Tracknummer, Bitrate (CBR/VBR), Samplerate, Kanälen, Länge und Dateigröße – für den aktuellen und kompakt für den nächsten Titel
- **Live-Wellenform** im Regenbogen-Verlauf plus **L/R-Pegelanzeige** mit Spitzenwert-Haltung (über den Pegelmesser von Windows, ohne Zusatzbibliotheken)
- Abspielen, eigener Pause-Knopf (erneut drücken = fortsetzen), Stopp, Vor/Zurück, Fortschrittsbalken zum Spulen, Lautstärke, Endlos-Wiederholung
- Doppelklick auf einen Titel in der Playlist startet ihn (mit kurzer Überblendung; Dauer für ⏭ / ⏮ / Doppelklick separat einstellbar, 0–30 Sekunden, Standard 2 s)
- Globale **Medientasten** der Tastatur, Leertaste = Play/Pause, Strg+←/→ = Zurück/Vor
- Ordner per Drag & Drop ins Fenster ziehen oder als Parameter übergeben: `PartyPlayer.exe "D:\Musik"`
- **Info-Fenster** (ⓘ-Knopf) mit Version, Link zur Projektseite, Lizenz und Datenquellen; Link auf fpr-info.de auch unten rechts in der Statuszeile
- Einstellungen werden portabel in `PartyPlayer.ini` neben der EXE gespeichert (falls dort nicht schreibbar: `%APPDATA%\PartyPlayer`)

## Voraussetzungen

Bei Windows 10 und 11 normalerweise vorhanden:

- **.NET Framework 4.5+** (Windows 10/11 bringen 4.8 mit)
- **Windows Media Player (Legacy)** als Wiedergabe-Engine

Fehlt eine Komponente, meldet PartyPlayer das beim Start und bietet an, die passende Seite zu öffnen. Das betrifft vor allem die Windows-N-Editionen: Dort unter *Einstellungen › System › Optionale Features* den „Windows Media Player (Legacy)“ bzw. das „Media Feature Pack“ hinzufügen.

## Download

Die fertige `PartyPlayer.exe` liegt unter [Releases](../../releases). Projektseite mit Beschreibung und Download: [fpr-info.de/partyplayer-w11](https://fpr-info.de/partyplayer-w11/)

## Selbst bauen

Es wird kein SDK und kein Visual Studio gebraucht, der C#-Compiler ist in Windows enthalten:

```
build.cmd
```

Die EXE landet in `dist\PartyPlayer.exe`.

## Lizenz

PartyPlayer W11 ist freie Software unter der **GNU Affero General Public License v3.0** (AGPL-3.0), siehe [LICENSE](LICENSE). Das Programm wird ohne jede Gewährleistung bereitgestellt.

![PartyPlayer – Info-Fenster mit Version, Website und Lizenz](docs/screenshot-info.png)
