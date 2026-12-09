# Attribute konfigurieren – Anleitung mit Beispielen

Diese Anleitung zeigt, wie du Zuordnungen zwischen Entra ID und dem SharePoint User Profile (UPS) einrichtest und was jede Einstellung bewirkt. Alle Einstellungen findest du im WebPart unter **Sync-Profile › Profil bearbeiten › Attribut-Zuordnungen**.

## Inhalt

1. [Grundprinzip einer Zuordnung](#1-grundprinzip-einer-zuordnung)
2. [Welche Entra-Attribute möglich sind](#2-welche-entra-attribute-möglich-sind)
3. [UPS-Eigenschaft vorbereiten](#3-ups-eigenschaft-vorbereiten)
4. [Richtung](#4-richtung)
5. [Konfliktregel (nur beidseitig)](#5-konfliktregel-nur-beidseitig)
6. [Transformationen](#6-transformationen)
7. [Leere Werte schreiben](#7-leere-werte-schreiben)
8. [Rezepte: typische Konfigurationen](#8-rezepte-typische-konfigurationen)
9. [Zeitplan](#9-zeitplan)
10. [Testen, bevor geschrieben wird](#10-testen-bevor-geschrieben-wird)
11. [Häufige Fehlermeldungen](#11-häufige-fehlermeldungen)

---

## 1. Grundprinzip einer Zuordnung

Eine Zeile in der Tabelle verbindet **ein** Entra-Attribut mit **einer** UPS-Eigenschaft:

| Spalte | Bedeutung |
|---|---|
| **Entra-Attribut** | Feld am Benutzer in Entra ID, z. B. `employeeOrgData.costCenter` |
| **UPS-Eigenschaft** | Interner Name der Eigenschaft im User Profile, z. B. `Kostenstelle` |
| **Richtung** | Wohin geschrieben wird: Entra → UPS, UPS → Entra oder beidseitig |
| **Bei Konflikt** | Nur bei «Beidseitig»: welche Seite gewinnt, wenn beide geändert wurden |
| **Transformation** | Wie der Wert unterwegs umgewandelt wird (z. B. Kürzel → Klartext) |
| **Leer** | Ob ein leerer Quellwert den Zielwert löschen darf |

```mermaid
flowchart LR
    E["Entra ID<br/>employeeOrgData.costCenter = ' 4100 '"] -->|"Transformation: Trim"| T["4100"]
    T -->|"Richtung: Entra → UPS"| U["User Profile<br/>Kostenstelle = 4100"]
```

Der Dienst merkt sich pro Benutzer und Zuordnung den **zuletzt abgeglichenen Stand** (als Hash, nicht im Klartext). Daran erkennt er bei jedem Lauf, ob und auf welcher Seite sich etwas geändert hat. Unveränderte Werte werden nicht erneut geschrieben.

> **Regel:** Jede UPS-Eigenschaft darf nur von einer Zuordnung beschrieben werden, jedes Entra-Attribut nur von einer Zuordnung mit Richtung UPS → Entra oder Beidseitig. Der Dienst lehnt widersprüchliche Profile beim Speichern ab.

---

## 2. Welche Entra-Attribute möglich sind

| Art | Beispiele | Lesen | Schreiben (UPS → Entra) |
|---|---|---|---|
| Standardattribute | `department`, `jobTitle`, `companyName`, `officeLocation`, `employeeId`, `employeeType`, `employeeHireDate`, `mobilePhone`, `businessPhones`, `city`, `country` | ✓ | nur bei Cloud-Benutzern |
| Organisationsdaten | `employeeOrgData.costCenter`, `employeeOrgData.division` | ✓ | nur bei Cloud-Benutzern |
| Exchange-Erweiterungsattribute | `onPremisesExtensionAttributes.extensionAttribute1` … `15` | ✓ | nur bei Cloud-Benutzern |
| Verzeichniserweiterungen (eigene) | `extension_5f2c9a…_personalnummer` | ✓ | ✓ auch bei AD-synchronisierten Benutzern |
| Verzeichniserweiterungen aus AD (Entra Connect) | `extension_a71d03…_eintrittAD` | ✓ | ✗ nur im lokalen AD änderbar |
| Vorgesetzte | `manager` (liefert die UPN) | ✓ | ✗ |

**Warum «nur bei Cloud-Benutzern»?** Bei Benutzern, die aus dem lokalen Active Directory synchronisiert werden (`onPremisesSyncEnabled = true`), ist das lokale AD die Quelle. Entra ID lässt Änderungen an diesen Attributen nicht zu. Der Dienst erkennt das und protokolliert den Fall als Fehler «Benutzer ist AD-synchronisiert». Für einen Rückschreibweg in hybriden Umgebungen verwendest du deshalb eine **eigene Verzeichniserweiterung**.

### Eigene Verzeichniserweiterung anlegen

Register **Attribute & Schema › Entra ID – Verzeichniserweiterungen › + Erweiterung anlegen**:

| Feld | Beispiel | Hinweis |
|---|---|---|
| Name | `personalnummer` | nur Buchstaben und Ziffern, später nicht änderbar |
| Datentyp | `String` | auch `Integer`, `Boolean`, `DateTime` |
| Mehrwertig | aus | für Listen wie Kompetenzen einschalten |

Der Dienst legt die Erweiterung auf seiner eigenen App-Registrierung an. Sie heisst danach `extension_<App-ID ohne Bindestriche>_personalnummer` und erscheint sofort in der Auswahl der Zuordnungen. Verzeichniserweiterungen kannst du auch in dynamischen Gruppen, Zugriffspaketen und Claims verwenden.

---

## 3. UPS-Eigenschaft vorbereiten

Microsoft bietet **keine Schnittstelle**, um Eigenschaften im User Profile anzulegen. Das WebPart führt dich deshalb mit einem Assistenten durch die Anlage im Admin Center (**Attribute & Schema › + UPS-Eigenschaft anlegen**). Verwende diese Einstellungen:

| Einstellung | Wert | Warum |
|---|---|---|
| Typ | `string (Einzelwert)` bzw. `string (Mehrfachwert)` | Mehrfachwert nur zusammen mit der Transformation «Mehrwertig» oder einer mehrwertigen Erweiterung |
| Länge | 250 (oder mehr) | Länger als der längste erwartete Wert |
| Standardrichtlinie | Optional, sichtbar für «Jeder» | Damit Suche und Personenkarten den Wert anzeigen |
| **Bearbeitungseinstellung** | **Benutzern das Bearbeiten nicht erlauben** | Vom Benutzer bearbeitbare Eigenschaften kann der Dienst mit App-Berechtigung nicht schreiben |
| Suche | Indiziert | Für Suche, PnP Modern Search und Copilot |

> **Standardeigenschaften nicht als Ziel verwenden.** Eigenschaften wie `Department`, `Title`, `Manager`, `WorkPhone` oder `Office` füllt Microsoft selbst aus Entra ID. Ein eigener Sync würde dort überschrieben. Lege für zusätzliche Informationen immer eigene Eigenschaften an.

Neue Eigenschaften erscheinen im WebPart oft erst nach einigen Minuten. Der Assistent prüft automatisch alle 5 Sekunden.

---

## 4. Richtung

| Richtung | Quelle → Ziel | Wann verwenden |
|---|---|---|
| **Entra → UPS** | Entra ID ist führend | Standardfall: HR- oder AD-Daten im Intranet sichtbar machen |
| **UPS → Entra** | User Profile ist führend | Werte, die in SharePoint gepflegt werden, sollen in Entra nutzbar sein (z. B. für dynamische Gruppen) |
| **Beidseitig** | Die Seite, die sich geändert hat | Beide Seiten werden gepflegt; Änderungen sollen in beide Richtungen fliessen |

### So entscheidet der beidseitige Abgleich

```mermaid
flowchart TD
    A["Werte lesen:<br/>Entra (E), UPS (U),<br/>letzter Stand (S)"] --> B{"E = U?"}
    B -- ja --> OK["Nichts zu tun,<br/>Stand aktualisieren"]
    B -- nein --> C{"Gibt es einen<br/>letzten Stand S?"}
    C -- "nein (Erstabgleich)" --> R["Konfliktregel bestimmt<br/>die führende Seite"]
    C -- ja --> D{"Welche Seite<br/>weicht von S ab?"}
    D -- "nur E" --> W1["Entra → UPS schreiben"]
    D -- "nur U" --> W2["UPS → Entra schreiben"]
    D -- "beide" --> K["Konflikt:<br/>Konfliktregel anwenden"]
```

**Beispiel:** Beim letzten Lauf stand auf beiden Seiten `4100`.

| Fall | Entra | UPS | Ergebnis |
|---|---|---|---|
| HR ändert in Entra | `4120` | `4100` | UPS wird auf `4120` gesetzt |
| Jemand ändert im UPS | `4100` | `4300` | Entra wird auf `4300` gesetzt |
| Beide ändern vor dem nächsten Lauf | `4120` | `4300` | Konflikt – Konfliktregel entscheidet |

Wichtig für beidseitige und UPS → Entra-Zuordnungen:

- Änderungen im User Profile lassen sich nicht per Delta erkennen. Profile mit solchen Zuordnungen prüfen bei jedem Lauf **alle** Benutzer im Bereich. Wähle den Zeitplan entsprechend (z. B. stündlich statt alle 5 Minuten).
- Nur die Transformationen «Keine» und «Trim» sind erlaubt, weil der Rückweg sonst nicht eindeutig wäre.

---

## 5. Konfliktregel (nur beidseitig)

| Regel | Bedeutung | Empfehlung |
|---|---|---|
| **Entra gewinnt** | Bei Konflikt und beim Erstabgleich wird der Entra-Wert übernommen | Standard, wenn Entra (HR) die verlässlichere Quelle ist |
| **UPS gewinnt** | Bei Konflikt und beim Erstabgleich wird der UPS-Wert übernommen | Wenn das User Profile bereits gepflegte Daten enthält, die nach Entra sollen |
| **Überspringen** | Nichts schreiben, Konflikt im Protokoll melden | Wenn jemand bewusst entscheiden soll; Konflikte im Register «Läufe & Protokoll» mit Filter «Konflikte» prüfen |

---

## 6. Transformationen

Die Transformation wirkt immer **von der Quelle zum Ziel**, also in Leserichtung der gewählten Richtung.

### Keine

Der Wert wird unverändert übernommen.

### Trim

Entfernt Leerzeichen am Anfang und Ende, leere Werte fallen weg.

| Quelle | Ziel |
|---|---|
| `"  4100 "` | `"4100"` |

### Grossbuchstaben / Kleinbuchstaben

| Transformation | Quelle | Ziel |
|---|---|---|
| Grossbuchstaben | `zh` | `ZH` |
| Kleinbuchstaben | `Max.Muster@Contoso.ch` | `max.muster@contoso.ch` |

### Wertzuordnung

Ersetzt Werte anhand einer Liste. Format: `Quelle=Ziel`, Einträge mit `;` getrennt. Gross-/Kleinschreibung und Leerzeichen um die Quelle werden ignoriert. `*=…` ist der Ersatzwert für alles, was nicht in der Liste steht.

Parameter: `ZH=Zürich; UR=Altdorf; LU=Luzern; *=Andere`

| Quelle | Ziel |
|---|---|
| `ZH` | `Zürich` |
| `ur` | `Altdorf` |
| `BE` | `Andere` |
| `BE` (ohne `*=` im Parameter) | `BE` (bleibt unverändert) |

### Vorlage

Baut einen neuen Text aus mehreren Werten. Platzhalter stehen in geschweiften Klammern.

- Bei **Entra → UPS** sind Platzhalter **Entra-Attribute** (auch `employeeOrgData.costCenter` oder Verzeichniserweiterungen).
- Bei **UPS → Entra** sind Platzhalter **UPS-Eigenschaften**.
- `{value}` ist der Wert des Quellattributs der Zuordnung selbst.
- Ist ein Platzhalter leer, entfernt der Dienst überzählige Trennzeichen (`/`, `-`, `,`, `|`) am Anfang und Ende.

Parameter: `{department} / {officeLocation}`

| department | officeLocation | Ziel |
|---|---|---|
| `Informatik` | `Altdorf` | `Informatik / Altdorf` |
| *(leer)* | `Altdorf` | `Altdorf` |

> Bei einer Vorlage ist das Entra-Attribut der Zuordnung nur der «Anker» (für `{value}`). Wähle das Attribut, dessen Änderung den Wert am ehesten beeinflusst.

### Mehrwertig

Teilt einen Text in mehrere Werte und schreibt sie als Mehrfachwert. Parameter ist das Trennzeichen (Standard `;`). Doppelte Werte werden entfernt.

| Quelle | Ziel (Mehrfachwert) |
|---|---|
| `SharePoint; Azure;;SharePoint` | `SharePoint`, `Azure` |

Die UPS-Eigenschaft muss als **Mehrfachwert** angelegt sein. Ist das Entra-Attribut eine mehrwertige Verzeichniserweiterung, wird automatisch mehrwertig geschrieben.

---

## 7. Leere Werte schreiben

| Einstellung | Quelle ist leer | Wirkung |
|---|---|---|
| **Aus** (Standard) | ja | Zielwert bleibt unverändert |
| **Ein** | ja | Zielwert wird gelöscht |

Schalte «Leer» nur ein, wenn die Quelle wirklich führend ist. Sonst löscht ein vorübergehend leerer Wert (z. B. während einer HR-Umstellung) gepflegte Daten.

---

## 8. Rezepte: typische Konfigurationen

### A – Kostenstelle ins Intranet (Entra → UPS)

| Entra-Attribut | UPS-Eigenschaft | Richtung | Transformation | Leer |
|---|---|---|---|---|
| `employeeOrgData.costCenter` | `Kostenstelle` | Entra → UPS | Trim | aus |

Typischer Einsatz: Kostenstelle auf Personenkarten, in der Suche oder in PnP Modern Search als Filter.

### B – Standortkürzel als Klartext (Wertzuordnung)

| Entra-Attribut | UPS-Eigenschaft | Richtung | Transformation | Parameter |
|---|---|---|---|---|
| `onPremisesExtensionAttributes.extensionAttribute3` | `Standort` | Entra → UPS | Wertzuordnung | `ZH=Zürich; UR=Altdorf; LU=Luzern; *=Andere` |

### C – Personalnummer aus eigener Verzeichniserweiterung

1. Unter **Attribute & Schema** die Erweiterung `personalnummer` (String) anlegen.
2. Die Erweiterung wird von HR oder einem Provisionierungs-Tool befüllt (z. B. Graph `PATCH /users/{id}`).
3. Zuordnung:

| Entra-Attribut | UPS-Eigenschaft | Richtung | Transformation |
|---|---|---|---|
| `extension_<appId>_personalnummer` | `Personalnummer` | Entra → UPS | Keine |

### D – Projektrolle aus SharePoint für dynamische Gruppen (UPS → Entra)

Ein bestehendes Tool pflegt die UPS-Eigenschaft `Projektrolle`. Damit sie in Entra in **dynamischen Gruppen** nutzbar ist, schreibt der Dienst sie in eine Verzeichniserweiterung. Das funktioniert auch bei AD-synchronisierten Benutzern.

| Entra-Attribut | UPS-Eigenschaft | Richtung | Transformation | Leer |
|---|---|---|---|---|
| `extension_<appId>_projektrolle` | `Projektrolle` | UPS → Entra | Trim | ein |

Regel einer dynamischen Gruppe: `user.extension_<appId>_projektrolle -eq "Projektleitung"`

### E – Kostenstelle beidseitig mit klarer Hoheit

| Entra-Attribut | UPS-Eigenschaft | Richtung | Bei Konflikt | Transformation |
|---|---|---|---|---|
| `extension_<appId>_kostenstelle` | `Kostenstelle` | Beidseitig | Entra gewinnt | Trim |

Beim ersten Lauf übernimmt der Dienst die Entra-Werte (Konfliktregel). Danach fliesst jede einseitige Änderung zur anderen Seite.

### F – Anzeige «Abteilung / Standort» (Vorlage)

| Entra-Attribut | UPS-Eigenschaft | Richtung | Transformation | Parameter |
|---|---|---|---|---|
| `department` | `OrgAnzeige` | Entra → UPS | Vorlage | `{department} / {officeLocation}` |

### G – Kompetenzen als Mehrfachwert

| Entra-Attribut | UPS-Eigenschaft | Richtung | Transformation | Parameter |
|---|---|---|---|---|
| `extension_<appId>_kompetenzen` (Text) | `Kompetenzen` (Mehrfachwert) | Entra → UPS | Mehrwertig | `;` |

---

## 9. Zeitplan

Der Zeitplan wird ohne Cron-Kenntnisse eingestellt. Das WebPart zeigt den Plan in Klartext und die nächsten drei Ausführungen. Alle Zeiten gelten für die Zeitzone Europe/Zurich, inklusive Sommerzeit.

| Gewünscht | Einstellung im WebPart | Erzeugter Cron |
|---|---|---|
| 2× täglich um 07:00 und 17:00 | Täglich zu festen Uhrzeiten · 07:00, 17:00 | `0 7,17 * * *` |
| Werktags um 06:30 | Täglich zu festen Uhrzeiten · 06:30 · Mo–Fr | `30 6 * * 1-5` |
| Jede Stunde | Jede Stunde · :00 | `0 * * * *` |
| Alle 15 Minuten während der Bürozeit | Alle paar Minuten · 15 · Nur zwischen 06:00 und 20:00 · Mo–Fr | `*/15 6-19 * * 1-5` |
| Alle 4 Stunden ab 06:00 | Alle paar Stunden · 4 · ab 06:00 | `0 6-23/4 * * *` |
| 07:30 und 17:15 | Täglich zu festen Uhrzeiten · 07:30, 17:15 | `30 7 * * * \| 15 17 * * *` |

Der Dienst prüft alle 5 Minuten, welche Profile fällig sind. Kürzere Intervalle als 5 Minuten sind daher nicht sinnvoll. Läuft ein Profil noch, wird der nächste fällige Termin übersprungen.

**Delta-Abfrage:** Profile, die nur Entra → UPS schreiben, holen nach dem ersten vollständigen Lauf nur noch die in Entra geänderten Benutzer. Das macht häufige Läufe günstig. «Vollständig abgleichen» (Menü beim Start-Button) erzwingt einen Gesamtabgleich.

---

## 10. Testen, bevor geschrieben wird

1. **Vorschau für einen Benutzer:** Im Profil-Editor unten eine UPN eingeben und «Vorschau berechnen». Der Dienst zeigt pro Zuordnung den Entra- und den UPS-Wert und was er tun würde. Dabei wird nichts geschrieben, auch nicht der gespeicherte Stand.
2. **Nur Testlauf:** Den Schalter im Profil einschalten. Läufe protokollieren alle geplanten Änderungen als «Testlauf – nicht geschrieben».
3. **Protokoll prüfen:** Register «Läufe & Protokoll», Filter «Änderungen», «Konflikte» oder «Fehler».
4. Erst dann «Nur Testlauf» ausschalten.

---

## 11. Häufige Fehlermeldungen

| Meldung im Protokoll | Ursache | Lösung |
|---|---|---|
| `Benutzer ist AD-synchronisiert – Rückschreiben nur in Verzeichniserweiterungen möglich` | UPS → Entra auf ein Standardattribut eines hybriden Benutzers | Eigene Verzeichniserweiterung als Ziel verwenden (Rezept D) |
| `Erweiterung stammt aus dem lokalen AD – nur dort änderbar` | Ziel ist eine per Entra Connect synchronisierte Erweiterung | Im lokalen AD pflegen oder eigene Erweiterung verwenden |
| `403 – … (Eigenschaft «Benutzer dürfen nicht bearbeiten» setzen bzw. Berechtigung prüfen)` | UPS-Eigenschaft ist für Benutzer bearbeitbar, oder die SharePoint-Berechtigung fehlt | Bearbeitungseinstellung ändern; im Register «Einstellungen» Berechtigungen prüfen |
| `Kein UPS-Profil vorhanden – übersprungen` | Benutzer hat SharePoint noch nie genutzt bzw. keine Lizenz | Kein Handlungsbedarf; das Profil entsteht bei der ersten Anmeldung |
| `400 – Property … does not exist` | Name der UPS-Eigenschaft falsch geschrieben | Internen Namen im Register «Attribute & Schema» nachschlagen |
| `Delta-Token abgelaufen – vollständiger Abgleich` | Profil lief länger nicht | Kein Handlungsbedarf |
| Viele Konflikte beim ersten beidseitigen Lauf | Beide Seiten hatten unterschiedliche Daten | Konfliktregel bewusst wählen, zuerst als Testlauf ausführen |
