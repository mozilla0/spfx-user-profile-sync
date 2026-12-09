import * as React from 'react';
import { CommandBar, DefaultButton, Dialog, DialogFooter, DialogType, IconButton, Link, PrimaryButton, Spinner } from '@fluentui/react';
import { IProfileListItem, IRunRecord, ISyncProfile } from '../models';
import { SyncApi } from '../services/SyncApi';
import { Chip, directionLabels, ErrorBar, formatDateTime, formatNumber, newProfile, statusKind, statusLabels } from './common';
import styles from './UpsSyncAdmin.module.scss';

function profileDirection(p: ISyncProfile): string {
  const dirs = Array.from(new Set(p.mappings.map(m => m.direction)));
  if (dirs.length === 0) return '—';
  return dirs.length === 1 ? directionLabels[dirs[0]] : 'Gemischt';
}

export const ProfilesView: React.FC<{
  api: SyncApi;
  items?: IProfileListItem[];
  runs?: IRunRecord[];
  error?: unknown;
  onReload: () => void;
  onEdit: (p: ISyncProfile, isNew: boolean) => void;
  onToast: (msg: string) => void;
}> = ({ api, items, runs, error, onReload, onEdit, onToast }) => {
  const [actionError, setActionError] = React.useState<unknown>();
  const [toDelete, setToDelete] = React.useState<ISyncProfile>();

  const run = async (p: ISyncProfile, full: boolean, dryRun: boolean): Promise<void> => {
    try {
      await api.runProfile(p.id, full, dryRun);
      onToast(`${dryRun ? 'Testlauf' : full ? 'Vollständiger Lauf' : 'Lauf'} für «${p.name}» eingereiht.`);
      onReload();
    } catch (e) { setActionError(e); }
  };

  const remove = async (): Promise<void> => {
    if (!toDelete) return;
    try {
      await api.deleteProfile(toDelete.id);
      onToast(`Profil «${toDelete.name}» gelöscht.`);
      onReload();
    } catch (e) { setActionError(e); }
    setToDelete(undefined);
  };

  const since = Date.now() - 86400000;
  const recent = (runs ?? []).filter(r => new Date(r.queuedUtc).getTime() > since);
  const changed24 = recent.reduce((s, r) => s + r.changed, 0);
  const issues24 = `${recent.reduce((s, r) => s + r.conflicts, 0)} / ${recent.reduce((s, r) => s + r.errors, 0)}`;

  return (
    <div>
      <ErrorBar error={error || actionError} onDismiss={() => setActionError(undefined)} />
      <div className={styles.kpis}>
        <div className={`${styles.card} ${styles.kpi}`}><div className={styles.subtle}>Aktive Profile</div>
          <div className={styles.kpiValue}>{items ? items.filter(i => i.profile.enabled).length : '…'}</div></div>
        <div className={`${styles.card} ${styles.kpi}`}><div className={styles.subtle}>Läufe (24 h)</div>
          <div className={styles.kpiValue}>{runs ? recent.length : '…'}</div></div>
        <div className={`${styles.card} ${styles.kpi}`}><div className={styles.subtle}>Geänderte Benutzer (24 h)</div>
          <div className={styles.kpiValue}>{runs ? formatNumber(changed24) : '…'}</div></div>
        <div className={`${styles.card} ${styles.kpi}`}><div className={styles.subtle}>Konflikte / Fehler (24 h)</div>
          <div className={styles.kpiValue}>{runs ? issues24 : '…'}</div></div>
      </div>

      <div className={styles.card}>
        <div className={styles.cardHeader}>
          <h2>Sync-Profile</h2>
          <CommandBar styles={{ root: { padding: 0, height: 36 } }} items={[
            { key: 'new', text: 'Neues Profil', iconProps: { iconName: 'Add' }, onClick: () => onEdit(newProfile('empty'), true) },
            { key: 'reload', text: 'Aktualisieren', iconProps: { iconName: 'Refresh' }, onClick: onReload }
          ]} />
        </div>
        {!items && !error && <Spinner label="Lade Profile …" style={{ padding: 24 }} />}
        {items &&
          <div className={styles.tableWrap}>
            <table className={styles.table} style={{ minWidth: 980 }}>
              <thead><tr>
                <th style={{ width: '24%' }}>Name</th><th style={{ width: '11%' }}>Richtung</th><th style={{ width: '18%' }}>Zeitplan</th>
                <th style={{ width: '6%' }}>Zuordn.</th><th style={{ width: '16%' }}>Letzter Lauf</th><th style={{ width: '9%' }}>Nächster</th>
                <th style={{ width: '8%' }}>Status</th><th style={{ width: '8%' }}>Aktionen</th>
              </tr></thead>
              <tbody>
                {items.map(({ profile: p, running }) => (
                  <tr key={p.id}>
                    <td>
                      <Link onClick={() => onEdit(p, false)} style={{ fontWeight: 600 }}>{p.name}</Link>
                      <div className={styles.subtle}>
                        {!p.enabled && 'Deaktiviert · '}{p.dryRunOnly && 'Nur Testlauf · '}
                        {p.scope.groupId ? 'Gruppenbereich' : 'Filterbereich'}
                      </div>
                    </td>
                    <td><Chip kind="info">{profileDirection(p)}</Chip></td>
                    <td>{p.schedule.description ?? 'Eigener Zeitplan'}<div className={`${styles.subtle} ${styles.mono}`}>{p.schedule.cron}</div></td>
                    <td>{p.mappings.length}</td>
                    <td>{formatDateTime(p.lastRunUtc)}<div className={styles.subtle}>{p.lastRunSummary}</div></td>
                    <td>{p.enabled ? formatDateTime(p.nextRunUtc) : '—'}</td>
                    <td>{running
                      ? <Chip kind="run">Läuft …</Chip>
                      : p.lastRunStatus ? <Chip kind={statusKind(p.lastRunStatus)}>{statusLabels[p.lastRunStatus]}</Chip> : <Chip kind="muted">Neu</Chip>}</td>
                    <td style={{ whiteSpace: 'nowrap' }}>
                      <IconButton iconProps={{ iconName: 'Play' }} title="Jetzt ausführen" ariaLabel="Jetzt ausführen" disabled={running}
                        menuProps={{
                          items: [
                            { key: 'run', text: 'Jetzt ausführen', iconProps: { iconName: 'Play' }, onClick: () => { run(p, false, false).catch(() => undefined); } },
                            { key: 'full', text: 'Vollständig abgleichen', iconProps: { iconName: 'Sync' }, onClick: () => { run(p, true, false).catch(() => undefined); } },
                            { key: 'dry', text: 'Testlauf (nichts schreiben)', iconProps: { iconName: 'TestBeaker' }, onClick: () => { run(p, true, true).catch(() => undefined); } }
                          ]
                        }} />
                      <IconButton iconProps={{ iconName: 'Edit' }} title="Bearbeiten" ariaLabel="Bearbeiten" onClick={() => onEdit(p, false)} />
                      <IconButton iconProps={{ iconName: 'Delete' }} title="Löschen" ariaLabel="Löschen" onClick={() => setToDelete(p)} />
                    </td>
                  </tr>
                ))}
                {items.length === 0 &&
                  <tr><td colSpan={8} className={styles.subtle}>Noch keine Profile. Lege mit «Neues Profil» das erste an.</td></tr>}
              </tbody>
            </table>
          </div>}
      </div>
      <p className={styles.subtle}>Der Dienst prüft alle 5 Minuten, welche Profile gemäss Zeitplan (Zeitzone Europe/Zurich) fällig sind.</p>

      <Dialog hidden={!toDelete} onDismiss={() => setToDelete(undefined)}
        dialogContentProps={{ type: DialogType.normal, title: 'Profil löschen?', subText: `«${toDelete?.name}» und der gespeicherte Abgleichstand werden entfernt. Werte in Entra ID und im User Profile bleiben unverändert.` }}>
        <DialogFooter>
          <PrimaryButton text="Löschen" onClick={remove} />
          <DefaultButton text="Abbrechen" onClick={() => setToDelete(undefined)} />
        </DialogFooter>
      </Dialog>
    </div>
  );
};
