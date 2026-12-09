import { IScheduleUi } from '../models';

/**
 * Übersetzt den verständlichen Zeitplan (z. B. «2× täglich um 07:00 und 17:00») in Cron-Ausdrücke für den Dienst.
 * Mehrere Ausdrücke werden mit « | » getrennt.
 */
export const ALL_DAYS = [0, 1, 2, 3, 4, 5, 6];
export const WORK_DAYS = [1, 2, 3, 4, 5];
const DAY_NAMES = ['So', 'Mo', 'Di', 'Mi', 'Do', 'Fr', 'Sa'];

export function defaultScheduleUi(): IScheduleUi {
  return {
    freq: 'times', every: 15, hourMin: 0, hoursEvery: 4, hoursStart: '06:00',
    window: false, from: '06:00', to: '20:00', times: ['07:00', '17:00'], days: [...ALL_DAYS], cron: '0 7,17 * * *'
  };
}

const pad = (n: number): string => (n < 10 ? '0' : '') + n;
const hm = (t: string): [number, number] => {
  const [h, m] = (t || '00:00').split(':');
  return [Number(h) || 0, Number(m) || 0];
};

export interface IScheduleInfo {
  cron: string;
  description: string;
  next: Date[];
}

export function dayText(days: number[]): string {
  const sorted = [...days].sort((a, b) => a - b);
  if (sorted.length === 7) return '';
  if (sorted.join() === '1,2,3,4,5') return 'Mo–Fr';
  if (sorted.join() === '0,6') return 'Sa & So';
  return [1, 2, 3, 4, 5, 6, 0].filter(d => sorted.indexOf(d) >= 0).map(d => DAY_NAMES[d]).join(', ');
}

export function scheduleInfo(x: IScheduleUi, from: Date = new Date()): IScheduleInfo {
  const days = [...x.days].sort((a, b) => a - b);
  let dow = '*';
  if (days.length < 7) {
    const contiguous = days.every((d, i) => i === 0 || d === days[i - 1] + 1);
    dow = contiguous && days.length > 2 ? `${days[0]}-${days[days.length - 1]}` : days.join(',');
  }
  const dt = dayText(days);
  const [fh, fm] = hm(x.from);
  const [th, tm] = hm(x.to);
  const hrs = x.window ? `${fh}-${Math.max(fh, tm > 0 ? th : th - 1)}` : '*';
  const fromM = fh * 60 + fm;
  const toM = th * 60 + tm;
  const inWin = (m: number): boolean => !x.window || (m >= fromM && m < toM);
  const win = x.window ? `, ${x.from}–${x.to} Uhr` : '';
  const dtx = dt ? `, ${dt}` : '';

  let cron = '';
  let description = '';
  let match: ((d: Date) => boolean) | undefined;

  switch (x.freq) {
    case 'minutes':
      cron = `*/${x.every} ${hrs} * * ${dow}`;
      description = `Alle ${x.every} Minuten${win}${dtx}`;
      match = d => d.getMinutes() % x.every === 0 && inWin(d.getHours() * 60 + d.getMinutes());
      break;
    case 'hourly':
      cron = `${x.hourMin} ${hrs} * * ${dow}`;
      description = `Jede Stunde um :${pad(x.hourMin)}${win}${dtx}`;
      match = d => d.getMinutes() === x.hourMin && inWin(d.getHours() * 60 + d.getMinutes());
      break;
    case 'hours': {
      const [sh, sm] = hm(x.hoursStart);
      cron = `${sm} ${sh}-23/${x.hoursEvery} * * ${dow}`;
      description = `Alle ${x.hoursEvery} Stunden ab ${x.hoursStart} Uhr${dtx}`;
      match = d => d.getMinutes() === sm && d.getHours() >= sh && (d.getHours() - sh) % x.hoursEvery === 0;
      break;
    }
    case 'times': {
      const times = [...x.times].sort();
      const byMin: Record<number, number[]> = {};
      times.forEach(t => { const [h, m] = hm(t); (byMin[m] = byMin[m] || []).push(h); });
      cron = Object.keys(byMin).map(m => `${m} ${byMin[Number(m)].sort((a, b) => a - b).join(',')} * * ${dow}`).join(' | ');
      const list = times.length > 1 ? `${times.slice(0, -1).join(', ')} und ${times[times.length - 1]}` : times[0];
      description = times.length === 1
        ? `${dt ? dt + ' um' : 'Täglich um'} ${list} Uhr`
        : `${times.length}× ${dt ? `am Tag (${dt})` : 'täglich'} um ${list} Uhr`;
      match = d => times.indexOf(`${pad(d.getHours())}:${pad(d.getMinutes())}`) >= 0;
      break;
    }
    default:
      return { cron: x.cron, description: 'Eigener Cron-Ausdruck', next: [] };
  }

  // Nächste drei Ausführungen in der Ortszeit des Browsers (für Europe/Zurich identisch in der Schweiz)
  const next: Date[] = [];
  const d = new Date(from.getFullYear(), from.getMonth(), from.getDate(), from.getHours(), from.getMinutes() + 1);
  for (let i = 0; i < 60 * 24 * 8 && next.length < 3; i++, d.setMinutes(d.getMinutes() + 1)) {
    if (days.indexOf(d.getDay()) >= 0 && match(d)) next.push(new Date(d.getTime()));
  }
  return { cron, description, next };
}

export function formatNext(dates: Date[], now: Date = new Date()): string {
  if (dates.length === 0) return 'werden vom Dienst berechnet';
  return dates.map(d => {
    const same = d.toDateString() === now.toDateString();
    return `${same ? 'Heute' : `${DAY_NAMES[d.getDay()]} ${pad(d.getDate())}.${pad(d.getMonth() + 1)}.`} ${pad(d.getHours())}:${pad(d.getMinutes())}`;
  }).join(' · ');
}

/** Einfache Prüfung eines Cron-Ausdrucks (5 Felder je Teil); die genaue Prüfung macht der Dienst. */
export function isPlausibleCron(cron: string): boolean {
  const parts = cron.split('|').map(p => p.trim()).filter(p => p.length > 0);
  return parts.length > 0 && parts.every(p => p.split(/\s+/).length === 5 && /^[\d*/,\- ]+$/.test(p));
}
