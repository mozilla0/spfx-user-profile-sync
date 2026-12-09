import * as React from 'react';
import { Checkbox, DefaultButton, Dropdown, IconButton, Stack, TextField } from '@fluentui/react';
import { IScheduleUi, ISyncSchedule, ScheduleFrequency } from '../models';
import { ALL_DAYS, defaultScheduleUi, formatNext, isPlausibleCron, scheduleInfo, WORK_DAYS } from '../services/schedule';
import styles from './UpsSyncAdmin.module.scss';

const DAYS: [number, string][] = [[1, 'Mo'], [2, 'Di'], [3, 'Mi'], [4, 'Do'], [5, 'Fr'], [6, 'Sa'], [0, 'So']];

const TimeInput: React.FC<{ label?: string; value: string; onChange: (v: string) => void; disabled?: boolean; ariaLabel?: string }> =
  ({ label, value, onChange, disabled, ariaLabel }) => (
    <TextField label={label} type="time" value={value} disabled={disabled} ariaLabel={ariaLabel}
      onChange={(_, v) => onChange(v || '00:00')} styles={{ root: { width: 130 } }} />
  );

/** Zeitplan ohne Cron-Kenntnisse: Häufigkeit, Uhrzeiten, Wochentage, Zeitfenster. */
export const ScheduleEditor: React.FC<{ value: ISyncSchedule; onChange: (s: ISyncSchedule) => void }> = ({ value, onChange }) => {
  const ui: IScheduleUi = value.ui ?? { ...defaultScheduleUi(), freq: 'cron', cron: value.cron };
  const [newTime, setNewTime] = React.useState('12:00');
  const info = scheduleInfo(ui);

  const update = (patch: Partial<IScheduleUi>): void => {
    const next = { ...ui, ...patch };
    const i = scheduleInfo(next);
    onChange({ ...value, ui: next, cron: i.cron, description: i.description });
  };
  const toggleDay = (d: number): void => {
    const days = ui.days.indexOf(d) >= 0 ? ui.days.filter(x => x !== d) : [...ui.days, d];
    if (days.length > 0) update({ days });
  };

  return (
    <Stack tokens={{ childrenGap: 14 }}>
      <Stack horizontal wrap tokens={{ childrenGap: 12 }} verticalAlign="end">
        <Dropdown label="Wie oft?" selectedKey={ui.freq} styles={{ root: { minWidth: 280 } }}
          options={[
            { key: 'times', text: 'Täglich zu festen Uhrzeiten' },
            { key: 'hourly', text: 'Jede Stunde' },
            { key: 'hours', text: 'Alle paar Stunden' },
            { key: 'minutes', text: 'Alle paar Minuten' },
            { key: 'cron', text: 'Eigener Cron-Ausdruck (für Profis)' }
          ]}
          onChange={(_, o) => update({ freq: o!.key as ScheduleFrequency, cron: ui.freq === 'cron' ? ui.cron : info.cron.split(' | ')[0] })} />
        {ui.freq === 'minutes' &&
          <Dropdown label="Intervall" selectedKey={ui.every} styles={{ root: { minWidth: 170 } }}
            options={[5, 10, 15, 30].map(n => ({ key: n, text: `alle ${n} Minuten` }))}
            onChange={(_, o) => update({ every: Number(o!.key) })} />}
        {ui.freq === 'hourly' &&
          <Dropdown label="Zur Minute" selectedKey={ui.hourMin} styles={{ root: { minWidth: 170 } }}
            options={[0, 15, 30, 45].map(n => ({ key: n, text: n === 0 ? ':00 (volle Stunde)' : `:${n}` }))}
            onChange={(_, o) => update({ hourMin: Number(o!.key) })} />}
        {ui.freq === 'hours' && <>
          <Dropdown label="Intervall" selectedKey={ui.hoursEvery} styles={{ root: { minWidth: 170 } }}
            options={[2, 3, 4, 6, 8, 12].map(n => ({ key: n, text: `alle ${n} Stunden` }))}
            onChange={(_, o) => update({ hoursEvery: Number(o!.key) })} />
          <TimeInput label="Erste Ausführung um" value={ui.hoursStart} onChange={v => update({ hoursStart: v })} />
        </>}
      </Stack>

      {ui.freq === 'times' &&
        <div>
          <label className="ms-Label" style={{ fontWeight: 600, display: 'block', marginBottom: 4 }}>Uhrzeiten</label>
          <Stack horizontal wrap tokens={{ childrenGap: 8 }} verticalAlign="center">
            {[...ui.times].sort().map(t =>
              <span key={t} className={`${styles.chip} ${styles.chip_info}`} style={{ display: 'inline-flex', alignItems: 'center', fontSize: 14, paddingRight: 2 }}>
                {t}
                <IconButton iconProps={{ iconName: 'Cancel' }} ariaLabel={`${t} entfernen`} styles={{ root: { height: 26, width: 26 } }}
                  disabled={ui.times.length === 1} onClick={() => update({ times: ui.times.filter(x => x !== t) })} />
              </span>)}
            <TimeInput value={newTime} onChange={setNewTime} ariaLabel="Neue Uhrzeit" />
            <DefaultButton text="+ Uhrzeit" onClick={() => { if (ui.times.indexOf(newTime) < 0) update({ times: [...ui.times, newTime].sort() }); }} />
          </Stack>
        </div>}

      {(ui.freq === 'minutes' || ui.freq === 'hourly') &&
        <Stack horizontal wrap tokens={{ childrenGap: 10 }} verticalAlign="center">
          <Checkbox label="Nur zwischen" checked={ui.window} onChange={(_, c) => update({ window: !!c })} />
          <TimeInput value={ui.from} onChange={v => update({ from: v })} disabled={!ui.window} ariaLabel="Von" />
          <span>und</span>
          <TimeInput value={ui.to} onChange={v => update({ to: v })} disabled={!ui.window} ariaLabel="Bis" />
          <span>Uhr</span>
        </Stack>}

      {ui.freq !== 'cron' &&
        <div>
          <label className="ms-Label" style={{ fontWeight: 600, display: 'block', marginBottom: 4 }}>An diesen Tagen</label>
          <div className={styles.dayButtons}>
            {DAYS.map(([d, l]) => {
              const on = ui.days.indexOf(d) >= 0;
              return <DefaultButton key={d} text={l} checked={on} toggle aria-pressed={on} onClick={() => toggleDay(d)}
                primary={on} styles={{ root: { minWidth: 44, padding: 0 } }} />;
            })}
            <span style={{ width: 8 }} />
            <DefaultButton text="Jeden Tag" onClick={() => update({ days: [...ALL_DAYS] })} />
            <DefaultButton text="Mo–Fr" onClick={() => update({ days: [...WORK_DAYS] })} />
          </div>
        </div>}

      {ui.freq === 'cron' &&
        <TextField label="Cron-Ausdruck (Minute Stunde Tag Monat Wochentag, Europe/Zurich; mehrere mit | trennen)"
          className={styles.mono} value={ui.cron}
          errorMessage={isPlausibleCron(ui.cron) ? undefined : 'Erwartet 5 Felder, z. B. 0 7 * * 1-5'}
          onChange={(_, v) => update({ cron: v || '' })} />}

      <div className={styles.summaryBox}>
        <div style={{ fontSize: 15, fontWeight: 600 }}>{info.description}</div>
        <div className={styles.subtle} style={{ color: 'inherit' }}>Nächste Ausführungen: {formatNext(info.next)}</div>
        <div className={styles.subtle}>Cron: <span className={styles.mono}>{info.cron || '—'}</span></div>
      </div>
    </Stack>
  );
};
