import * as React from 'react';
import { MessageBar, MessageBarType } from '@fluentui/react';
import { ConflictPolicy, IAttributeMapping, ISyncProfile, LogKind, RunStatus, RunTrigger, SyncDirection, TransformKind } from '../models';
import { defaultScheduleUi, scheduleInfo, WORK_DAYS } from '../services/schedule';
import { ApiError } from '../services/SyncApi';
import styles from './UpsSyncAdmin.module.scss';

export const directionLabels: Record<SyncDirection, string> = {
  ToUps: 'Entra → UPS', ToEntra: 'UPS → Entra', Both: 'Beidseitig'
};
export const conflictLabels: Record<ConflictPolicy, string> = {
  EntraWins: 'Entra gewinnt', UpsWins: 'UPS gewinnt', Skip: 'Überspringen'
};
export const transformLabels: Record<TransformKind, string> = {
  None: 'Keine', Trim: 'Trim', Upper: 'Grossbuchstaben', Lower: 'Kleinbuchstaben',
  Map: 'Wertzuordnung', Template: 'Vorlage', MultiValue: 'Mehrwertig'
};
export const statusLabels: Record<RunStatus, string> = {
  Queued: 'Eingereiht', Running: 'Läuft …', Succeeded: 'OK', Warning: 'Warnung', Failed: 'Fehler'
};
export const triggerLabels: Record<RunTrigger, string> = {
  Schedule: 'Zeitplan', Manual: 'Manuell', Full: 'Manuell (vollständig)', DryRun: 'Testlauf'
};
export const logKindLabels: Record<LogKind, string> = { Change: 'Änderung', Conflict: 'Konflikt', Error: 'Fehler', Info: 'Info' };

export type ChipKind = 'ok' | 'warn' | 'err' | 'info' | 'muted' | 'run';

export const statusKind = (s?: RunStatus): ChipKind =>
  s === 'Succeeded' ? 'ok' : s === 'Warning' ? 'warn' : s === 'Failed' ? 'err' : s === 'Running' || s === 'Queued' ? 'run' : 'muted';

export const Chip: React.FC<{ kind: ChipKind; children: React.ReactNode; title?: string }> = ({ kind, children, title }) =>
  <span className={`${styles.chip} ${styles[`chip_${kind}`]}`} title={title}>{children}</span>;

export function formatDateTime(iso?: string): string {
  if (!iso) return '—';
  const d = new Date(iso);
  const now = new Date();
  const time = d.toLocaleTimeString('de-CH', { hour: '2-digit', minute: '2-digit' });
  if (d.toDateString() === now.toDateString()) return `Heute ${time}`;
  const y = new Date(now.getTime() - 86400000);
  if (d.toDateString() === y.toDateString()) return `Gestern ${time}`;
  return `${d.toLocaleDateString('de-CH', { weekday: 'short', day: '2-digit', month: '2-digit' })} ${time}`;
}

export function duration(start?: string, end?: string): string {
  if (!start || !end) return '—';
  const s = Math.max(0, Math.round((new Date(end).getTime() - new Date(start).getTime()) / 1000));
  return `${Math.floor(s / 60)}:${s % 60 < 10 ? '0' : ''}${s % 60}`;
}

export const formatNumber = (n: number): string => n.toLocaleString('de-CH');

export const ErrorBar: React.FC<{ error: unknown; onDismiss?: () => void }> = ({ error, onDismiss }) => {
  if (!error) return null;
  const e = error as ApiError;
  return (
    <MessageBar messageBarType={MessageBarType.error} onDismiss={onDismiss} isMultiline>
      {e.message || String(error)}
      {e.details && e.details.length > 0 && <ul style={{ margin: '4px 0 0', paddingLeft: 18 }}>{e.details.map(d => <li key={d}>{d}</li>)}</ul>}
    </MessageBar>
  );
};

export const newId = (len: number = 8): string => {
  let id = '';
  while (id.length < len) id += Math.random().toString(36).slice(2);
  return id.slice(0, len);
};

export function newMapping(partial?: Partial<IAttributeMapping>): IAttributeMapping {
  return { id: newId(), entraAttribute: 'department', upsProperty: '', direction: 'ToUps', conflict: 'EntraWins', transform: 'None', writeEmpty: false, ...partial };
}

export type ProfileTemplate = 'org' | 'twoWay' | 'empty';

export function newProfile(template: ProfileTemplate = 'empty'): ISyncProfile {
  const ui = defaultScheduleUi();
  const p: ISyncProfile = {
    id: newId(12), name: 'Neues Profil', enabled: true, useDelta: true, dryRunOnly: false,
    schedule: { cron: '', timeZone: 'Europe/Zurich', ui },
    scope: { userFilter: "accountEnabled eq true and userType eq 'Member'" },
    mappings: []
  };
  if (template === 'org') {
    p.name = 'Organisationsdaten';
    p.dryRunOnly = true;
    ui.freq = 'minutes'; ui.every = 30; ui.window = true; ui.days = [...WORK_DAYS];
    p.mappings = [
      newMapping({ entraAttribute: 'employeeOrgData.costCenter', upsProperty: 'CostCenter', transform: 'Trim' }),
      newMapping({ entraAttribute: 'employeeId', upsProperty: 'EmployeeNumber' }),
      newMapping({ entraAttribute: 'employeeType', upsProperty: 'EmployeeType' })
    ];
  } else if (template === 'twoWay') {
    p.name = 'Kostenstelle & Kompetenzen (beidseitig)';
    p.dryRunOnly = true;
    p.useDelta = false;
    ui.freq = 'hourly';
    p.mappings = [
      newMapping({ entraAttribute: 'employeeOrgData.costCenter', upsProperty: 'Kostenstelle', direction: 'Both', conflict: 'EntraWins', transform: 'Trim' })
    ];
  }
  const info = scheduleInfo(ui);
  p.schedule.cron = info.cron;
  p.schedule.description = info.description;
  return p;
}
