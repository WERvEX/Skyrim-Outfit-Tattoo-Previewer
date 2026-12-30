import { t } from '../i18n'
import { useEffect, useState } from 'react'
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
  const [packId, setPackId] = useState('')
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
    fetchTattooPacks(area, source, debouncedQuery)
      .then((res) => {
        if (cancelled) return
        setStatus(res.status)
        setPacks(res.packs)
        setPackId((prev) => (prev && res.packs.some((p) => p.id === prev) ? prev : ''))
      })
      .catch((err) => {
        if (cancelled) return
        setError(err instanceof Error ? err.message : String(err))
      })
    return () => {
      cancelled = true
    }
  }, [area, source, debouncedQuery])

  useEffect(() => {
    let cancelled = false
    setLoading(true)
    setError(null)
    fetchTattooItems(packId, area, source, debouncedQuery, 0, 60)
      .then((res) => {
        if (cancelled) return
        setStatus(res.status)
        setItems(res.items)
        setTotalMatched(res.totalMatched)
        setPage(0)
        setLoading(false)
      })
      .catch((err) => {
        if (cancelled) return
        setError(err instanceof Error ? err.message : String(err))
        setLoading(false)
      })
    return () => {
      cancelled = true
    }
  }, [packId, area, source, debouncedQuery])

  const loadMore = async () => {
    const nextPage = page + 1
    setLoading(true)
    try {
      const res = await fetchTattooItems(packId, area, source, debouncedQuery, nextPage, 60)
      setItems((prev) => [...prev, ...res.items])
      setTotalMatched(res.totalMatched)
      setPage(nextPage)
    } catch (err) {
      setError(err instanceof Error ? err.message : String(err))
    } finally {
      setLoading(false)
    }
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
        <input
          type="text"
          placeholder={t("搜索纹身名、分组或 Mod...")}
          value={query}
          onChange={(e) => setQuery(e.target.value)}
        />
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
        <select value={packId} onChange={(e) => setPackId(e.target.value)}>
          <option value="">{t("全部纹身包 (")}{packs.length})</option>
          {packs.map((p) => (
            <option key={p.id} value={p.id}>
              [{p.source === 'slavetats' ? 'ST' : 'RM'}] {p.name} ({p.itemCount})
            </option>
          ))}
        </select>
      </div>

      {error && (
        <div className="pill error" style={{ maxWidth: '100%' }}>
          {error}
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
      {!loading && items.length < totalMatched && (
        <button type="button" className="btn" onClick={loadMore}>
          {t("加载更多 (")}{items.length} / {totalMatched})
        </button>
      )}
    </>
  )
}
