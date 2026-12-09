# entra-ups-sync-admin (SPFx)

Admin-WebPart für den Entra-UPS-Sync-Dienst – läuft in SharePoint, als Teams-App (persönliche App und Tab) und in Microsoft 365.

- SPFx 1.24.2, Heft-Build, React 18, Fluent UI 8
- Node 22 LTS (siehe `engines` in `package.json`)

```bash
npm ci
npm run build   # → sharepoint/solution/entra-ups-sync-admin.sppkg
npm start       # lokale Workbench
```

Benötigte API-Berechtigung (wird beim Hochladen angefragt, im SharePoint Admin Center unter «API-Zugriff» genehmigen):

| Ressource | Bereich |
|---|---|
| Entra UPS Sync API | `user_impersonation` |

Gesamtdokumentation: [../README.md](../README.md)
