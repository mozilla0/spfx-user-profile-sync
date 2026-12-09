import * as React from 'react';
import { CommandBar, DefaultButton, Spinner } from '@fluentui/react';
import { ILogEntry, IRunRecord, LogKind } from '../models';
import { SyncApi } from '../services/SyncApi';
import { Chip, ChipKind, duration, ErrorBar, formatDateTime, formatNumber, logKindLabels, statusKind, statusLabels, triggerLabels } from './common';
import styles from './UpsSyncAdmin.module.scss';

const kindChip: Record<LogKind, ChipKind> = { Change: 'ok', Conflict: 'warn', Error: 'err', Info: 'muted' };

export const RunsView: React.FC<{ api: SyncApi; runs?: IRunRecord[]; error?: unknown; onReload: () => void }> = ({ api, runs, error, onReload }) => {
  const [selected, setSelected] = React.useState<string>();
  const [filter, setFilter] = React.useState<LogKind | undefined>();
  const [logs, setLogs] = React.useState<ILogEntry[]>();
  const [logError, setLogError] = React.useState<unknown>();

  React.useEffect(() => {
    if (!selected && runs && runs.length > 0) setSelected(runs[0].runId);
  }, [runs]);

  React.useEffect(() => {
    if (!selected) return;
    let cancelled = false;
    setLogs(undefined);
    api.runLog(selected, filter).then(l => { if (!cancelled) setLogs(l); }).catch(e => { if (!cancelled) setLogError(e); });
    return () => { cancelled = true; };
  }, [selected, filter]);

  const sel = runs?.find(r => r.runId === selected);

  return (
    <div>
      <ErrorBar error={error || logError} onDismiss={() => setLogError(undefined)} />
      <div className={styles.card} style={{ marginBottom: 16 }}>
        <div className={styles.cardHeader}>
          <h2>Läufe</h2>
          <CommandBar styles={{ root: { padding: 0, height: 36 } }} items={[{ key: 'r', text: 'Aktualisieren', iconProps: { iconName: 'Refresh' }, onClick: onReload }]} />
        </div>
        {!runs && !error && <Spinner style={{ padding: 20 }} />}
        {runs &&
          <div className={styles.tableWrap} style={{ maxHeight: 420, overflowY: 'auto' }}>
            <table className={styles.table} style={{ minWidth: 900 }}>
              <thead><tr>
                <th style={{ width: '14%' }}>Start</th><th style={{ width: '22%' }}>Profil</th><th style={{ width: '14%' }}>Auslöser</th>
                <th style={{ width: '8%' }}>Dauer</th><th style={{ width: '9%' }}>Geprüft</th><th style={{ width: '9%' }}>Geändert</th>
                <th style={{ width: '11%' }}>Konfl. / Fehler</th><th style={{ width: '13%' }}>Status</th>
              </tr></thead>
              <tbody>
                {runs.map(r => (
                  <tr key={r.runId} className={r.runId === selected ? styles.rowSelected : undefined}>
                    <td>
                      <DefaultButton text={formatDateTime(r.startedUtc ?? r.queuedUtc)} onClick={() => { setSelected(r.runId); setFilter(undefined); }}
                        styles={{ root: { border: 'none', padding: 0, minWidth: 0, height: 'auto', background: 'transparent' }, label: { margin: 0, color: '#0f6cbd' } }} />
                    </td>
                    <td>{r.profileName}{r.startedBy && r.trigger !== 'Schedule' && <div className={styles.subtle}>{r.startedBy}</div>}</td>
                    <td>{triggerLabels[r.trigger]}</td>
                    <td>{duration(r.startedUtc, r.endedUtc)}</td>
                    <td>{formatNumber(r.checked)}</td>
                    <td>{r.dryRun ? `(${formatNumber(r.changed)})` : formatNumber(r.changed)}</td>
                    <td>{r.conflicts} / {r.errors}</td>
                    <td><Chip kind={statusKind(r.status)} title={r.message}>{statusLabels[r.status]}</Chip></td>
                  </tr>
                ))}
                {runs.length === 0 && <tr><td colSpan={8} className={styles.subtle}>Noch keine Läufe.</td></tr>}
              </tbody>
            </table>
          </div>}
      </div>

      {sel &&
        <div className={styles.card}>
          <div className={styles.cardHeader}>
            <h2>Protokoll · {sel.profileName}, {formatDateTime(sel.startedUtc ?? sel.queuedUtc)}</h2>
            <div style={{ display: 'flex', gap: 6, flexWrap: 'wrap' }}>
              {([undefined, 'Change', 'Conflict', 'Error', 'Info'] as (LogKind | undefined)[]).map(k =>
                <DefaultButton key={k ?? 'all'} text={k ? logKindLabels[k] : 'Alle'} checked={filter === k} primary={filter === k}
                  onClick={() => setFilter(k)} styles={{ root: { borderRadius: 999, minWidth: 0 } }} />)}
            </div>
          </div>
          {sel.message && <div className={styles.cardBody}>{sel.message}</div>}
          {!logs && <Spinner style={{ padding: 20 }} />}
          {logs &&
            <div className={styles.tableWrap} style={{ maxHeight: 520, overflowY: 'auto' }}>
              <table className={styles.table} style={{ minWidth: 900 }}>
                <thead><tr>
                  <th style={{ width: '8%' }}>Zeit</th><th style={{ width: '20%' }}>Benutzer</th><th style={{ width: '20%' }}>Attribut</th>
                  <th style={{ width: '24%' }}>Wert alt → neu</th><th style={{ width: '10%' }}>Richtung</th><th style={{ width: '18%' }}>Ergebnis</th>
                </tr></thead>
                <tbody>
                  {logs.map((l, i) => (
                    <tr key={i}>
                      <td className={styles.mono}>{new Date(l.timeUtc).toLocaleTimeString('de-CH')}</td>
                      <td>{l.displayName ?? '—'}<div className={styles.subtle}>{l.upn}</div></td>
                      <td className={styles.mono}>{l.attribute ?? '—'}</td>
                      <td>{l.oldValue !== undefined || l.newValue !== undefined ? `${l.oldValue ?? '—'} → ${l.newValue ?? '—'}` : ''}</td>
                      <td>{l.direction ?? ''}</td>
                      <td><Chip kind={kindChip[l.kind]}>{l.result}</Chip></td>
                    </tr>
                  ))}
                  {logs.length === 0 && <tr><td colSpan={6} className={styles.subtle}>Keine Einträge.</td></tr>}
                </tbody>
              </table>
            </div>}
        </div>}
    </div>
  );
};
