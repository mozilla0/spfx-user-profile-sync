import * as React from 'react';
import {
  DefaultButton, MessageBar, MessageBarType, Panel, PanelType, PrimaryButton, Spinner, SpinnerSize, Stack, TextField, Toggle
} from '@fluentui/react';
import { IEntraSchema, IPreviewDecision, ISyncProfile } from '../models';
import { SyncApi } from '../services/SyncApi';
import { ErrorBar } from './common';
import { MappingTable, validateMapping } from './MappingTable';
import { ScheduleEditor } from './ScheduleEditor';
import styles from './UpsSyncAdmin.module.scss';

export const ProfileEditor: React.FC<{
  api: SyncApi;
  profile: ISyncProfile;
  isNew: boolean;
  schema?: IEntraSchema;
  upsNames: string[];
  currentUserUpn: string;
  onClose: () => void;
  onSaved: (p: ISyncProfile, message: string) => void;
}> = ({ api, profile, isNew, schema, upsNames, currentUserUpn, onClose, onSaved }) => {
  const [p, setP] = React.useState<ISyncProfile>(profile);
  const [busy, setBusy] = React.useState(false);
  const [error, setError] = React.useState<unknown>();
  const [upn, setUpn] = React.useState(currentUserUpn);
  const [preview, setPreview] = React.useState<IPreviewDecision[]>();
  const [previewBusy, setPreviewBusy] = React.useState(false);

  const twoWayOrBack = p.mappings.some(m => m.direction !== 'ToUps');
  const invalid = !p.name.trim() || p.mappings.some(m => validateMapping(m).length > 0);

  const save = async (thenDryRun: boolean): Promise<void> => {
    setBusy(true);
    setError(undefined);
    try {
      const saved = await api.saveProfile(p);
      if (thenDryRun) await api.runProfile(saved.id, true, true);
      onSaved(saved, thenDryRun ? `Gespeichert – Testlauf für «${saved.name}» eingereiht.` : 'Profil gespeichert.');
    } catch (e) {
      setError(e);
    } finally {
      setBusy(false);
    }
  };

  const runPreview = async (): Promise<void> => {
    setPreviewBusy(true);
    setError(undefined);
    try {
      setPreview(await api.preview(p, upn.trim()));
    } catch (e) {
      setError(e);
    } finally {
      setPreviewBusy(false);
    }
  };

  return (
    <Panel isOpen type={PanelType.custom} customWidth="1100px" headerText={isNew ? 'Neues Profil' : 'Profil bearbeiten'}
      onDismiss={onClose} isFooterAtBottom closeButtonAriaLabel="Schliessen"
      onRenderFooterContent={() => (
        <Stack horizontal tokens={{ childrenGap: 8 }} horizontalAlign="end">
          {busy && <Spinner size={SpinnerSize.small} />}
          <DefaultButton text="Abbrechen" onClick={onClose} disabled={busy} />
          <DefaultButton text="Speichern & Testlauf" onClick={() => save(true)} disabled={busy || invalid} />
          <PrimaryButton text="Speichern" onClick={() => save(false)} disabled={busy || invalid} />
        </Stack>
      )}>
      <Stack tokens={{ childrenGap: 18 }} style={{ paddingTop: 8 }}>
        <ErrorBar error={error} onDismiss={() => setError(undefined)} />

        <Stack horizontal wrap tokens={{ childrenGap: 20 }} verticalAlign="end">
          <TextField label="Name" required value={p.name} onChange={(_, v) => setP({ ...p, name: v ?? '' })} styles={{ root: { minWidth: 320 } }} />
          <Toggle label="Profil aktiv" checked={p.enabled} onChange={(_, c) => setP({ ...p, enabled: !!c })} />
          <Toggle label="Nur Testlauf (nichts schreiben)" checked={p.dryRunOnly} onChange={(_, c) => setP({ ...p, dryRunOnly: !!c })} />
          <Toggle label="Delta-Abfrage verwenden" checked={p.useDelta} disabled={twoWayOrBack}
            onChange={(_, c) => setP({ ...p, useDelta: !!c })} />
        </Stack>
        {twoWayOrBack &&
          <MessageBar messageBarType={MessageBarType.info}>
            Dieses Profil schreibt auch nach Entra ID. Änderungen im User Profile lassen sich nicht per Delta erkennen –
            jeder Lauf prüft deshalb alle Benutzer im Bereich.
          </MessageBar>}

        <div className={styles.card}>
          <div className={styles.cardHeader}><h3>Zeitplan</h3></div>
          <div className={styles.cardBody}>
            <ScheduleEditor value={p.schedule} onChange={schedule => setP({ ...p, schedule })} />
          </div>
        </div>

        <div className={styles.card}>
          <div className={styles.cardHeader}><h3>Benutzerbereich</h3></div>
          <div className={styles.cardBody}>
            <Stack horizontal wrap tokens={{ childrenGap: 14 }}>
              <TextField label="Benutzerfilter (Graph OData)" className={styles.mono} styles={{ root: { flex: '2 1 380px' } }}
                value={p.scope.userFilter ?? ''} onChange={(_, v) => setP({ ...p, scope: { ...p.scope, userFilter: v } })}
                description="z. B. accountEnabled eq true and userType eq 'Member'" />
              <TextField label="Nur Mitglieder der Gruppe (Objekt-ID, optional)" className={styles.mono} styles={{ root: { flex: '1 1 300px' } }}
                value={p.scope.groupId ?? ''} onChange={(_, v) => setP({ ...p, scope: { ...p.scope, groupId: v?.trim() || undefined } })}
                description="Verschachtelte Gruppen werden berücksichtigt" />
            </Stack>
          </div>
        </div>

        <div className={styles.card}>
          <div className={styles.cardHeader}><h3>Attribut-Zuordnungen</h3></div>
          <div className={styles.cardBody}>
            <MappingTable mappings={p.mappings} schema={schema} upsNames={upsNames} onChange={mappings => setP({ ...p, mappings })} />
          </div>
        </div>

        <div className={styles.card}>
          <div className={styles.cardHeader}><h3>Vorschau für einen Benutzer</h3></div>
          <div className={styles.cardBody}>
            <Stack horizontal wrap tokens={{ childrenGap: 10 }} verticalAlign="end">
              <TextField label="UPN" value={upn} onChange={(_, v) => setUpn(v ?? '')} styles={{ root: { minWidth: 320 } }} />
              <DefaultButton text="Vorschau berechnen" onClick={runPreview} disabled={previewBusy || invalid || !upn.trim()} />
              {previewBusy && <Spinner size={SpinnerSize.small} />}
            </Stack>
            {preview &&
              <div className={styles.tableWrap} style={{ marginTop: 12 }}>
                <table className={styles.table}>
                  <thead><tr>
                    <th style={{ width: '28%' }}>Zuordnung</th><th style={{ width: '18%' }}>Entra</th><th style={{ width: '18%' }}>UPS</th>
                    <th style={{ width: '24%' }}>Aktion</th><th style={{ width: '12%' }}>Neuer Wert</th>
                  </tr></thead>
                  <tbody>
                    {preview.map((d, i) => (
                      <tr key={i}>
                        <td className={styles.mono}>{d.attribute}</td>
                        <td>{d.entraValue ?? '—'}</td>
                        <td>{d.upsValue ?? '—'}</td>
                        <td style={{ fontWeight: d.target ? 600 : 400 }}>{d.action}</td>
                        <td>{d.newValue ?? ''}</td>
                      </tr>
                    ))}
                  </tbody>
                </table>
              </div>}
          </div>
        </div>
      </Stack>
    </Panel>
  );
};
