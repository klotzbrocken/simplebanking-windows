# simplebanking für Windows

Native Windows-Version von [simplebanking für macOS](https://github.com/klotzbrocken/simplebanking), von Maik Klotz. Kontostand im Systray-Flyout, Umsatzliste und Money Mood, Bankanbindung über YAXI.

**Entwicklungsstand 0.25.0.** Die Windows-App übernimmt Kontowetter, Finanzstatus und Prognose aus der Mac-Version 2.6.1. Hinzu kommen die Händlersuche in simplesend, ein Puffer je Konto, neue Hinweise und die Suche in den Einstellungen. Der [Abgleich und Prüfbericht](docs/MAC-SYNC-2026-12-28.md) nennt die geprüften Funktionen und offenen Grenzen.

**[Windows 0.24.3 Beta 1: Setup.exe herunterladen](https://github.com/klotzbrocken/simplebanking-windows/releases/download/v0.24.3-beta.1/simplebanking-Beta-Setup.exe)**

Jede veröffentlichte Windows-Version benötigt eine höhere dreiteilige Versionsnummer, auch bei einer neuen Beta. Die App vergleicht Updates anhand dieser Nummer.

## Installation

Die `simplebanking-Beta-Setup.exe` unter [Releases](https://github.com/klotzbrocken/simplebanking-windows/releases) enthält die Anwendung und die .NET-Laufzeit für Windows 10/11 x64. Das Beta-Setup ist **nicht signiert**; Windows kann eine Warnung anzeigen.

1. Eine laufende Version über das Tray-Menü beenden.
2. Setup.exe aus dem Windows-Explorer starten und installieren.
3. Im Startmenü **simplebanking** oder **simplebanking Demo** öffnen.

Installation pro Benutzer. Der verschlüsselte Tresor liegt getrennt von den Programmdateien. Der Demo-Modus verwendet synthetische Daten; Zahlungen werden darin simuliert.

## Entwicklung

Voraussetzungen: PowerShell 7, .NET SDK 10.0.401, Visual Studio 2022/Build Tools mit C++-Desktopentwicklung und Windows SDK. In einer **x64 Developer PowerShell**:

```powershell
./publish.ps1 -Test
./build-installer.ps1
./build-setup.ps1
```

Der Build lädt NuGet-Abhängigkeiten, das geprüfte YAXI-C++-Paket 0.4.2 und WiX 4.0.6. Die Ausgabe liegt in `app/`; der Installer im Projektverzeichnis. Ohne YAXI-Schlüssel eignet sich das Paket für Demo und Entwicklung. Es werden keine Zugangsdaten aus dem Quellrepository bezogen.

Für einen eigenen Live-Build eine lokale, nicht eingecheckte JSON-Datei mit `KeyId` und `SecretBase64` bereitstellen und `./publish.ps1 -Test -YaxiKeysFile <Dateipfad>` verwenden. Optional sind `TransferKeyId` und `TransferSecretBase64` für simplesend möglich. Schlüssel werden dabei in das Programm eingebettet und sind aus einer ausgelieferten Desktop-App grundsätzlich extrahierbar.

GitHub Actions baut bei Push und Pull Requests ohne Live-Schlüssel. Ein manuell gestarteter Workflow kann mit `live_keys` die Repository-Secrets `YAXI_KEY_ID` und `YAXI_SECRET_BASE64` einbetten. Für simplesend lassen sich zusätzlich beide Secrets `YAXI_TRANSFER_KEY_ID` und `YAXI_TRANSFER_SECRET_BASE64` setzen. Workflow-Artefakte sind keine automatische Release-Freigabe.

## Beta-Prüfung

Alle 198 lokalen Selbsttests bestanden, darunter die 40 gemeinsamen Rechenfälle für Windows und Mac. Zusätzlich wurden die Tray-Funktionen und die Oberfläche im Demo-Modus geprüft.

Die Tests umfassen keine echte Bankfreigabe, persönliche Windows-Hello-Anmeldung oder Geldbewegung. Der oben verlinkte Installer gehört weiterhin zum veröffentlichten Stand 0.24.3.

## Lizenz und Herkunft

MIT, siehe [LICENSE](LICENSE). Mac-Vorlage, SDK-Version und Referenz-Commits: [provenance.json](docs/provenance.json). Lizenzen der übernommenen Inhalte liegen unter `reference/` und `native/vendor/`. Marken und Händlerlogos gehören ihren jeweiligen Inhabern.
