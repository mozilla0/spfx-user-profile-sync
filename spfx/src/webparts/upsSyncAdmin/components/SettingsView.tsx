import * as React from 'react';
import { DefaultButton, PrimaryButton, SpinButton, Spinner, Stack, TextField } from '@fluentui/react';
import { IHealth, IPermissionCheck, IServiceSettings } from '../models';
import { SyncApi } from '../services/SyncApi';
import { Chip, ErrorBar } from './common';
import styles from './UpsSyncAdmin.module.scss';

export const SettingsView: React.FC<{ api: SyncApi; health?: IHealth; onOpenSetup: () => void; onToast: (m: string) => void }> =
  ({ api, health, onOpenSetup, onToast }) => {
    const [settings, setSettings] = React.useState<IServiceSettings>();
    const [perms, setPerms] = React.useState<IPermissionCheck[]>();
    const [error, setError] = React.useState<unknown>();
    const [busy, setBusy] = React.useState(false);

    React.useEffect(() => {
      api.settings().then(setSettings).catch(setError);
      api.permissions().then(setPerms).catch(setError);
    }, []);

    const save = async (): Promise<void> => {
      if (!settings) return;
      setBusy(true);
      try {
        setSettings(await api.saveSettings(settings));
        onToast('Einstellungen gespeichert.');
      } catch (e) { setError(e); } finally { setBusy(false); }
    };

    return (
      <div>
        <ErrorBar error={error} onDismiss={() => setError(undefined)} />
        <div className={styles.columns}>
          <div className={styles.card}>
            <div className={styles.cardHeader}><h2>Verbindung &amp; Dienst</h2>
              <DefaultButton text="Einrichtungsassistent" iconProps={{ iconName: 'Settings' }} onClick={onOpenSetup} /></div>
            <div className={styles.cardBody}>
              <Stack tokens={{ childrenGap: 12 }}>
                <TextField label="Dienst-URL" readOnly value={api.connection.apiUrl} className={styles.mono} />
                <TextField label="App-ID-URI" readOnly value={api.connection.appIdUri} className={styles.mono} />
                <TextField label="SharePoint Admin" readOnly value={health?.spoAdminUrl ?? ''} />
                <div className={styles.subtle}>Dienstversion {health?.version ?? '…'} · angemeldet als {health?.caller ?? '…'}</div>
                {!settings && <Spinner />}
                {settings && <>
                  <SpinButton label="Max. parallele Anfragen" min={1} max={32} step={1} value={String(settings.maxParallel)}
                    onChange={(_, v) => setSettings({ ...settings, maxParallel: Number(v) || 8 })} styles={{ root: { maxWidth: 260 } }} />
                  <SpinButton label="Protokoll aufbewahren (Tage)" min={1} max={365} step={1} value={String(settings.retentionDays)}
                    onChange={(_, v) => setSettings({ ...settings, retentionDays: Number(v) || 30 })} styles={{ root: { maxWidth: 260 } }} />
                  <SpinButton label="Max. Protokolleinträge je Lauf" min={100} max={50000} step={500} value={String(settings.maxLogEntriesPerRun)}
                    onChange={(_, v) => setSettings({ ...settings, maxLogEntriesPerRun: Number(v) || 5000 })} styles={{ root: { maxWidth: 260 } }} />
                  <div><PrimaryButton text="Speichern" onClick={save} disabled={busy} /></div>
                </>}
              </Stack>
            </div>
          </div>
          <div className={styles.card}>
            <div className={styles.cardHeader}><h2>Berechtigungen der Managed Identity</h2>
              <DefaultButton text="Erneut prüfen" iconProps={{ iconName: 'Refresh' }} onClick={() => { setPerms(undefined); api.permissions().then(setPerms).catch(setError); }} /></div>
            <div className={styles.cardBody}>
              {!perms && <Spinner label="Dienst prüft Berechtigungen …" />}
              {perms?.map(p => (
                <div key={p.name} className={styles.checkRow}>
                  <div><div style={{ fontWeight: 600 }}>{p.name}</div><div className={styles.subtle}>{p.detail ?? p.purpose}</div></div>
                  <Chip kind={p.ok ? 'ok' : 'err'}>{p.ok ? 'OK' : 'Fehlt'}</Chip>
                </div>
              ))}
              {perms && perms.some(p => !p.ok) &&
                <p className={styles.subtle} style={{ marginTop: 10 }}>
                  Fehlende Berechtigungen ergänzt ein erneuter Aufruf von <span className={styles.mono}>scripts/Deploy-UpsSync.ps1</span>.
                  Neue Rechte wirken teils erst nach einem Neustart der Function App.
                </p>}
            </div>
          </div>
        </div>
      </div>
    );
  };
