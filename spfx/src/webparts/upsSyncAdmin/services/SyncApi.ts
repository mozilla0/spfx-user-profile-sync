import { AadHttpClient, AadHttpClientFactory, HttpClientResponse, IHttpClientOptions } from '@microsoft/sp-http';
import {
  IEntraSchema, IHealth, ILogEntry, IPermissionCheck, IPreviewDecision, IProfileListItem,
  IRunRecord, IServiceConnection, IServiceSettings, ISyncProfile, LogKind
} from '../models';

export class ApiError extends Error {
  public constructor(public readonly status: number, message: string, public readonly details: string[] = []) {
    super(message);
  }
}

/** Zugriff auf den Sync-Dienst mit dem Token des angemeldeten Benutzers (AadHttpClient, keine Schlüssel im Client). */
export class SyncApi {
  private _client: AadHttpClient | undefined;

  public constructor(private readonly _factory: AadHttpClientFactory, private readonly _connection: IServiceConnection) { }

  public get connection(): IServiceConnection { return this._connection; }

  private async client(): Promise<AadHttpClient> {
    if (!this._client) this._client = await this._factory.getClient(this._connection.appIdUri);
    return this._client;
  }

  private async send<T>(method: string, path: string, body?: unknown): Promise<T> {
    const client = await this.client();
    const options: IHttpClientOptions = {
      method,
      headers: { 'Accept': 'application/json', 'Content-Type': 'application/json' },
      body: body === undefined ? undefined : JSON.stringify(body)
    };
    const url = `${this._connection.apiUrl.replace(/\/$/, '')}/${path}`;
    let resp: HttpClientResponse;
    try {
      resp = await client.fetch(url, AadHttpClient.configurations.v1, options);
    } catch (e) {
      throw new ApiError(0, `Dienst nicht erreichbar: ${(e as Error).message}`);
    }
    if (resp.status === 204) return undefined as unknown as T;
    const text = await resp.text();
    const json = text ? JSON.parse(text) : undefined;
    if (!resp.ok) {
      throw new ApiError(resp.status, json?.error ?? `Fehler ${resp.status}`, json?.details ?? []);
    }
    return json as T;
  }

  public health(): Promise<IHealth> { return this.send('GET', 'health'); }
  public permissions(): Promise<IPermissionCheck[]> { return this.send('GET', 'health/permissions'); }

  public listProfiles(): Promise<IProfileListItem[]> { return this.send('GET', 'profiles'); }
  public saveProfile(p: ISyncProfile): Promise<ISyncProfile> { return this.send('PUT', `profiles/${encodeURIComponent(p.id)}`, p); }
  public deleteProfile(id: string): Promise<void> { return this.send('DELETE', `profiles/${encodeURIComponent(id)}`); }
  public runProfile(id: string, full: boolean, dryRun: boolean): Promise<IRunRecord> {
    return this.send('POST', `profiles/${encodeURIComponent(id)}/run`, { full, dryRun });
  }
  public preview(p: ISyncProfile, upn: string): Promise<IPreviewDecision[]> {
    return this.send('POST', `profiles/${encodeURIComponent(p.id)}/preview`, { upn, profile: p });
  }

  public listRuns(profileId?: string, top: number = 50): Promise<IRunRecord[]> {
    const q = `top=${top}` + (profileId ? `&profileId=${encodeURIComponent(profileId)}` : '');
    return this.send('GET', `runs?${q}`);
  }
  public runLog(runId: string, kind?: LogKind): Promise<ILogEntry[]> {
    return this.send('GET', `runs/${encodeURIComponent(runId)}/log${kind ? `?kind=${kind}` : ''}`);
  }

  public entraSchema(): Promise<IEntraSchema> { return this.send('GET', 'schema/entra'); }
  public createExtension(name: string, dataType: string, isMultiValued: boolean): Promise<unknown> {
    return this.send('POST', 'schema/entra/extensions', { name, dataType, isMultiValued });
  }

  public settings(): Promise<IServiceSettings> { return this.send('GET', 'settings'); }
  public saveSettings(s: IServiceSettings): Promise<IServiceSettings> { return this.send('PUT', 'settings', s); }
}
