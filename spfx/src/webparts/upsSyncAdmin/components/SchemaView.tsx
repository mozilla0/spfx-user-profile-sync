import * as React from 'react';
import {
  Checkbox, DefaultButton, Dropdown, Link, MessageBar, MessageBarType, PrimaryButton, Spinner, SpinnerSize, Stack, TextField
} from '@fluentui/react';
import { IEntraSchema, IProfileListItem } from '../models';
import { SharePointService } from '../services/SharePointService';
import { SyncApi } from '../services/SyncApi';
import { Chip, ErrorBar } from './common';
import styles from './UpsSyncAdmin.module.scss';

const EntraCard: React.FC<{ api: SyncApi; schema?: IEntraSchema; onChanged: () => void; onToast: (m: string) => void }> =
  ({ api, schema, onChanged, onToast }) => {
    const [open, setOpen] = React.useState(false);
    const [name, setName] = React.useState('');
    const [type, setType] = React.useState('String');
    const [multi, setMulti] = React.useState(false);
    const [busy, setBusy] = React.useState(false);
    const [error, setError] = React.useState<unknown>();

    const create = async (): Promise<void> => {
      setBusy(true);
      setError(undefined);
      try {
        await api.createExtension(name, type, multi);
        onToast(`Verzeichniserweiterung «${name}» angelegt.`);
        setOpen(false);
        setName('');
        onChanged();
      } catch (e) { setError(e); } finally { setBusy(false); }
    };

    return (
      <div className={styles.card}>
        <div className={styles.cardHeader}>
          <div>
            <h2>Entra ID – Verzeichniserweiterungen</h2>
            <div className={styles.subtle}>Zusätzlich: extensionAttribute1–15, employeeOrgData, employeeType u. a.</div>
          </div>
          <PrimaryButton text="+ Erweiterung anlegen" onClick={() => setOpen(!open)} />
        </div>
        {open &&
          <div className={styles.cardBody} style={{ borderBottom: '1px solid #e0e0e0' }}>
            <ErrorBar error={error} onDismiss={() => setError(undefined)} />
            <Stack horizontal wrap tokens={{ childrenGap: 12 }} verticalAlign="end">
              <TextField label="Name" value={name} placeholder="z. B. eintrittsdatum" styles={{ root: { minWidth: 220 } }}
                onChange={(_, v) => setName((v ?? '').replace(/[^A-Za-z0-9]/g, ''))} />
              <Dropdown label="Datentyp" selectedKey={type} styles={{ root: { minWidth: 140 } }}
                options={['String', 'Integer', 'Boolean', 'DateTime'].map(t => ({ key: t, text: t }))} onChange={(_, o) => setType(String(o!.key))} />
              <Checkbox label="Mehrwertig" checked={multi} onChange={(_, c) => setMulti(!!c)} styles={{ root: { marginBottom: 8 } }} />
              <PrimaryButton text="Anlegen" disabled={!name || busy} onClick={create} />
              {busy && <Spinner size={SpinnerSize.small} />}
            </Stack>
            <div className={styles.subtle} style={{ marginTop: 8 }}>
              Wird auf der App-Registrierung des Dienstes angelegt: <span className={styles.mono}>{schema?.extensionPrefix ?? 'extension_<appId>_'}{name || 'name'}</span>.
              Erweiterungen lassen sich später nicht umbenennen.
            </div>
          </div>}
        {!schema && <Spinner style={{ padding: 20 }} />}
        {schema &&
          <div className={styles.tableWrap}>
            <table className={styles.table} style={{ minWidth: 460 }}>
              <thead><tr><th style={{ width: '56%' }}>Attribut</th><th style={{ width: '14%' }}>Typ</th><th style={{ width: '12%' }}>Mehrw.</th><th style={{ width: '18%' }}>Quelle</th></tr></thead>
              <tbody>
                {schema.directoryExtensions.map(e => (
                  <tr key={e.name}>
                    <td className={styles.mono}>{e.name}</td>
                    <td>{e.dataType}</td>
                    <td>{e.isMultiValued ? 'Ja' : 'Nein'}</td>
                    <td>{e.isSyncedFromOnPremises ? <Chip kind="muted">AD-Sync</Chip> : e.ownApp ? <Chip kind="info">Diese App</Chip> : <Chip kind="muted">Andere App</Chip>}</td>
                  </tr>
                ))}
                {schema.directoryExtensions.length === 0 && <tr><td colSpan={4} className={styles.subtle}>Keine Verzeichniserweiterungen vorhanden.</td></tr>}
              </tbody>
            </table>
          </div>}
      </div>
    );
  };

const UpsCard: React.FC<{
  sp: SharePointService; upsNames?: string[]; profiles?: IProfileListItem[]; onReload: () => Promise<string[]>; onToast: (m: string) => void;
}> = ({ sp, upsNames, profiles, onReload, onToast }) => {
  const [step, setStep] = React.useState(0);
  const [name, setName] = React.useState('');
  const [display, setDisplay] = React.useState('');
  const [found, setFound] = React.useState(false);
  const timer = React.useRef<number>();

  React.useEffect(() => () => window.clearInterval(timer.current), []);

  const startCheck = (): void => {
    setStep(3);
    setFound(false);
    const check = async (): Promise<void> => {
      const names = await onReload();
      if (names.some(n => n.toLowerCase() === name.toLowerCase())) {
        setFound(true);
        window.clearInterval(timer.current);
        onToast(`«${name}» ist im User Profile vorhanden.`);
      }
    };
    check().catch(() => undefined);
    window.clearInterval(timer.current);
    timer.current = window.setInterval(() => { check().catch(() => undefined); }, 5000);
  };

  const usedIn = (prop: string): string =>
    (profiles ?? []).filter(i => i.profile.mappings.some(m => m.upsProperty.toLowerCase() === prop.toLowerCase())).map(i => i.profile.name).join(', ');

  const stepStyle = (n: number): string =>
    `${styles.chip} ${step === n ? styles.chip_info : step > n ? styles.chip_ok : styles.chip_muted}`;

  return (
    <div className={styles.card}>
      <div className={styles.cardHeader}>
        <div>
          <h2>SharePoint – User Profile Eigenschaften</h2>
          <div className={styles.subtle}>Gelesen aus deinem eigenen Profil</div>
        </div>
        <PrimaryButton text="+ UPS-Eigenschaft anlegen" onClick={() => { setStep(1); setFound(false); }} />
      </div>
      {step > 0 &&
        <div className={styles.cardBody} style={{ borderBottom: '1px solid #e0e0e0' }}>
          <Stack horizontal wrap tokens={{ childrenGap: 8 }} style={{ marginBottom: 12 }}>
            <span className={stepStyle(1)}>1 · Definieren</span>
            <span className={stepStyle(2)}>2 · Im Admin Center anlegen</span>
            <span className={stepStyle(3)}>3 · Prüfen</span>
          </Stack>
          {step === 1 &&
            <Stack horizontal wrap tokens={{ childrenGap: 12 }} verticalAlign="end">
              <TextField label="Interner Name" value={name} onChange={(_, v) => setName((v ?? '').replace(/\s/g, ''))} styles={{ root: { minWidth: 200 } }} />
              <TextField label="Anzeigename" value={display} onChange={(_, v) => setDisplay(v ?? '')} styles={{ root: { minWidth: 200 } }} />
              <PrimaryButton text="Weiter" disabled={!name} onClick={() => { if (!display) setDisplay(name); setStep(2); }} />
              <DefaultButton text="Abbrechen" onClick={() => setStep(0)} />
            </Stack>}
          {step === 2 &&
            <Stack tokens={{ childrenGap: 10 }}>
              <MessageBar messageBarType={MessageBarType.info} isMultiline>
                Microsoft bietet keine Schnittstelle zum Anlegen von UPS-Eigenschaften. Lege sie im Admin Center
                über «Neue Eigenschaft» mit diesen Werten an:
              </MessageBar>
              <div className={styles.card} style={{ padding: '10px 12px', display: 'grid', gridTemplateColumns: '170px 1fr', gap: '6px 12px', fontSize: 13 }}>
                <span className={styles.subtle}>Name</span><span className={styles.mono}>{name}</span>
                <span className={styles.subtle}>Anzeigename</span><span>{display}</span>
                <span className={styles.subtle}>Typ</span><span>string (Einzelwert), Länge 250 – oder «string (Mehrfachwert)»</span>
                <span className={styles.subtle}>Standardrichtlinie</span><span>Optional · Jeder</span>
                <span className={styles.subtle}>Bearbeitung</span><strong>Benutzern das Bearbeiten nicht erlauben</strong>
                <span className={styles.subtle}>Suche</span><span>Indiziert (für Suche, PnP Modern Search und Copilot)</span>
              </div>
              <Stack horizontal wrap tokens={{ childrenGap: 8 }}>
                <DefaultButton text="Admin Center öffnen" iconProps={{ iconName: 'OpenInNewWindow' }} href={sp.manageUserPropertiesUrl} target="_blank" />
                <PrimaryButton text="Angelegt – jetzt prüfen" onClick={startCheck} />
              </Stack>
            </Stack>}
          {step === 3 &&
            <Stack horizontal wrap tokens={{ childrenGap: 10 }} verticalAlign="center" horizontalAlign="space-between">
              {found
                ? <Chip kind="ok">✓ «{name}» ist im User Profile vorhanden</Chip>
                : <Stack horizontal tokens={{ childrenGap: 8 }} verticalAlign="center"><Spinner size={SpinnerSize.small} /><span>Prüfe alle 5 Sekunden … (neue Eigenschaften erscheinen oft erst nach einigen Minuten)</span></Stack>}
              <DefaultButton text="Schliessen" onClick={() => { window.clearInterval(timer.current); setStep(0); }} />
            </Stack>}
        </div>}
      {!upsNames && <Spinner style={{ padding: 20 }} />}
      {upsNames &&
        <div className={styles.tableWrap} style={{ maxHeight: 520, overflowY: 'auto' }}>
          <table className={styles.table} style={{ minWidth: 420 }}>
            <thead><tr><th style={{ width: '50%' }}>Eigenschaft</th><th style={{ width: '50%' }}>Verwendet in</th></tr></thead>
            <tbody>
              {upsNames.map(n => {
                const used = usedIn(n);
                return <tr key={n}><td className={styles.mono}>{n}</td><td>{used || <span className={styles.subtle}>—</span>}</td></tr>;
              })}
            </tbody>
          </table>
        </div>}
      <div className={styles.cardBody}>
        <Link href={sp.manageUserPropertiesUrl} target="_blank">Benutzereigenschaften im Admin Center verwalten</Link>
      </div>
    </div>
  );
};

export const SchemaView: React.FC<{
  api: SyncApi; sp: SharePointService; schema?: IEntraSchema; schemaError?: unknown; upsNames?: string[];
  profiles?: IProfileListItem[]; onReloadSchema: () => void; onReloadUps: () => Promise<string[]>; onToast: (m: string) => void;
}> = props => (
  <div>
    <ErrorBar error={props.schemaError} />
    <div className={styles.columns}>
      <EntraCard api={props.api} schema={props.schema} onChanged={props.onReloadSchema} onToast={props.onToast} />
      <UpsCard sp={props.sp} upsNames={props.upsNames} profiles={props.profiles} onReload={props.onReloadUps} onToast={props.onToast} />
    </div>
  </div>
);
