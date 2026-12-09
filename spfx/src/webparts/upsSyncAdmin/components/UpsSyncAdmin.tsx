import * as React from 'react';
import { DefaultButton, Layer, MessageBar, MessageBarType, Pivot, PivotItem, Spinner } from '@fluentui/react';
import { AadHttpClientFactory } from '@microsoft/sp-http';
import { IEntraSchema, IHealth, IProfileListItem, IRunRecord, IServiceConnection, ISyncProfile } from '../models';
import { SharePointService } from '../services/SharePointService';
import { ApiError, SyncApi } from '../services/SyncApi';
import { Chip } from './common';
import { ProfileEditor } from './ProfileEditor';
import { ProfilesView } from './ProfilesView';
import { RunsView } from './RunsView';
import { SchemaView } from './SchemaView';
import { SettingsView } from './SettingsView';
import { SetupWizard } from './SetupWizard';
import styles from './UpsSyncAdmin.module.scss';

export interface IUpsSyncAdminProps {
  sp: SharePointService;
  aadFactory: AadHttpClientFactory;
  tenantId: string;
  userUpn: string;
  hostLabel: string;
  /** Verbindung aus den WebPart-Eigenschaften (überschreibt die Mandanteneigenschaft). */
  localConnection?: IServiceConnection;
  templateUrl?: string;
  onSaveLocalConnection: (c: IServiceConnection) => void;
}

export const UpsSyncAdmin: React.FC<IUpsSyncAdminProps> = props => {
  const { sp } = props;
  const [connection, setConnection] = React.useState<IServiceConnection | undefined>(props.localConnection);
  const [loadingConfig, setLoadingConfig] = React.useState(!props.localConnection);
  const [setup, setSetup] = React.useState(false);
  const [tab, setTab] = React.useState('profiles');
  const [toast, setToast] = React.useState<string>();

  const [health, setHealth] = React.useState<IHealth>();
  const [healthError, setHealthError] = React.useState<unknown>();
  const [profiles, setProfiles] = React.useState<IProfileListItem[]>();
  const [profilesError, setProfilesError] = React.useState<unknown>();
  const [runs, setRuns] = React.useState<IRunRecord[]>();
  const [runsError, setRunsError] = React.useState<unknown>();
  const [schema, setSchema] = React.useState<IEntraSchema>();
  const [schemaError, setSchemaError] = React.useState<unknown>();
  const [upsNames, setUpsNames] = React.useState<string[]>();
  const [editing, setEditing] = React.useState<{ profile: ISyncProfile; isNew: boolean }>();

  const api = React.useMemo(() => connection ? new SyncApi(props.aadFactory, connection) : undefined, [connection]);

  const showToast = React.useCallback((m: string) => {
    setToast(m);
    window.setTimeout(() => setToast(t => (t === m ? undefined : t)), 4000);
  }, []);

  // Verbindung laden: WebPart-Eigenschaft, sonst Mandanteneigenschaft; ohne Verbindung startet der Assistent.
  React.useEffect(() => {
    if (props.localConnection) return;
    sp.readConnection().then(c => {
      setConnection(c);
      if (!c) setSetup(true);
      setLoadingConfig(false);
    }).catch(() => { setSetup(true); setLoadingConfig(false); });
  }, []);

  const loadProfiles = React.useCallback(() => {
    if (!api) return;
    setProfilesError(undefined);
    api.listProfiles().then(setProfiles).catch(setProfilesError);
  }, [api]);
  const loadRuns = React.useCallback(() => {
    if (!api) return;
    setRunsError(undefined);
    api.listRuns(undefined, 100).then(setRuns).catch(setRunsError);
  }, [api]);
  const loadSchema = React.useCallback(() => {
    if (!api) return;
    setSchemaError(undefined);
    api.entraSchema().then(setSchema).catch(setSchemaError);
  }, [api]);
  const loadUps = React.useCallback(async (): Promise<string[]> => {
    const names = await sp.upsPropertyNames();
    setUpsNames(names);
    return names;
  }, [sp]);

  React.useEffect(() => {
    if (!api || setup) return;
    api.health().then(h => { setHealth(h); setHealthError(undefined); }).catch(setHealthError);
    loadProfiles();
    loadRuns();
    loadSchema();
    loadUps().catch(() => setUpsNames([]));
  }, [api, setup]);

  // Laufende Profile automatisch aktualisieren
  React.useEffect(() => {
    if (!profiles?.some(p => p.running)) return;
    const t = window.setTimeout(() => { loadProfiles(); loadRuns(); }, 8000);
    return () => window.clearTimeout(t);
  }, [profiles]);

  if (loadingConfig) return <Spinner label="Lade Konfiguration …" style={{ padding: 32 }} />;

  const healthStatus = (healthError as ApiError | undefined)?.status;
  const header = (
    <div className={styles.header}>
      <div>
        <h1 className={styles.title}>Entra ID ↔ UPS Synchronisation</h1>
        <div className={styles.subtle}>{connection ? new URL(connection.apiUrl).hostname : 'Nicht verbunden'} · Managed Identity · {props.hostLabel}</div>
      </div>
      <div style={{ display: 'flex', gap: 10, alignItems: 'center', flexWrap: 'wrap' }}>
        {setup || !connection
          ? <Chip kind="warn">Einrichtung offen</Chip>
          : health ? <Chip kind="ok">Dienst erreichbar · v{health.version}</Chip>
            : !!healthError ? <Chip kind="err">Dienst nicht erreichbar</Chip> : <Chip kind="muted">Prüfe …</Chip>}
        <DefaultButton text="Einrichtungsassistent" iconProps={{ iconName: 'Settings' }} onClick={() => setSetup(true)} />
      </div>
    </div>
  );

  return (
    <div className={styles.root}>
      {header}
      {setup || !api
        ? <SetupWizard sp={sp} aadFactory={props.aadFactory} tenantId={props.tenantId} userUpn={props.userUpn}
          connection={connection} templateUrl={props.templateUrl} onToast={showToast}
          onConnected={(c, tenantWide) => { setConnection(c); if (!tenantWide) props.onSaveLocalConnection(c); }}
          onClose={() => { setSetup(false); setProfiles(undefined); }} />
        : <>
          {!!healthError && <MessageBar messageBarType={MessageBarType.error} isMultiline
            actions={<DefaultButton text="Einrichtungsassistent" onClick={() => setSetup(true)} />}>
            {healthStatus === 403
              ? 'Dir fehlt die Rolle UpsSync.Admin für diesen Dienst.'
              : `Der Dienst antwortet nicht: ${(healthError as Error).message}. Ist der API-Zugriff im SharePoint Admin Center genehmigt?`}
          </MessageBar>}
          <Pivot selectedKey={tab} onLinkClick={i => setTab(i?.props.itemKey ?? 'profiles')} headersOnly styles={{ root: { marginBottom: 16 } }}>
            <PivotItem itemKey="profiles" headerText="Sync-Profile" />
            <PivotItem itemKey="schema" headerText="Attribute & Schema" />
            <PivotItem itemKey="runs" headerText="Läufe & Protokoll" />
            <PivotItem itemKey="settings" headerText="Einstellungen" />
          </Pivot>
          {tab === 'profiles' &&
            <ProfilesView api={api} items={profiles} runs={runs} error={profilesError} onToast={showToast}
              onReload={() => { loadProfiles(); loadRuns(); }}
              onEdit={(profile, isNew) => setEditing({ profile, isNew })} />}
          {tab === 'schema' &&
            <SchemaView api={api} sp={sp} schema={schema} schemaError={schemaError} upsNames={upsNames} profiles={profiles}
              onReloadSchema={loadSchema} onReloadUps={loadUps} onToast={showToast} />}
          {tab === 'runs' && <RunsView api={api} runs={runs} error={runsError} onReload={loadRuns} />}
          {tab === 'settings' && <SettingsView api={api} health={health} onOpenSetup={() => setSetup(true)} onToast={showToast} />}
        </>}

      {editing && api &&
        <ProfileEditor api={api} profile={editing.profile} isNew={editing.isNew} schema={schema} upsNames={upsNames ?? []}
          currentUserUpn={props.userUpn} onClose={() => setEditing(undefined)}
          onSaved={(_, msg) => { setEditing(undefined); showToast(msg); loadProfiles(); loadRuns(); }} />}

      {toast &&
        <Layer>
          <div role="status" style={{
            position: 'fixed', left: '50%', bottom: 32, transform: 'translateX(-50%)', background: '#242424', color: '#fff',
            padding: '12px 18px', borderRadius: 8, boxShadow: '0 8px 24px rgba(0,0,0,.24)', maxWidth: '90%', fontSize: 14
          }}>{toast}</div>
        </Layer>}
    </div>
  );
};
