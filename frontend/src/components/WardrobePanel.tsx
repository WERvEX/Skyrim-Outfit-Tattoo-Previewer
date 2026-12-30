import { CatalogSearch, Details } from './Catalog'
import { t } from '../i18n'
import { useEffect, useMemo, useRef, useState } from 'react'
import {
  fetchArmorPluginDetail,
  fetchArmorPlugins,
  type ArmorCatalogStatus,
  type ArmorItemGroup,
  type ArmorPluginDetail,
  type ArmorPluginSummary,
  type ArmorVariantInfo,
} from '../api/client'

export interface EquippedArmorItem {
  formKey: string
  groupId: string
  pluginName: string
  name: string
  variantLabel: string
  slotsMask: number
  slotLabels: string[]
  hhOffset: number
}

interface WardrobePanelProps {
  equipped: Record<string, EquippedArmorItem>
  onEquipVariant: (pluginName: string, group: ArmorItemGroup, variant: ArmorVariantInfo) => void
  onUnequip: (formKey: string) => void
  onUnequipPlugin: (pluginName: string) => void
  onEquipFullSet: (detail: Promise<ArmorPluginDetail | null>) => void
}

const PAGE_SIZE_OPTIONS = [20, 30, 50, 100]

export function WardrobePanel({
  equipped,
  onEquipVariant,
  onUnequip,
  onUnequipPlugin,
  onEquipFullSet,
}: WardrobePanelProps) {
  const listTopRef = useRef<HTMLDivElement | null>(null)
  const [filter, setFilter] = useState<'clothing' | 'all'>('clothing')
  const [scope, setScope] = useState('all')
  const [query, setQuery] = useState('')
  const [debouncedQuery, setDebouncedQuery] = useState('')
  const [page, setPage] = useState(1)
  const [pageSize, setPageSize] = useState(30)

  const [catalogStatus, setCatalogStatus] = useState<ArmorCatalogStatus | null>(null)
  const [plugins, setPlugins] = useState<ArmorPluginSummary[]>([])
  const [loadingList, setLoadingList] = useState(false)
  const [listError, setListError] = useState<string | null>(null)

  const [selected, setSelected] = useState('')
  const [detailsCache, setDetailsCache] = useState<Record<string, ArmorPluginDetail>>({})
  const [loadingDetail, setLoadingDetail] = useState<Record<string, boolean>>({})

  useEffect(() => {
    const t = setTimeout(() => setDebouncedQuery(query), 200)
    return () => clearTimeout(t)
  }, [query])

  useEffect(() => {
    setSelected('')
    setPage(1)
  }, [filter, debouncedQuery, pageSize, scope])

  useEffect(() => {
    let cancelled = false
    setLoadingList(true)
    setListError(null)
    fetchArmorPlugins(filter, debouncedQuery, scope)
      .then((res) => {
        if (cancelled) return
        setCatalogStatus(res.status)
        setPlugins(res.plugins)
        setLoadingList(false)
      })
      .catch((err) => {
        if (cancelled) return
        setListError(err instanceof Error ? err.message : String(err))
        setLoadingList(false)
      })
    return () => {
      cancelled = true
    }
  }, [filter, debouncedQuery, scope])

  const totalPages = Math.max(1, Math.ceil(plugins.length / pageSize))
  const safePage = Math.min(page, totalPages)
  const pagedPlugins = useMemo(
    () => plugins.slice((safePage - 1) * pageSize, safePage * pageSize),
    [plugins, safePage, pageSize],
  )

  const goToPage = (next: number) => {
    const clamped = Math.max(1, Math.min(totalPages, next))
    setSelected('')
    setPage(clamped)
    const scroller = listTopRef.current?.closest('.sidebar-body')
    if (scroller) scroller.scrollTo({ top: 0, behavior: 'smooth' })
  }

  const wornCountByPlugin = useMemo(() => {
    const counts: Record<string, number> = {}
    for (const item of Object.values(equipped)) {
      counts[item.pluginName] = (counts[item.pluginName] ?? 0) + 1
    }
    return counts
  }, [equipped])

  const ensureDetail = async (pluginName: string): Promise<ArmorPluginDetail | null> => {
    if (detailsCache[pluginName]) return detailsCache[pluginName]
    setLoadingDetail((prev) => ({ ...prev, [pluginName]: true }))
    try {
      const detail = await fetchArmorPluginDetail(pluginName)
      setDetailsCache((prev) => ({ ...prev, [pluginName]: detail }))
      return detail
    } catch (err) {
      setListError(err instanceof Error ? err.message : String(err))
      return null
    } finally {
      setLoadingDetail((prev) => ({ ...prev, [pluginName]: false }))
    }
  }

  const toggleExpand = async (pluginName: string) => {
    setSelected(selected === pluginName ? '' : pluginName)
    if (selected !== pluginName) await ensureDetail(pluginName)
  }

  const handleFullSetClick = async (e: React.MouseEvent, pluginName: string) => {
    e.stopPropagation()
    const request = ensureDetail(pluginName)
    onEquipFullSet(request)
    setSelected(pluginName)
  }

  const handleUnequipPluginClick = (e: React.MouseEvent, pluginName: string) => {
    e.stopPropagation()
    onUnequipPlugin(pluginName)
  }

  return (
    <>
      <div className="section sticky-controls">
        <div className="section-title">
          <span>{t("衣柜索引")}</span>
          <span className="part-row-meta">
            {catalogStatus?.ready
              ? t(`${catalogStatus.outfitPluginCount} 服装包 / ${catalogStatus.totalArmors} 件`, `${catalogStatus.outfitPluginCount} packs / ${catalogStatus.totalArmors} items`)
              : t("扫描中...")}
          </span>
        </div>
        <CatalogSearch scope={scope} onScope={setScope} query={query} onQuery={setQuery} armor />
        <div className="wardrobe-filter-bar">
          <div className="filter-pills-2">
            <button
              type="button"
              className={`pill-btn${filter === 'clothing' ? ' active' : ''}`}
              onClick={() => setFilter('clothing')}
            >
              {t("服装 Mod")}
            </button>
            <button
              type="button"
              className={`pill-btn${filter === 'all' ? ' active' : ''}`}
              onClick={() => setFilter('all')}
            >
              {t("全部插件")}
            </button>
          </div>

        </div>

        {!loadingList && plugins.length > 0 && (
          <div className="pager-compact">
            <span className="pager-info">
              {t("第")} {safePage}/{totalPages} {t("页 ·")} {plugins.length} {t("个")}
            </span>
            <div className="pager-btns">
              <button
                type="button"
                className="btn-xs secondary"
                disabled={safePage <= 1}
                onClick={() => goToPage(safePage - 1)}
              >
                ‹
              </button>
              <button
                type="button"
                className="btn-xs secondary"
                disabled={safePage >= totalPages}
                onClick={() => goToPage(safePage + 1)}
              >
                ›
              </button>
              <select
                className="pager-size-select"
                value={pageSize}
                onChange={(e) => setPageSize(Number(e.target.value))}
                title={t("每页显示数量")}
              >
                {PAGE_SIZE_OPTIONS.map((sz) => (
                  <option key={sz} value={sz}>
                    {sz}{t("/页")}
                  </option>
                ))}
              </select>
            </div>
          </div>
        )}
      </div>

      {listError && (
        <div className="pill error" style={{ maxWidth: '100%' }}>
          {listError}
        </div>
      )}

      <div ref={listTopRef} />

      {loadingList ? (
        <div className="muted-note">{t("正在读取整合包插件...")}</div>
      ) : (
        <div className="plugin-list">
          {pagedPlugins.map((pl) => {
            const isOpen = selected === pl.pluginName
            const detail = detailsCache[pl.pluginName]
            const isLoadingD = Boolean(loadingDetail[pl.pluginName])
            const wornCount = wornCountByPlugin[pl.pluginName] ?? 0
            return (
              <div key={pl.pluginName} className={`plugin-card${isOpen ? ' current' : ''}${wornCount > 0 ? ' has-worn' : ''}`}>
                <div className="plugin-header" onClick={() => toggleExpand(pl.pluginName)}>
                  <div className="plugin-meta" role="button" tabIndex={0} aria-expanded={isOpen}
                    onKeyDown={e => { if (e.key === 'Enter') void toggleExpand(pl.pluginName) }}>
                    <div className="plugin-mod-row">
                      <span className="plugin-mod" title={pl.modName}>
                        {isOpen ? '◆ ' : '▸ '}
                        {pl.modName}
                      </span>
                      {wornCount > 0 && <span className="worn-count-badge">{t("已穿")} {wornCount}</span>}
                    </div>
                    <div className="plugin-esp" title={pl.pluginName}>
                      {pl.pluginName} · {pl.groupCount} {t("款 /")} {pl.variantCount} {t("件")}
                    </div>
                  </div>
                  <div className="plugin-header-actions">
                    {wornCount > 0 && (
                      <button
                        type="button"
                        className="btn-xs danger"
                        onClick={(e) => handleUnequipPluginClick(e, pl.pluginName)}
                      >
                        {t("脱本套")}
                      </button>
                    )}
                    {pl.defaultSetFormKeys.length > 0 && (
                      <button type="button" className="btn-xs" onClick={(e) => handleFullSetClick(e, pl.pluginName)}>
                        {t("穿整套")}
                      </button>
                    )}
                  </div>
                </div>

                {isOpen && (
                  <Details title={pl.modName} subtitle={pl.pluginName} close={() => setSelected('')}>
                  <div className="plugin-items">
                    {!detail && !isLoadingD ? <div className="muted-note">{listError}</div> : !detail ? (
                      <div className="muted-note">{t("加载款式列表...")}</div>
                    ) : (
                      detail.groups.map((grp) => {
                        const wornVariant = grp.variants.find((v) => Boolean(equipped[v.formKey]))
                        const activeVariant = wornVariant ?? grp.variants[0]
                        return (
                          <div key={grp.groupId} className={`armor-group${wornVariant ? ' worn' : ''}`}>
                            <div className="armor-group-top">
                              <span className="armor-name" title={grp.baseName}>
                                {grp.baseName}
                              </span>
                              <div className="armor-actions">
                                <span className="slot-tag">{t(grp.slotLabels[0] || "其他")}</span>
                                {wornVariant ? (
                                  <button
                                    type="button"
                                    className="btn-xs danger"
                                    onClick={() => onUnequip(wornVariant.formKey)}
                                  >
                                    {t("脱下")}
                                  </button>
                                ) : (
                                  <button
                                    type="button"
                                    className="btn-xs"
                                    onClick={() => onEquipVariant(pl.pluginName, grp, activeVariant)}
                                  >
                                    {t("穿上")}
                                  </button>
                                )}
                              </div>
                            </div>
                            {grp.variants.length > 1 && (
                              <select
                                value={activeVariant.formKey}
                                onChange={(e) => {
                                  const picked = grp.variants.find((v) => v.formKey === e.target.value)
                                  if (picked) onEquipVariant(pl.pluginName, grp, picked)
                                }}
                              >
                                {grp.variants.map((v) => (
                                  <option key={v.formKey} value={v.formKey}>
                                    {v.variantLabel || v.name}
                                    {v.hasTxstOverrides ? ' (TXST)' : ''}
                                  </option>
                                ))}
                              </select>
                            )}
                          </div>
                        )
                      })
                    )}
                  </div>
                  </Details>
                )}
              </div>
            )
          })}

          {plugins.length === 0 && <div className="muted-note">{t("没有找到匹配的服装插件")}</div>}

          {plugins.length > 0 && (
            <div className="pager-bar">
              <div className="pager-info">
                {t("第")} {safePage} / {totalPages} {t("页 · 共")} {plugins.length} {t("个插件")}
              </div>
              <div className="pager-btns">
                <button type="button" className="btn-xs secondary" disabled={safePage <= 1} onClick={() => goToPage(1)}>
                  {t("首页")}
                </button>
                <button
                  type="button"
                  className="btn-xs secondary"
                  disabled={safePage <= 1}
                  onClick={() => goToPage(safePage - 1)}
                >
                  {t("上一页")}
                </button>
                <button
                  type="button"
                  className="btn-xs secondary"
                  disabled={safePage >= totalPages}
                  onClick={() => goToPage(safePage + 1)}
                >
                  {t("下一页")}
                </button>
                <button
                  type="button"
                  className="btn-xs secondary"
                  disabled={safePage >= totalPages}
                  onClick={() => goToPage(totalPages)}
                >
                  {t("末页")}
                </button>
              </div>
            </div>
          )}
        </div>
      )}
    </>
  )
}
