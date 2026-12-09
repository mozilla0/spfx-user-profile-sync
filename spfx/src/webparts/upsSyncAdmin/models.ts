export type SyncDirection = 'ToUps' | 'ToEntra' | 'Both';
export type ConflictPolicy = 'EntraWins' | 'UpsWins' | 'Skip';
export type TransformKind = 'None' | 'Trim' | 'Upper' | 'Lower' | 'Map' | 'Template' | 'MultiValue';
export type RunStatus = 'Queued' | 'Running' | 'Succeeded' | 'Warning' | 'Failed';
export type RunTrigger = 'Schedule' | 'Manual' | 'Full' | 'DryRun';
export type LogKind = 'Change' | 'Conflict' | 'Error' | 'Info';

export interface IAttributeMapping {
  id: string;
  entraAttribute: string;
  upsProperty: string;
  direction: SyncDirection;
  conflict: ConflictPolicy;
  transform: TransformKind;
  transformParameter?: string;
  writeEmpty: boolean;
}

export type ScheduleFrequency = 'times' | 'hourly' | 'hours' | 'minutes' | 'cron';

/** Darstellung des Zeitplans im Editor (wird im Profil unter schedule.ui gespeichert). */
export interface IScheduleUi {
  freq: ScheduleFrequency;
  every: number;
  hourMin: number;
  hoursEvery: number;
  hoursStart: string;
  window: boolean;
  from: string;
  to: string;
  times: string[];
  days: number[];
  cron: string;
}

export interface ISyncSchedule {
  cron: string;
  timeZone: string;
  ui?: IScheduleUi;
  description?: string;
}

export interface ISyncScope {
  userFilter?: string;
  groupId?: string;
  groupDisplayName?: string;
}

export interface ISyncProfile {
  id: string;
  name: string;
  enabled: boolean;
  useDelta: boolean;
  dryRunOnly: boolean;
  schedule: ISyncSchedule;
  scope: ISyncScope;
  mappings: IAttributeMapping[];
  lastScheduledUtc?: string;
  lastRunId?: string;
  lastRunStatus?: RunStatus;
  lastRunUtc?: string;
  lastRunSummary?: string;
  nextRunUtc?: string;
}

export interface IProfileListItem {
  profile: ISyncProfile;
  running: boolean;
  runningRunId?: string;
}

export interface IRunRecord {
  runId: string;
  profileId: string;
  profileName: string;
  trigger: RunTrigger;
  status: RunStatus;
  startedBy?: string;
  queuedUtc: string;
  startedUtc?: string;
  endedUtc?: string;
  checked: number;
  changed: number;
  conflicts: number;
  errors: number;
  dryRun: boolean;
  full: boolean;
  message?: string;
}

export interface ILogEntry {
  timeUtc: string;
  upn?: string;
  displayName?: string;
  attribute?: string;
  oldValue?: string;
  newValue?: string;
  direction?: string;
  result: string;
  kind: LogKind;
}

export interface IServiceSettings {
  maxParallel: number;
  retentionDays: number;
  maxLogEntriesPerRun: number;
  lastCleanupUtc?: string;
}

export interface IPermissionCheck {
  name: string;
  purpose: string;
  ok: boolean;
  detail?: string;
}

export interface IPreviewDecision {
  attribute: string;
  entraValue?: string;
  upsValue?: string;
  lastSyncedValue?: string;
  action: string;
  target?: string;
  newValue?: string;
}

export interface IDirectoryExtension {
  name: string;
  dataType: string;
  isMultiValued: boolean;
  isSyncedFromOnPremises: boolean;
  ownApp: boolean;
}

export interface IEntraSchema {
  standard: string[];
  onPremisesExtensionAttributes: string[];
  directoryExtensions: IDirectoryExtension[];
  extensionPrefix?: string;
}

export interface IHealth {
  service: string;
  version: string;
  caller: string;
  isAdmin: boolean;
  adminRole: string;
  spoAdminUrl: string;
  extensionAppId: string;
}

/** Verbindung zum Dienst; im Verbindungscode der Bereitstellung enthalten. */
export interface IServiceConnection {
  apiUrl: string;
  appIdUri: string;
  apiAppId?: string;
  apiServicePrincipalId?: string;
  apiAppDisplayName?: string;
}
