import * as React from 'react';
import { Checkbox, ComboBox, DefaultButton, Dropdown, IComboBoxOption, IconButton, SelectableOptionMenuItemType, TextField } from '@fluentui/react';
import { ConflictPolicy, IAttributeMapping, IEntraSchema, SyncDirection, TransformKind } from '../models';
import { conflictLabels, directionLabels, newMapping, transformLabels } from './common';
import styles from './UpsSyncAdmin.module.scss';

export function validateMapping(m: IAttributeMapping): string[] {
  const errors: string[] = [];
  if (!m.entraAttribute.trim()) errors.push('Entra-Attribut fehlt.');
  if (!m.upsProperty.trim()) errors.push('UPS-Eigenschaft fehlt.');
  if (m.direction === 'Both' && m.transform !== 'None' && m.transform !== 'Trim') errors.push('Bei «Beidseitig» nur «Keine» oder «Trim».');
  if (m.direction !== 'ToUps' && m.entraAttribute === 'manager') errors.push('«manager» kann nicht nach Entra geschrieben werden.');
  if (m.transform === 'Map' && !/=/.test(m.transformParameter ?? '')) errors.push('Wertzuordnung im Format A=B; C=D angeben.');
  if (m.transform === 'Template' && !(m.transformParameter ?? '').trim()) errors.push('Vorlage angeben, z. B. {department} / {city}.');
  return errors;
}

const paramPlaceholder: Partial<Record<TransformKind, string>> = {
  Map: 'ZH=Zürich; UR=Altdorf; *=Andere',
  Template: '{department} / {officeLocation}',
  MultiValue: 'Trennzeichen, Standard ;'
};

export const MappingTable: React.FC<{
  mappings: IAttributeMapping[];
  schema?: IEntraSchema;
  upsNames: string[];
  onChange: (m: IAttributeMapping[]) => void;
}> = ({ mappings, schema, upsNames, onChange }) => {
  const entraOptions: IComboBoxOption[] = React.useMemo(() => {
    const opts: IComboBoxOption[] = [];
    const header = (key: string, text: string): void => { opts.push({ key, text, itemType: SelectableOptionMenuItemType.Header }); };
    header('h-std', 'Standardattribute');
    (schema?.standard ?? ['department', 'jobTitle', 'employeeId', 'employeeType', 'employeeOrgData.costCenter', 'officeLocation', 'mobilePhone'])
      .forEach(a => opts.push({ key: a, text: a }));
    header('h-ext', 'extensionAttribute1–15');
    (schema?.onPremisesExtensionAttributes ?? []).forEach(a => opts.push({ key: a, text: a }));
    if (schema && schema.directoryExtensions.length > 0) {
      header('h-dir', 'Verzeichniserweiterungen');
      schema.directoryExtensions.forEach(e => opts.push({
        key: e.name, text: e.name + (e.isMultiValued ? ' (mehrwertig)' : '') + (e.isSyncedFromOnPremises ? ' (aus AD)' : '')
      }));
    }
    return opts;
  }, [schema]);
  const upsOptions: IComboBoxOption[] = React.useMemo(() => upsNames.map(n => ({ key: n, text: n })), [upsNames]);

  const set = (i: number, patch: Partial<IAttributeMapping>): void =>
    onChange(mappings.map((m, j) => (j === i ? { ...m, ...patch } : m)));

  return (
    <div>
      <div className={styles.tableWrap}>
        <table className={styles.table} style={{ minWidth: 1050 }}>
          <thead>
            <tr>
              <th style={{ width: '26%' }}>Entra-Attribut</th>
              <th style={{ width: '18%' }}>UPS-Eigenschaft</th>
              <th style={{ width: '13%' }}>Richtung</th>
              <th style={{ width: '13%' }}>Bei Konflikt</th>
              <th style={{ width: '21%' }}>Transformation</th>
              <th style={{ width: '5%' }} title="Leere Quellwerte schreiben (löscht den Zielwert)">Leer</th>
              <th style={{ width: '4%' }}><span className="ms-screenReaderOnly">Entfernen</span></th>
            </tr>
          </thead>
          <tbody>
            {mappings.map((m, i) => {
              const errors = validateMapping(m);
              return (
                <tr key={m.id}>
                  <td>
                    <ComboBox allowFreeform autoComplete="on" ariaLabel="Entra-Attribut" options={entraOptions}
                      text={m.entraAttribute} selectedKey={m.entraAttribute} useComboBoxAsMenuWidth
                      onChange={(_, o, __, v) => set(i, { entraAttribute: String(o?.key ?? v ?? '').trim() })} />
                    {errors.length > 0 && <div style={{ color: '#a4262c', fontSize: 12, marginTop: 4 }}>{errors.join(' ')}</div>}
                  </td>
                  <td>
                    <ComboBox allowFreeform autoComplete="on" ariaLabel="UPS-Eigenschaft" options={upsOptions}
                      text={m.upsProperty} selectedKey={m.upsProperty} useComboBoxAsMenuWidth
                      onChange={(_, o, __, v) => set(i, { upsProperty: String(o?.key ?? v ?? '').trim() })} />
                  </td>
                  <td>
                    <Dropdown ariaLabel="Richtung" selectedKey={m.direction}
                      options={(Object.keys(directionLabels) as SyncDirection[]).map(k => ({ key: k, text: directionLabels[k] }))}
                      onChange={(_, o) => set(i, { direction: o!.key as SyncDirection })} />
                  </td>
                  <td>
                    <Dropdown ariaLabel="Bei Konflikt" selectedKey={m.conflict} disabled={m.direction !== 'Both'}
                      options={(Object.keys(conflictLabels) as ConflictPolicy[]).map(k => ({ key: k, text: conflictLabels[k] }))}
                      onChange={(_, o) => set(i, { conflict: o!.key as ConflictPolicy })} />
                  </td>
                  <td>
                    <Dropdown ariaLabel="Transformation" selectedKey={m.transform}
                      options={(Object.keys(transformLabels) as TransformKind[]).map(k => ({ key: k, text: transformLabels[k] }))}
                      onChange={(_, o) => set(i, { transform: o!.key as TransformKind })} />
                    {paramPlaceholder[m.transform] !== undefined &&
                      <TextField ariaLabel="Parameter der Transformation" className={styles.mono} style={{ marginTop: 6 }}
                        placeholder={paramPlaceholder[m.transform]} value={m.transformParameter ?? ''}
                        onChange={(_, v) => set(i, { transformParameter: v })} />}
                  </td>
                  <td>
                    <Checkbox ariaLabel="Leere Werte schreiben" checked={m.writeEmpty} onChange={(_, c) => set(i, { writeEmpty: !!c })} styles={{ root: { marginTop: 6 } }} />
                  </td>
                  <td>
                    <IconButton iconProps={{ iconName: 'Delete' }} ariaLabel="Zuordnung entfernen" title="Zuordnung entfernen"
                      onClick={() => onChange(mappings.filter((_, j) => j !== i))} />
                  </td>
                </tr>
              );
            })}
            {mappings.length === 0 &&
              <tr><td colSpan={7} className={styles.subtle}>Noch keine Zuordnungen.</td></tr>}
          </tbody>
        </table>
      </div>
      <DefaultButton iconProps={{ iconName: 'Add' }} text="Zuordnung hinzufügen" style={{ marginTop: 8 }}
        onClick={() => onChange([...mappings, newMapping({ upsProperty: upsNames[0] ?? '' })])} />
      <p className={styles.subtle} style={{ marginTop: 8 }}>
        «Leer» = leere Quellwerte ebenfalls schreiben (löscht den Zielwert). Die Konfliktregel gilt nur bei «Beidseitig».
        Wertzuordnung z. B. <span className={styles.mono}>ZH=Zürich; UR=Altdorf; *=Andere</span>,
        Vorlage z. B. <span className={styles.mono}>{'{department} / {officeLocation}'}</span>.
      </p>
    </div>
  );
};
