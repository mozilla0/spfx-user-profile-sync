import { SPHttpClient } from '@microsoft/sp-http';
import { IServiceConnection } from '../models';

const STORAGE_KEY = 'UpsSync.Config';

/**
 * SharePoint-seitige Funktionen: Mandanteneigenschaft mit der Dienst-Verbindung (gilt für alle Instanzen,
 * auch in Teams) und die Liste der UPS-Eigenschaften aus dem eigenen Profil.
 */
export class SharePointService {
  public constructor(private readonly _sp: SPHttpClient, private readonly _webUrl: string, private readonly _tenantUrl: string) { }

  public get tenantUrl(): string { return this._tenantUrl; }

  public get adminUrl(): string {
    const host = new URL(this._tenantUrl).hostname.replace('.sharepoint.com', '-admin.sharepoint.com');
    return `https://${host}`;
  }

  public async readConnection(): Promise<IServiceConnection | undefined> {
    try {
      const resp = await this._sp.get(`${this._webUrl}/_api/web/GetStorageEntity('${STORAGE_KEY}')`, SPHttpClient.configurations.v1,
        { headers: { Accept: 'application/json;odata=nometadata' } });
      if (!resp.ok) return undefined;
      const json = await resp.json();
      return json?.Value ? JSON.parse(json.Value) as IServiceConnection : undefined;
    } catch {
      return undefined;
    }
  }

  public async appCatalogUrl(): Promise<string | undefined> {
    const resp = await this._sp.get(`${this._webUrl}/_api/SP_TenantSettings_Current`, SPHttpClient.configurations.v1,
      { headers: { Accept: 'application/json;odata=nometadata' } });
    if (!resp.ok) return undefined;
    const json = await resp.json();
    return json?.CorporateCatalogUrl || undefined;
  }

  /** Speichert die Verbindung als Mandanteneigenschaft (benötigt Admin-Rechte auf dem App-Katalog). */
  public async saveConnection(connection: IServiceConnection): Promise<void> {
    const catalog = await this.appCatalogUrl();
    if (!catalog) throw new Error('Kein Tenant-App-Katalog gefunden.');
    const resp = await this._sp.post(`${catalog}/_api/web/SetStorageEntity`, SPHttpClient.configurations.v1, {
      headers: { Accept: 'application/json;odata=nometadata', 'Content-Type': 'application/json;odata=nometadata' },
      body: JSON.stringify({
        key: STORAGE_KEY,
        value: JSON.stringify(connection),
        description: 'Verbindung des Entra-UPS-Sync-WebParts zum Sync-Dienst',
        comments: 'Gesetzt durch den Einrichtungsassistenten'
      })
    });
    if (!resp.ok) {
      const text = await resp.text();
      throw new Error(`Mandanteneigenschaft konnte nicht gespeichert werden (${resp.status}). ${text.slice(0, 200)}`);
    }
  }

  /** Interne Namen aller UPS-Eigenschaften (aus dem Profil des angemeldeten Benutzers). */
  public async upsPropertyNames(): Promise<string[]> {
    const resp = await this._sp.get(`${this._webUrl}/_api/SP.UserProfiles.PeopleManager/GetMyProperties?$select=UserProfileProperties`,
      SPHttpClient.configurations.v1, { headers: { Accept: 'application/json;odata=nometadata' } });
    if (!resp.ok) throw new Error(`User Profile konnte nicht gelesen werden (${resp.status}).`);
    const json = await resp.json();
    const props: { Key: string }[] = json?.UserProfileProperties ?? [];
    return props.map(p => p.Key).filter(k => !!k).sort((a, b) => a.localeCompare(b));
  }

  /** Seite «Benutzereigenschaften verwalten» im SharePoint Admin Center (klassische UPS-Verwaltung). */
  public get manageUserPropertiesUrl(): string {
    return `${this.adminUrl}/_layouts/15/TenantProfileAdmin/MgrProperty.aspx?ProfileType=User`;
  }

  public get apiAccessUrl(): string {
    return `${this.adminUrl}/_layouts/15/online/AdminHome.aspx#/webApiPermissionManagement`;
  }
}
