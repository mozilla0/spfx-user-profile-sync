import * as React from 'react';
import {
  Checkbox, DefaultButton, Dropdown, Link, MessageBar, MessageBarType, PrimaryButton, Spinner, SpinnerSize, Stack, TextField
} from '@fluentui/react';
import { AadHttpClientFactory } from '@microsoft/sp-http';
import { IHealth, IPermissionCheck, IServiceConnection } from '../models';
import { SharePointService } from '../services/SharePointService';
import { ApiError, SyncApi } from '../services/SyncApi';
import { Chip, ErrorBar, newProfile, ProfileTemplate } from './common';
import styles from './UpsSyncAdmin.module.scss';

interface IStepState { done: boolean; }

export interface ISetupWizardProps {
  sp: SharePointService;
  aadFactory: AadHttpClientFactory;
  tenantId: string;
  userUpn: string;
  connection?: IServiceConnection;
  templateUrl?: string;
  onConnected: (c: IServiceConnection, savedTenantWide: boolean) => void;
  onClose: () => void;
  onToast: (m: string) => void;
}

const STEPS = [
  ['Willkommen', 'Voraussetzungen'],
  ['Azure bereitstellen', 'Function, Storage, Identität'],
  ['Dienst verbinden', 'Verbindungscode'],
  ['API-Zugriff', 'Im Admin Center genehmigen'],
  ['Berechtigungen', 'Selbsttest des Dienstes'],
  ['Admins & Teams', 'Rolle und Teams-App'],
  ['Erstes Profil', 'Vorlage wählen']
];

function decodeSetupCode(code: string): IServiceConnection {
  const trimmed = code.trim();
  let json: string;
  try {
    json = new TextDecoder().decode(Uint8Array.from(atob(trimmed), ch => ch.charCodeAt(0)));
  } catch {
    json = trimmed; // auch direkt eingefügtes JSON akzeptieren
  }
  const c = JSON.parse(json) as IServiceConnection;
  if (!c.apiUrl || !c.appIdUri || !/^https:\/\//.test(c.apiUrl)) throw new Error('Verbindungscode unvollständig (apiUrl/appIdUri fehlen).');
  return c;
}

export const SetupWizard: React.FC<ISetupWizardProps> = props => {
  const { sp, tenantId, userUpn } = props;
  const [step, setStep] = React.useState(props.connection ? 4 : 1);
  const [done, setDone] = React.useState<Record<number, IStepState>>({ 1: { done: true } });
  const [catalog, setCatalog] = React.useState<string>();
  const [error, setError] = React.useState<unknown>();

  // Schritt 2
  const [rg, setRg] = React.useState('rg-ups-sync-prod');
  const [region, setRegion] = React.useState('switzerlandnorth');
  const [prefix, setPrefix] = React.useState('upssync');
  const [adminGroup, setAdminGroup] = React.useState('');
  const [alertMail, setAlertMail] = React.useState('');
  // Schritt 3
  const [code, setCode] = React.useState('');
  const [tenantWide, setTenantWide] = React.useState(true);
  const [connection, setConnection] = React.useState<IServiceConnection | undefined>(props.connection);
  const [busy, setBusy] = React.useState(false);
  // Schritt 4–6
  const [health, setHealth] = React.useState<IHealth>();
  const [approval, setApproval] = React.useState<'unknown' | 'ok' | 'pending' | 'norole'>('unknown');
  const [perms, setPerms] = React.useState<IPermissionCheck[]>();
  // Schritt 7
  const [template, setTemplate] = React.useState<ProfileTemplate>('org');

  const tenantName = new URL(sp.tenantUrl).hostname.split('.')[0];
  const api = React.useMemo(() => connection ? new SyncApi(props.aadFactory, connection) : undefined, [connection]);
  const mark = (n: number, ok: boolean = true): void => setDone(d => ({ ...d, [n]: { done: ok } }));

  React.useEffect(() => { sp.appCatalogUrl().then(setCatalog).catch(() => setCatalog(undefined)); }, []);

  const command =
    `./scripts/Deploy-UpsSync.ps1 -TenantName ${tenantName} \`\n  -ResourceGroup ${rg} -Location ${region} -Prefix ${prefix}` +
    (adminGroup ? ` \`\n  -AdminGroupObjectId ${adminGroup}` : '') + (alertMail ? ` \`\n  -AlertEmail ${alertMail}` : '');

  const connect = async (): Promise<void> => {
    setBusy(true);
    setError(undefined);
    try {
      const c = decodeSetupCode(code);
      if (tenantWide) await sp.saveConnection(c);
      setConnection(c);
      props.onConnected(c, tenantWide);
      mark(2); mark(3);
      props.onToast(tenantWide ? 'Verbindung als Mandanteneigenschaft gespeichert.' : 'Verbindung in diesem WebPart gespeichert.');
    } catch (e) { setError(e); } finally { setBusy(false); }
  };

  const checkApproval = async (): Promise<void> => {
    if (!api) return;
    setBusy(true);
    setError(undefined);
    try {
      const h = await api.health();
      setHealth(h);
      setApproval(h.isAdmin ? 'ok' : 'norole');
      mark(4);
      if (h.isAdmin) mark(6);
    } catch (e) {
      const status = (e as ApiError).status;
      setApproval('pending');
      if (status !== 0 && status !== 401) setError(e);
    } finally { setBusy(false); }
  };

  const checkPerms = async (): Promise<void> => {
    if (!api) return;
    setBusy(true);
    setPerms(undefined);
    setError(undefined);
    try {
      const p = await api.permissions();
      setPerms(p);
      mark(5, p.every(x => x.ok));
    } catch (e) { setError(e); } finally { setBusy(false); }
  };

  const finish = async (): Promise<void> => {
    if (!api) { props.onClose(); return; }
    setBusy(true);
    try {
      if (template !== 'empty') {
        const p = await api.saveProfile(newProfile(template));
        props.onToast(`Profil «${p.name}» angelegt (nur Testlauf). Prüfe das Protokoll, dann «Nur Testlauf» ausschalten.`);
      }
      props.onClose();
    } catch (e) { setError(e); } finally { setBusy(false); }
  };

  React.useEffect(() => {
    setError(undefined);
    if (step === 4 && approval === 'unknown') checkApproval().catch(() => undefined);
    if (step === 5 && !perms) checkPerms().catch(() => undefined);
  }, [step]);

  const portalUrl = props.templateUrl ? `https://portal.azure.com/#create/Microsoft.Template/uri/${encodeURIComponent(props.templateUrl)}` : undefined;
  const enterpriseAppUrl = connection?.apiServicePrincipalId && connection.apiAppId
    ? `https://entra.microsoft.com/#view/Microsoft_AAD_IAM/ManagedAppMenuBlade/~/Users/objectId/${connection.apiServicePrincipalId}/appId/${connection.apiAppId}`
    : 'https://entra.microsoft.com/#view/Microsoft_AAD_IAM/StartboardApplicationsMenuBlade/~/AppAppsPreview';
  const doneCount = Object.keys(done).filter(k => done[Number(k)].done).length;

  return (
    <div className={styles.wizard}>
      <nav aria-label="Einrichtungsschritte" className={`${styles.card} ${styles.wizardNav}`}>
        <div className={styles.subtle} style={{ padding: '6px 10px', fontWeight: 600 }}>EINRICHTUNG · {doneCount} von 7 erledigt</div>
        {STEPS.map(([label, sub], i) => {
          const n = i + 1;
          const isDone = done[n]?.done && n !== step;
          return (
            <button key={n} type="button" className={`${styles.wizardStep} ${n === step ? styles.wizardStepActive : ''}`}
              aria-current={n === step ? 'step' : undefined} onClick={() => setStep(n)}>
              <span className={`${styles.stepDot} ${n === step ? styles.stepDotActive : isDone ? styles.stepDotDone : ''}`}>{isDone ? '✓' : n}</span>
              <span><span style={{ display: 'block', fontWeight: 600 }}>{label}</span><span className={styles.subtle}>{sub}</span></span>
            </button>
          );
        })}
      </nav>

      <div className={`${styles.card} ${styles.wizardBody}`}>
        <ErrorBar error={error} onDismiss={() => setError(undefined)} />

        {step === 1 && <>
          <h2>Willkommen</h2>
          <p>Dieser Assistent richtet den Sync-Dienst in deinem Tenant ein: Azure-Ressourcen mit Managed Identity, App-Registrierung,
            Berechtigungen, API-Freigabe für SPFx und Teams. Dauer etwa 15 Minuten.</p>
          <div className={styles.card} style={{ padding: '12px 14px', display: 'grid', gridTemplateColumns: '180px 1fr', gap: '6px 14px' }}>
            <span className={styles.subtle}>Tenant-ID</span><span className={styles.mono}>{tenantId}</span>
            <span className={styles.subtle}>SharePoint</span><span className={styles.mono}>{sp.tenantUrl}</span>
            <span className={styles.subtle}>Admin Center</span><span className={styles.mono}>{sp.adminUrl}</span>
            <span className={styles.subtle}>App-Katalog</span><span className={styles.mono}>{catalog ?? 'nicht gefunden'}</span>
            <span className={styles.subtle}>Angemeldet</span><span>{userUpn}</span>
          </div>
          <h3 style={{ margin: 0, fontSize: 15 }}>Voraussetzungen</h3>
          <div>
            <div className={styles.checkRow}><div><strong>Tenant-App-Katalog</strong><div className={styles.subtle}>Lösung ist installiert, sonst wäre dieses WebPart nicht sichtbar</div></div>
              <Chip kind={catalog ? 'ok' : 'warn'}>{catalog ? 'Erfüllt' : 'Prüfen'}</Chip></div>
            <div className={styles.checkRow}><div><strong>Azure-Abo mit Owner-Rechten</strong><div className={styles.subtle}>Für Ressourcengruppe, Function App und Rollenzuweisungen</div></div>
              <Chip kind="info">Bei Bereitstellung</Chip></div>
            <div className={styles.checkRow}><div><strong>Entra-Rolle Privileged Role Administrator</strong><div className={styles.subtle}>Nötig, um der Managed Identity Graph- und SharePoint-Rechte zu geben</div></div>
              <Chip kind="info">Bei Bereitstellung</Chip></div>
            <div className={styles.checkRow}><div><strong>SharePoint-Administrator</strong><div className={styles.subtle}>Für API-Freigabe und Mandanteneigenschaft</div></div>
              <Chip kind="info">Schritt 3–4</Chip></div>
          </div>
        </>}

        {step === 2 && <>
          <h2>Azure-Ressourcen bereitstellen</h2>
          <p>Das Script legt Function App (.NET 10, Flex Consumption) mit Managed Identity, Storage ohne Zugriffsschlüssel,
            Application Insights, die App-Registrierung «Entra UPS Sync API» mit Rolle UpsSync.Admin und alle Berechtigungen der
            Managed Identity in einem Durchgang an. Benötigt Azure CLI und PowerShell 7 (Linux, macOS oder Windows).</p>
          <Stack horizontal wrap tokens={{ childrenGap: 12 }}>
            <TextField label="Ressourcengruppe" value={rg} onChange={(_, v) => setRg(v ?? '')} styles={{ root: { minWidth: 220 } }} />
            <Dropdown label="Region" selectedKey={region} styles={{ root: { minWidth: 200 } }} onChange={(_, o) => setRegion(String(o!.key))}
              options={[{ key: 'switzerlandnorth', text: 'Switzerland North' }, { key: 'westeurope', text: 'West Europe' }, { key: 'germanywestcentral', text: 'Germany West Central' }]} />
            <TextField label="Namenspräfix" value={prefix} onChange={(_, v) => setPrefix((v ?? '').toLowerCase().replace(/[^a-z0-9]/g, '').slice(0, 10))} styles={{ root: { width: 140 } }} />
            <TextField label="Admin-Gruppe (Objekt-ID, optional)" value={adminGroup} onChange={(_, v) => setAdminGroup((v ?? '').trim())} styles={{ root: { minWidth: 300 } }} />
            <TextField label="Warn-E-Mail (optional)" value={alertMail} onChange={(_, v) => setAlertMail((v ?? '').trim())} styles={{ root: { minWidth: 220 } }} />
          </Stack>
          <pre className={styles.code}>{command}</pre>
          <Stack horizontal wrap tokens={{ childrenGap: 8 }}>
            <DefaultButton text="Befehl kopieren" iconProps={{ iconName: 'Copy' }}
              onClick={() => { navigator.clipboard.writeText(command.replace(/`\n\s*/g, '')).catch(() => undefined); props.onToast('Befehl kopiert.'); }} />
            {portalUrl && <DefaultButton text="Im Azure-Portal bereitstellen" iconProps={{ iconName: 'OpenInNewWindow' }} href={portalUrl} target="_blank" />}
            <PrimaryButton text="Bereitstellung abgeschlossen" onClick={() => { mark(2); setStep(3); }} />
          </Stack>
          <MessageBar messageBarType={MessageBarType.info}>Am Ende gibt das Script einen <strong>Verbindungscode</strong> aus. Den brauchst du im nächsten Schritt.</MessageBar>
        </>}

        {step === 3 && <>
          <h2>Dienst verbinden</h2>
          <p>Füge den Verbindungscode aus der Bereitstellung ein (Ausgabe «setupCode»). Er enthält Dienst-URL und App-ID-URI – keine Geheimnisse.</p>
          <TextField label="Verbindungscode" multiline rows={3} className={styles.mono} value={code} onChange={(_, v) => setCode(v ?? '')} />
          <Checkbox label="Als Mandanteneigenschaft speichern (gilt für alle Instanzen, auch in Teams – benötigt Admin-Rechte auf dem App-Katalog)"
            checked={tenantWide} onChange={(_, c) => setTenantWide(!!c)} />
          <Stack horizontal tokens={{ childrenGap: 10 }} verticalAlign="center">
            <PrimaryButton text="Verbinden" disabled={!code.trim() || busy} onClick={connect} />
            {busy && <Spinner size={SpinnerSize.small} />}
            {connection && <Chip kind="ok">Verbunden mit {new URL(connection.apiUrl).hostname}</Chip>}
          </Stack>
        </>}

        {step === 4 && <>
          <h2>API-Zugriff genehmigen</h2>
          <p>Das WebPart ruft den Dienst mit deinem Token auf. Dafür muss die Anfrage einmalig im SharePoint Admin Center unter
            «Erweitert › API-Zugriff» genehmigt werden.</p>
          {!connection && <MessageBar messageBarType={MessageBarType.warning}>Zuerst in Schritt 3 verbinden.</MessageBar>}
          <div className={styles.card} style={{ padding: '12px 14px' }}>
            <div className={styles.checkRow} style={{ borderBottom: 'none' }}>
              <div><strong>{connection?.apiAppDisplayName ?? 'Entra UPS Sync API'} · user_impersonation</strong>
                <div className={styles.subtle}>Angefordert von entra-ups-sync-admin-client-side-solution</div></div>
              {busy ? <Spinner size={SpinnerSize.small} />
                : <Chip kind={approval === 'ok' ? 'ok' : approval === 'norole' ? 'warn' : approval === 'pending' ? 'warn' : 'muted'}>
                  {approval === 'ok' ? 'Genehmigt' : approval === 'norole' ? 'Genehmigt – Rolle fehlt' : approval === 'pending' ? 'Ausstehend' : 'Nicht geprüft'}
                </Chip>}
            </div>
          </div>
          {approval === 'norole' && <MessageBar messageBarType={MessageBarType.warning}>Der Zugriff funktioniert, aber dir fehlt die Rolle «{health?.adminRole}». Siehe Schritt 6.</MessageBar>}
          <Stack horizontal wrap tokens={{ childrenGap: 8 }}>
            <DefaultButton text="Admin Center öffnen" iconProps={{ iconName: 'OpenInNewWindow' }} href={sp.apiAccessUrl} target="_blank" />
            <PrimaryButton text="Status prüfen" disabled={!connection || busy} onClick={checkApproval} />
          </Stack>
          <p className={styles.subtle}>Nach der Genehmigung kann es einige Minuten dauern, bis das Token ausgestellt wird. Bei Fehler «AADSTS…» bitte Seite neu laden.</p>
        </>}

        {step === 5 && <>
          <h2>Berechtigungen prüfen</h2>
          <p>Der Dienst prüft seine eigenen Rechte: Rollen im Token der Managed Identity und je ein echter Lesezugriff auf Graph und das User Profile.</p>
          <div>
            {!perms && busy && <Spinner label="Prüfe …" />}
            {perms?.map(c => (
              <div key={c.name} className={styles.checkRow}>
                <div><div style={{ fontWeight: 600 }}>{c.name}</div><div className={styles.subtle}>{c.detail ?? c.purpose}</div></div>
                <Chip kind={c.ok ? 'ok' : 'err'}>{c.ok ? 'OK' : 'Fehlt'}</Chip>
              </div>
            ))}
          </div>
          {perms && perms.some(p => !p.ok) &&
            <MessageBar messageBarType={MessageBarType.warning} isMultiline>
              Fehlende Rechte ergänzt ein erneuter Aufruf des Bereitstellungs-Scripts (idempotent). Neu erteilte Rechte erscheinen erst
              mit einem neuen Token der Managed Identity – Function App neu starten oder bis zu 24 Stunden warten.
            </MessageBar>}
          <div><PrimaryButton text="Prüfung starten" disabled={!connection || busy} onClick={checkPerms} /></div>
        </>}

        {step === 6 && <>
          <h2>Administratoren &amp; Teams</h2>
          <p>Nur Benutzer mit der App-Rolle <span className={styles.mono}>UpsSync.Admin</span> können Profile ändern und Läufe starten.
            Weise die Rolle einer Gruppe zu (oder beim Script mit <span className={styles.mono}>-AdminGroupObjectId</span>).</p>
          <div className={styles.checkRow}>
            <div><strong>Deine Rolle</strong><div className={styles.subtle}>{health?.caller ?? userUpn}</div></div>
            <Chip kind={health?.isAdmin ? 'ok' : 'warn'}>{health ? (health.isAdmin ? 'UpsSync.Admin' : 'Rolle fehlt') : 'Nicht geprüft'}</Chip>
          </div>
          <Stack horizontal wrap tokens={{ childrenGap: 8 }}>
            <DefaultButton text="Rolle in Entra zuweisen" iconProps={{ iconName: 'OpenInNewWindow' }} href={enterpriseAppUrl} target="_blank" />
            <PrimaryButton text="Erneut prüfen" disabled={!connection || busy} onClick={checkApproval} />
          </Stack>
          <div className={styles.card} style={{ padding: '12px 14px', lineHeight: 1.6 }}>
            <strong>In Teams verfügbar machen</strong>
            <div>1. App-Katalog öffnen und die Lösung «entra-ups-sync-admin» auswählen</div>
            <div>2. Im Menüband «Mit Teams synchronisieren» klicken</div>
            <div>3. In Teams unter «Apps › Für Ihre Organisation erstellt» die App «Entra UPS Sync» hinzufügen und anheften</div>
            {catalog && <Link href={`${catalog}/AppCatalog`} target="_blank">App-Katalog öffnen</Link>}
          </div>
        </>}

        {step === 7 && <>
          <h2>Fertig – erstes Profil</h2>
          <p>Wähle eine Vorlage. Das Profil startet im Modus «Nur Testlauf», damit du die Änderungen zuerst im Protokoll prüfen kannst.
            Die UPS-Eigenschaften der Vorlage passt du im Profil an deine Namen an.</p>
          <div style={{ display: 'grid', gridTemplateColumns: 'repeat(auto-fit, minmax(220px, 1fr))', gap: 12 }}>
            {([
              ['org', 'Organisationsdaten', 'Entra → UPS: Kostenstelle, Personalnummer, Mitarbeitertyp'],
              ['twoWay', 'Beidseitig', 'Kostenstelle in beide Richtungen mit Konfliktregel'],
              ['empty', 'Kein Profil', 'Profile später selbst anlegen']
            ] as [ProfileTemplate, string, string][]).map(([key, title, text]) => (
              <button key={key} type="button" className={`${styles.templateCard} ${template === key ? styles.templateCardActive : ''}`}
                aria-pressed={template === key} onClick={() => setTemplate(key)}>
                <span style={{ fontSize: 15, fontWeight: 600 }}>{title}</span>
                <span className={styles.subtle}>{text}</span>
              </button>
            ))}
          </div>
        </>}

        <Stack horizontal horizontalAlign="space-between" wrap tokens={{ childrenGap: 8 }} style={{ borderTop: '1px solid #e0e0e0', paddingTop: 14 }}>
          <DefaultButton text="Zurück" disabled={step === 1} onClick={() => setStep(step - 1)} />
          <Stack horizontal tokens={{ childrenGap: 8 }}>
            <DefaultButton text="Später fortsetzen" onClick={props.onClose} />
            {step < 7
              ? <PrimaryButton text="Weiter" onClick={() => { if (step === 1) mark(1); setStep(step + 1); }} />
              : <PrimaryButton text="Fertigstellen" disabled={busy} onClick={finish} />}
          </Stack>
        </Stack>
      </div>
    </div>
  );
};
