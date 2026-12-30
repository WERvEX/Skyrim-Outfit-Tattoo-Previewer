import { t } from '../i18n'
import type { ReactNode } from 'react'

export function CatalogSearch({ scope, onScope, query, onQuery, armor = false }: {
  scope: string
  onScope: (value: string) => void
  query: string
  onQuery: (value: string) => void
  armor?: boolean
}) {
  return <div className="catalog-search">
    <select aria-label={t('搜索范围', 'Search in')} value={scope} onChange={e => onScope(e.target.value)}>
      <option value="all">{t('全部字段', 'All fields')}</option>
      <option value="mod">{t('Mod 名', 'Mod')}</option>
      <option value="tag">{armor ? t('标签 / 衣名', 'Slot / item') : t('标签 / 图名', 'Tag / name')}</option>
      {armor && <option value="plugin">ESP / ESL</option>}
    </select>
    <input type="search" placeholder={t('输入关键词…', 'Search…')} value={query} onChange={e => onQuery(e.target.value)} />
  </div>
}

export function Details({ title, subtitle, close, children }: {
  title: string
  subtitle: string
  close: () => void
  children: ReactNode
}) {
  return <section className="catalog-detail" aria-label={title} onKeyDown={e => {
    if (e.key === 'Escape') close()
  }}>
    <header>
      <div><strong>{title}</strong><small>{subtitle}</small></div>
      <button className="btn-xs secondary" aria-label={t('关闭', 'Close')} onClick={close}>✕</button>
    </header>
    <div className="detail-scroll">{children}</div>
  </section>
}
