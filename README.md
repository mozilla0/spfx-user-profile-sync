# Entra UPS Sync

Synchronisiert Attribute aus **Microsoft Entra ID** – auch `extensionAttribute1–15` und eigene Verzeichniserweiterungen – mit dem **SharePoint Online User Profile Service (UPS)**. Auf Wunsch geht das auch in beide Richtungen. Verwaltet wird alles über ein **SPFx-WebPart**, das auch als **Teams-App** läuft. Die Synchronisation läuft automatisch nach einem einstellbaren Zeitplan.

> Microsoft gleicht nur einen festen Satz von Attributen aus Entra ID ins User Profile ab. Eigene Attribute wie Kostenstelle, Personalnummer oder Standort fehlen in SharePoint, in der Suche, auf Personenkarten und für Copilot. Diese Lösung schliesst die Lücke.

## Funktionen

- **Sync-Profile** mit beliebig vielen Attribut-Zuordnungen, je Profil eigener Benutzerbereich (OData-Filter oder Gruppe) und eigener Zeitplan
- **Richtungen:** Entra → UPS, UPS → Entra oder beidseitig mit Konfliktregel (Entra gewinnt / UPS gewinnt / überspringen)
- **Transformationen:** Trim, Gross-/Kleinbuchstaben, Wertzuordnung (`ZH=Zürich`), Vorlage (`{department} / {city}`), Mehrfachwerte
- **Zeitplan ohne Cron-Kenntnisse:** «2× täglich um 07:00 und 17:00», «jede Stunde», «alle 15 Minuten Mo–Fr von 06:00 bis 20:00»
- **Delta-Abfrage:** Nach dem ersten Lauf werden nur in Entra geänderte Benutzer verarbeitet
- **Schema direkt aus dem WebPart:** Entra-Verzeichniserweiterungen anlegen; UPS-Eigenschaften mit geführtem Assistenten und automatischer Prüfung
- **Vorschau, Testlauf und Protokoll** pro Lauf mit Filter für Änderungen, Konflikte und Fehler
- **Einrichtungsassistent** im WebPart: Bereitstellung, Verbindung, API-Freigabe, Selbsttest der Berechtigungen, Admins, Teams, erstes Profil
- **Managed Identity** durchgehend: keine Secrets, keine Zertifikate, Storage ohne Zugriffsschlüssel
- **Direkte REST-Aufrufe** an Graph und SharePoint, kein Graph-SDK und kein PnP im Dienst

## Architektur

```mermaid
flowchart LR
    subgraph M365["Microsoft 365"]
        WP["SPFx-WebPart<br/>SharePoint-Seite oder Teams-App"]
        UPS[("SharePoint<br/>User Profile Service")]
        ENTRA[("Entra ID<br/>Benutzer · Erweiterungen")]
        TP[["Mandanteneigenschaft<br/>UpsSync.Config"]]
    end

    subgraph AZ["Azure (Ressourcengruppe)"]
        direction TB
        FUNC["Function App<br/>.NET 10 isolated · Flex Consumption<br/>Easy Auth · Managed Identity"]
        ST[("Storage<br/>Tabellen: Profile, Läufe, Protokoll, Zustand<br/>Queue: ups-sync-runs")]
        AI["Application Insights"]
    end

    WP -- "AadHttpClient<br/>Benutzer-Token, Rolle UpsSync.Admin" --> FUNC
    WP -. liest .-> TP
    WP -. "GetMyProperties<br/>(Liste der UPS-Eigenschaften)" .-> UPS
    FUNC -- "Graph REST<br/>Managed Identity" --> ENTRA
    FUNC -- "PeopleManager REST<br/>Managed Identity" --> UPS
    FUNC <-->|"Entra-Rollen,<br/>keine Schlüssel"| ST
    FUNC --> AI
```

| Baustein | Aufgabe |
|---|---|
| `service/` | Azure Function in C# (.NET 10 isolated). Trigger und Bindings sind einkompilierte NuGet-Pakete, es gibt kein Extension-Bundle. |
| `spfx/` | SPFx 1.24 WebPart (React, Fluent UI) für SharePoint, Teams (persönliche App und Tab) und Microsoft 365 |
| `infra/` | Bicep mit Microsoft-Graph-Erweiterung: Azure-Ressourcen, App-Registrierung, Rollen und Berechtigungen in einem Durchgang |
| `scripts/` | `Deploy-UpsSync.ps1` – Bereitstellung und Updates (PowerShell 7, Linux/macOS/Windows) |
| `docs/` | [Anleitung zur Attribut-Konfiguration](docs/attribut-konfiguration.md) mit Beispielen |

### Ablauf eines Laufs

```mermaid
sequenceDiagram
    autonumber
    participant T as Timer (alle 5 Min.)
    participant Q as Queue
    participant R as Runner
    participant G as Graph
    participant S as SharePoint UPS
    participant DB as Tabellen

    T->>DB: Profile lesen, Zeitplan auswerten (Europe/Zurich)
    T->>Q: fällige Läufe einreihen
    Q->>R: Lauf starten
    R->>DB: Sperre setzen (ETag)
    alt nur Entra → UPS und Delta vorhanden
        R->>G: /users/delta → geänderte Benutzer
    else sonst
        R->>G: /users bzw. /groups/{id}/transitiveMembers
    end
    loop je Benutzer (parallel, gedrosselt)
        R->>DB: letzten abgeglichenen Stand lesen (Hash)
        R->>S: GetPropertiesFor (nur wenn nötig)
        R->>R: Transformation, Richtung, Konfliktregel
        R->>S: SetSingleValue / SetMultiValuedProfileProperty
        R->>G: PATCH /users/{id} (eine Anfrage je Benutzer)
        R->>DB: neuen Stand speichern
    end
    R->>DB: Protokoll, Zähler, deltaLink, Sperre lösen
```

Der beidseitige Abgleich vergleicht beide Seiten mit dem zuletzt gemeinsamen Stand. So erkennt er, welche Seite sich geändert hat. Details und Beispiele stehen in der [Anleitung](docs/attribut-konfiguration.md#4-richtung).

## Einrichtung

```mermaid
flowchart LR
    A["1 · .sppkg in den<br/>App-Katalog laden"] --> B["2 · WebPart öffnen<br/>(Seite oder Teams)"]
    B --> C["3 · Assistent:<br/>Deploy-UpsSync.ps1"]
    C --> D["4 · Verbindungscode<br/>einfügen"]
    D --> E["5 · API-Zugriff<br/>genehmigen"]
    E --> F["6 · Selbsttest<br/>Berechtigungen"]
    F --> G["7 · Admin-Rolle,<br/>Teams, erstes Profil"]
```

1. **SPFx-Paket hochladen:** `entra-ups-sync-admin.sppkg` (aus dem Release oder `spfx/sharepoint/solution/`) in den Tenant-App-Katalog laden und mandantenweit bereitstellen.
2. **WebPart öffnen:** Auf einer Admin-Seite einfügen oder in Teams als App hinzufügen. Ohne Verbindung startet automatisch der **Einrichtungsassistent**.
3. **Azure bereitstellen:** Der Assistent erzeugt den passenden Befehl, zum Beispiel:

   ```powershell
   ./scripts/Deploy-UpsSync.ps1 -TenantName contoso `
     -ResourceGroup rg-ups-sync-prod -Location switzerlandnorth `
     -AdminGroupObjectId <Objekt-ID der Admin-Gruppe> -AlertEmail it@contoso.ch
   ```

   Mit `-WhatIf` zeigt das Script vorher, was angelegt wird. Es ist idempotent: Ein erneuter Aufruf repariert fehlende Berechtigungen oder aktualisiert den Code (`-CodeOnly`).
4. **Verbinden:** Den ausgegebenen Verbindungscode einfügen. Er enthält nur Dienst-URL und App-ID-URI. Der Assistent speichert ihn als Mandanteneigenschaft, damit alle Instanzen ihn nutzen, auch die in Teams.
5. **API-Zugriff genehmigen:** SharePoint Admin Center › Erweitert › API-Zugriff › «Entra UPS Sync API – user_impersonation». Das Script erledigt das mit `-SppkgPath` und `-PnPClientId` gleich mit.
6. **Selbsttest:** Der Dienst prüft seine Rollen im Token und macht je einen echten Lesezugriff auf Graph und das User Profile.
7. **Abschliessen:** Rolle `UpsSync.Admin` zuweisen, in Teams synchronisieren und ein erstes Profil aus einer Vorlage anlegen. Neue Profile starten als Testlauf.

### Voraussetzungen

| Wofür | Benötigt |
|---|---|
| Bereitstellung | Azure CLI, PowerShell 7, .NET 10 SDK (oder `-PackagePath` mit dem Release-Paket) |
| Azure | Owner auf Abo oder Ressourcengruppe |
| Entra ID | Privileged Role Administrator oder Global Administrator (Anwendungsberechtigungen, App-Registrierung) |
| SharePoint | SharePoint-Administrator (App-Katalog, API-Zugriff, Mandanteneigenschaft) |

## Berechtigungen

| Wer | Berechtigung | Typ | Wofür |
|---|---|---|---|
| Managed Identity | Microsoft Graph `User.ReadWrite.All` | Anwendung | Benutzer lesen, Attribute und Erweiterungen zurückschreiben |
| Managed Identity | Microsoft Graph `GroupMember.Read.All` | Anwendung | Profilbereich nach (verschachtelter) Gruppe |
| Managed Identity | Microsoft Graph `Application.ReadWrite.OwnedBy` | Anwendung | Verzeichniserweiterungen auf der eigenen App anlegen (Managed Identity ist Besitzerin) |
| Managed Identity | SharePoint `User.ReadWrite.All` | Anwendung | User Profile lesen und schreiben |
| Managed Identity | Storage Blob Data Owner, Queue/Table Data Contributor | Azure-Rolle | Bereitstellungspaket, Queue, Tabellen |
| SPFx-WebPart | Entra UPS Sync API `user_impersonation` | Delegiert | Aufruf des Dienstes im Namen des Admins |
| Admins | App-Rolle `UpsSync.Admin` | App-Rolle | Profile verwalten, Läufe starten, Erweiterungen anlegen |

Alle Rollen werden von `infra/main.bicep` gesetzt. Die Graph-Rollen-IDs liest die Vorlage zur Laufzeit aus den Service Principals, es sind keine GUIDs fest codiert.

## Sicherheit

- **Keine Geheimnisse:** Managed Identity für Graph, SharePoint und Storage. Der Storage erlaubt keine Schlüssel (`allowSharedKeyAccess: false`).
- **Authentifizierung:** Easy Auth prüft Aussteller, Zielgruppe und Signatur. Die App verlangt eine Rollenzuweisung (`appRoleAssignmentRequired`), jeder Endpunkt ausser `health` zusätzlich die Rolle `UpsSync.Admin`.
- **Datensparsam:** Der Abgleichstand wird als SHA-256-Hash gespeichert, nicht im Klartext. Alt- und Neuwerte stehen nur im Protokoll, das nach der eingestellten Aufbewahrungsdauer (Standard 30 Tage) gelöscht wird.
- **Testlauf zuerst:** Neue Profile aus Vorlagen schreiben nichts, bis «Nur Testlauf» ausgeschaltet wird.

## Einschränkungen

- **UPS-Eigenschaften anlegen:** Microsoft bietet dafür keine API. Das WebPart führt durch die Anlage im Admin Center und prüft danach automatisch, ob die Eigenschaft vorhanden ist.
- **Vom Benutzer bearbeitbare UPS-Eigenschaften** lassen sich mit App-Berechtigung nicht schreiben. Eigene Eigenschaften deshalb auf «Benutzern das Bearbeiten nicht erlauben» stellen.
- **AD-synchronisierte Benutzer:** Standardattribute und `extensionAttribute1–15` sind in Entra schreibgeschützt. Der Rückweg UPS → Entra geht hier nur in eigene Verzeichniserweiterungen.
- **Änderungen im UPS** lassen sich nicht per Delta erkennen. Profile mit Richtung UPS → Entra oder beidseitig prüfen bei jedem Lauf alle Benutzer im Bereich.
- **Kein UPS-Profil:** Benutzer ohne SharePoint-Profil, z. B. ohne Anmeldung oder Lizenz, werden übersprungen und protokolliert.
- **Bereitstellung im Azure-Portal:** Die Vorlage nutzt die Microsoft-Graph-Erweiterung für Bicep. Empfohlen ist deshalb das Script. Der Portal-Button im Assistenten erscheint nur, wenn im WebPart eine öffentlich erreichbare `azuredeploy.json` hinterlegt ist (Release-Asset).

## Projektstruktur

```text
.
├── service/
│   ├── src/                     Azure Function (C#, .NET 10 isolated)
│   │   ├── Functions/           HTTP-API, Scheduler (Timer), Runner (Queue)
│   │   ├── Sync/                SyncEngine, Transformer, ScheduleEvaluator, Attributzugriff
│   │   ├── Clients/             GraphClient, SharePointProfileClient (REST)
│   │   ├── Storage/             Tabellen und Queue (Managed Identity)
│   │   └── Infrastructure/      REST mit Retry/Throttling, Konfiguration, Easy-Auth-Aufrufer
│   └── tests/                   xUnit-Tests (Transformationen, Attribute, Zeitpläne)
├── spfx/                        SPFx 1.24.2 WebPart inkl. Teams
│   └── src/webparts/upsSyncAdmin/
│       ├── components/          Profile, Editor, Zeitplan, Zuordnungen, Schema, Läufe, Einstellungen, Assistent
│       └── services/            SyncApi (AadHttpClient), SharePointService, schedule.ts
├── infra/                       main.bicep, bicepconfig.json (Graph-Erweiterung)
├── scripts/Deploy-UpsSync.ps1   Bereitstellung
└── docs/attribut-konfiguration.md
```

## Entwicklung

**Dienst**

```bash
cd service/tests && dotnet test          # 22 Tests
cd ../src && cp local.settings.sample.json local.settings.json
func start                               # Azure Functions Core Tools v4
```

Lokal meldet sich der Dienst mit `DefaultAzureCredential` an (`az login`). `UPSSYNC_AUTH_DISABLED=true` überspringt die Easy-Auth-Prüfung, aber nur mit `AZURE_FUNCTIONS_ENVIRONMENT=Development`.

**WebPart**

```bash
cd spfx
npm ci
npm run build      # Heft, erzeugt sharepoint/solution/entra-ups-sync-admin.sppkg
npm start          # lokale Workbench
```

Node 22 LTS gemäss `package.json` (`engines`).

### App-Einstellungen der Function

| Einstellung | Beispiel | Bedeutung |
|---|---|---|
| `AzureWebJobsStorage__accountName` | `stupssync…` | Storage für Trigger (identitätsbasiert) |
| `UPSSYNC_SPO_ADMIN_URL` | `https://contoso-admin.sharepoint.com` | Ziel der PeopleManager-Aufrufe |
| `UPSSYNC_TENANT_ID` | GUID | Tenant |
| `UPSSYNC_STORAGE_ACCOUNT` | `stupssync…` | Tabellen und Queue |
| `UPSSYNC_EXTENSION_APP_OBJECT_ID` / `_APP_ID` | GUID | App-Registrierung für Verzeichniserweiterungen |
| `UPSSYNC_ADMIN_ROLE` | `UpsSync.Admin` | Erforderliche App-Rolle |
| `UPSSYNC_MI_CLIENT_ID` | *(leer)* | Nur bei user-assigned Identity |

### API

| Methode | Pfad | Zweck |
|---|---|---|
| GET | `/api/health` | Status und Rolle des Aufrufers |
| GET | `/api/health/permissions` | Selbsttest der Berechtigungen |
| GET | `/api/profiles` | Profile mit Laufstatus |
| PUT / DELETE | `/api/profiles/{id}` | Profil speichern (mit Prüfung) / löschen |
| POST | `/api/profiles/{id}/run` | Lauf einreihen (`full`, `dryRun`) |
| POST | `/api/profiles/{id}/preview` | Vorschau für eine UPN, auch mit ungespeichertem Profil |
| GET | `/api/runs`, `/api/runs/{runId}/log` | Läufe und Protokoll (`kind=Change\|Conflict\|Error\|Info`) |
| GET / POST | `/api/schema/entra`, `/api/schema/entra/extensions` | Attributkatalog, Verzeichniserweiterung anlegen |
| GET / PUT | `/api/settings` | Parallelität, Aufbewahrung, Protokollgrösse |

Releases (`v*`-Tags) bauen über GitHub Actions `upssync-function.zip`, `azuredeploy.json` und das `.sppkg`.
