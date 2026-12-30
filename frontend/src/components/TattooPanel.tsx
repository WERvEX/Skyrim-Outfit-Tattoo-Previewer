import { CatalogSearch, Details } from './Catalog'
import { t } from '../i18n'
import { useEffect, useMemo, useState } from 'react'
import {
  fetchTattooItems,
  fetchTattooPacks,
  getTattooThumbUrl,
  type TattooArea,
  type TattooCatalogStatus,
  type TattooItemInfo,
  type TattooPackSummary,
} from '../api/client'

const AREA_LABEL: Record<TattooArea, string> = {
  get body() { return t("身体") },
  get face() { return t("脸部") },
  get hands() { return t("手部") },
  get feet() { return t("脚部") },
}

interface TattooPanelProps {
  activeLayerIds: Set<string>
  onAddOrToggle: (item: TattooItemInfo) => void
}

export function TattooPanel({ activeLayerIds, onAddOrToggle }: TattooPanelProps) {
  const [area, setArea] = useState<'all' | TattooArea>('all')
  const [source, setSource] = useState<'all' | 'slavetats' | 'racemenu'>('all')
  const [selectedMod, setSelectedMod] = useState('')
  const [selectedPack, setSelectedPack] = useState('')
  const [scope, setScope] = useState('all')
  const [query, setQuery] = useState('')
  const [debouncedQuery, setDebouncedQuery] = useState('')

  const [status, setStatus] = useState<TattooCatalogStatus | null>(null)
  const [packs, setPacks] = useState<TattooPackSummary[]>([])
  const [items, setItems] = useState<TattooItemInfo[]>([])
  const [totalMatched, setTotalMatched] = useState(0)
  const [page, setPage] = useState(0)
  const [loading, setLoading] = useState(false)
  const [error, setError] = useState<string | null>(null)

  useEffect(() => {
    const t = setTimeout(() => setDebouncedQuery(query), 200)
    return () => clearTimeout(t)
  }, [query])

  useEffect(() => {
    let cancelled = false
    setError(null)
    setPage(0)
    fetchTattooPacks(area, source, debouncedQuery, scope)
      .then((res) => {
        if (cancelled) return
        setStatus(res.status)
        setPacks(res.packs)
        setSelectedMod(prev => res.packs.some(p => p.sourceMod === prev) ? prev : '')
      })
      .catch((err) => {
        if (cancelled) return
        setError(err instanceof Error ? err.message : String(err))
      })
    return () => {
      cancelled = true
    }
  }, [area, source, debouncedQuery, scope])

  const mods = useMemo(() => {
    const groups = new Map<string, TattooPackSummary[]>()
    for (const pack of packs) {
      const group = groups.get(pack.sourceMod)
      if (group) group.push(pack)
      else groups.set(pack.sourceMod, [pack])
    }
    return groups
  }, [packs])
  const sections = mods.get(selectedMod) ?? []
  const current = sections.find(p => p.id === selectedPack) ?? sections[0]
  const packId = current?.id ?? ''

  useEffect(() => {
    let cancelled = false
    if (!packId) return
    setLoading(true)
    setItems([])
    fetchTattooItems(packId, area, source, debouncedQuery, page, 60, scope)
      .then(res => {
        if (cancelled) return
        setItems(res.items)
        setTotalMatched(res.totalMatched)
      })
      .catch(err => { if (!cancelled) setError(String(err)) })
      .finally(() => { if (!cancelled) setLoading(false) })
    return () => { cancelled = true }
  }, [packId, area, source, debouncedQuery, scope, page])

  const choose = (mod: string, id = '') => {
    setPage(0)
    setError(null)
    setSelectedMod(mod)
    setSelectedPack(id)
  }

  return (
    <>
      <div className="section sticky-controls">
        <div className="section-title">
          <span>{t("纹身图鉴")}</span>
          <span className="part-row-meta">
            {status?.ready ? t(`${status.packCount} 包 / ${status.totalItems} 张`, `${status.packCount} packs / ${status.totalItems} tattoos`) : t("扫描中...")}
          </span>
        </div>
        <CatalogSearch scope={scope} onScope={setScope} query={query} onQuery={setQuery} />
        <div className="filter-pills-5">
          {(['all', 'body', 'face', 'hands', 'feet'] as const).map((a) => (
            <button
              key={a}
              type="button"
              className={`pill-btn${area === a ? ' active' : ''}`}
              onClick={() => setArea(a)}
            >
              {a === 'all' ? t("全部") : AREA_LABEL[a]}
            </button>
          ))}
        </div>
        <div className="filter-pills">
          <button
            type="button"
            className={`pill-btn${source === 'all' ? ' active' : ''}`}
            onClick={() => setSource('all')}
          >
            {t("全部来源")}
          </button>
          <button
            type="button"
            className={`pill-btn${source === 'slavetats' ? ' active' : ''}`}
            onClick={() => setSource('slavetats')}
          >
            SlaveTats
          </button>
          <button
            type="button"
            className={`pill-btn${source === 'racemenu' ? ' active' : ''}`}
            onClick={() => setSource('racemenu')}
          >
            RaceMenu
          </button>
        </div>
        <div className="pager-compact">
          <span className="pager-info">{mods.size} Mod · {packs.length} {t('分组', 'groups')}</span>
          <button className="btn-xs secondary" onClick={() => {
            setArea('all'); setSource('all'); setScope('all'); setQuery(''); choose('')
          }}>{t('重置筛选', 'Reset')}</button>
        </div>

      </div>

      {error && (
        <div className="pill error" style={{ maxWidth: '100%' }}>
          {error}
        </div>
      )}

      <div className="plugin-list">
        {status && !packs.length && <div className="muted-note">{t("没有找到匹配的纹身")}</div>}
        {Array.from(mods, ([mod, groups]) => {
          const sources = [...new Set(groups.map(p => p.source === 'slavetats' ? 'SlaveTats' : 'RaceMenu'))]
          const areas = [...new Set(groups.flatMap(p => p.areas))]
          const open = selectedMod === mod
          return (
            <button key={mod} className={`plugin-card plugin-header${open ? ' current' : ''}`}
              onClick={() => choose(open ? '' : mod)} aria-expanded={open}>
              <div className="plugin-meta">
                <div className="plugin-mod" title={mod}>{mod}</div>
                <div className="plugin-esp">
                  {sources.join(' / ')} · {groups.length === 1 ? groups[0].name : t(`${groups.length} 个分组`, `${groups.length} groups`)}
                </div>
                <small>{areas.map(a => AREA_LABEL[a]).join(' / ')}</small>
              </div>
              <span className="pack-count">{groups.reduce((sum, p) => sum + p.itemCount, 0)} ›</span>
            </button>
          )
        })}
      </div>
      {current && <Details key={packId + page + area + source + scope + debouncedQuery}
        title={current.sourceMod} subtitle={current.name} close={() => choose('')}>
      {sections.length > 1 && (
        <div className="section-picker">
          <select aria-label={t('纹身分组', 'Tattoo group')} value={packId}
            onChange={e => choose(selectedMod, e.target.value)}>
            {sections.map(p => <option key={p.id} value={p.id}>
              {p.source === 'slavetats' ? 'SlaveTats' : 'RaceMenu'} · {p.name} ({p.itemCount})
            </option>)}
          </select>
        </div>
      )}
      <div className="tat-grid">
        {items.map((item) => {
          const isActive = activeLayerIds.has(item.id)
          return (
            <button
              key={item.id}
              type="button"
              className={`tat-card${isActive ? ' active' : ''}`}
              title={t(`${item.packName} · ${item.name}（点击${isActive ? '取消叠加' : '叠加到皮肤'}）`, `${item.packName} · ${item.name} (click to ${isActive ? 'remove' : 'apply'})`)}
              onClick={() => onAddOrToggle(item)}
            >
              <div className="tat-thumb-box">
                <img src={getTattooThumbUrl(item.texturePath, 192)} alt={item.name} loading="lazy" />
                {isActive && <span className="tat-check-badge">✓</span>}
                <span className="tat-area-badge">{AREA_LABEL[item.area]}</span>
              </div>
              <div className="tat-caption">{item.name}</div>
            </button>
          )
        })}
      </div>

      {loading && <div className="muted-note">{t("正在加载纹身缩略图...")}</div>}
      {!loading && items.length === 0 && <div className="muted-note">{t("没有找到匹配的纹身")}</div>}
      {!loading && totalMatched > 60 && (
        <div className="detail-pages">
          <button className="btn-xs secondary" disabled={!page} onClick={() => setPage(page - 1)}>{t("上一页")}</button>
          {page + 1} / {Math.ceil(totalMatched / 60)}
          <button className="btn-xs secondary" disabled={(page + 1) * 60 >= totalMatched} onClick={() => setPage(page + 1)}>{t("下一页")}</button>
        </div>
      )}
      </Details>}
    </>
  )
}
