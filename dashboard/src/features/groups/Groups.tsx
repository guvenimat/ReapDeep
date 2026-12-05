import { useEffect, useState } from 'react'
import { api, errorMessage } from '../../api/client'
import type { GroupDetail } from '../../api/types'
import { Badge, Card, JsonView, Status } from '../../components/ui'
import { dateTime, num } from '../../lib/format'
import { useDebounced, useQuery } from '../../lib/hooks'
import { EventsTable } from '../events/Events'

export function Groups({ id, canManage }: { id?: string; canManage: boolean }) {
  const types = useQuery((signal) => api.groupTypes(signal), [])
  const [type, setType] = useState('')
  const [search, setSearch] = useState('')
  const [selected, setSelected] = useState<string | undefined>(id)
  const [version, setVersion] = useState(0)
  const debounced = useDebounced(search)
  const groups = useQuery((signal) => type
    ? api.groups({ type, search: debounced.trim() || undefined }, signal)
    : Promise.resolve({ groups: [], next_cursor: null }), [type, debounced, version])
  const detail = useQuery((signal) => type && selected
    ? api.group(type, selected, signal)
    : Promise.resolve(undefined), [type, selected, version])

  useEffect(() => {
    if (!type && types.data?.group_types.length) setType(types.data.group_types[0].name)
  }, [type, types.data])

  const deleteGroup = async () => {
    if (!type || !selected) return
    if (!window.confirm(`Delete group "${selected}"? Its events stay, but its properties disappear.`)) return
    try {
      await api.deleteGroup(type, selected)
      setSelected(undefined)
      setVersion((v) => v + 1)
    } catch (err) {
      window.alert(errorMessage(err))
    }
  }

  const deleteType = async () => {
    if (!type) return
    if (!window.confirm(`Delete group type "${type}"? Its groups and properties are removed; events stay.`)) return
    try {
      await api.deleteGroupType(type)
      setType('')
      setSelected(undefined)
      setVersion((v) => v + 1)
    } catch (err) {
      window.alert(errorMessage(err))
    }
  }

  return (
    <div className={selected ? 'split' : 'stack'}>
      <div className="stack">
        <div className="toolbar">
          <div className="row">
            <label className="inline">
              Type
              <select value={type} onChange={(e) => { setType(e.target.value); setSelected(undefined) }} aria-label="Group type">
                {(types.data?.group_types ?? []).map((t) => <option key={t.name} value={t.name}>{t.name}</option>)}
              </select>
            </label>
            {canManage && type && <button type="button" className="danger small" onClick={deleteType}>Delete type</button>}
          </div>
          <div className="search-input grow">
            <input placeholder="Search by key or property value" value={search} onChange={(e) => setSearch(e.target.value)} aria-label="Search groups" />
          </div>
        </div>
        <Status state={groups} empty={groups.data?.groups.length === 0} emptyText="No groups match this search.">
          <Card className="flush">
            <div className="table-wrap">
              <table data-testid="groups-table">
                <thead><tr><th>Group</th><th>Type</th><th>Properties</th><th>Updated</th></tr></thead>
                <tbody>
                  {(groups.data?.groups ?? []).map((g) => (
                    <tr key={`${g.group_type}:${g.group_key}`} className={`clickable${g.group_key === selected ? ' open' : ''}`} onClick={() => setSelected(g.group_key)}>
                      <td className="mono">{g.group_key}</td>
                      <td>{g.group_type}</td>
                      <td className="truncate muted">{Object.entries(g.properties).slice(0, 4).map(([k, v]) => `${k}: ${String(v)}`).join(' · ')}</td>
                      <td className="nowrap tabular muted">{dateTime(g.updated_at)}</td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
          </Card>
        </Status>
      </div>
      {selected && type && <GroupPanel type={type} groupKey={selected} detail={detail.data} canManage={canManage}
        onClose={() => setSelected(undefined)} onDelete={deleteGroup} />}
    </div>
  )
}

function GroupPanel({ type, groupKey, detail, canManage, onClose, onDelete }: {
  type: string; groupKey: string; detail?: GroupDetail; canManage: boolean; onClose: () => void; onDelete: () => void
}) {
  return (
    <aside className="card detail-panel" data-testid="group-detail">
      <div className="person-hero">
        <div className="person-hero-text">
          <h2>{groupKey}</h2>
          <div className="row"><Badge>{type}</Badge></div>
        </div>
        <button type="button" className="icon-button" onClick={onClose} aria-label="Close">×</button>
      </div>
      {detail ? (
        <>
          <dl className="kv">
            <dt>group_key</dt><dd className="mono">{detail.group_key}</dd>
            <dt>members</dt><dd>{num(detail.member_count)} persons in the last 30 days</dd>
          </dl>
          <div className="editor-title">Properties</div>
          <JsonView value={detail.properties} />
          {canManage && <button type="button" className="danger" onClick={onDelete}>Delete group</button>}
          <div className="editor-title">Recent events · {num(detail.events.length)}</div>
          <EventsTable events={detail.events} />
        </>
      ) : <p className="muted">Loading…</p>}
    </aside>
  )
}
