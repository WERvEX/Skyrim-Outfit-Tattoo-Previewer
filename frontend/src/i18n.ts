import { useSyncExternalStore } from 'react'
import english from './en.json'

export function preferredLanguage(cookie: string, locale: string) {
  const saved = cookie.match(/(?:^|;\s*)skyrimPreviewLang=(en|zh)(?:;|$)/)?.[1]
  return saved ?? (/^zh\b/i.test(locale) ? 'zh' : 'en')
}

let language = typeof document === 'undefined' ? 'zh' : preferredLanguage(document.cookie, navigator.language)
const listeners = new Set<() => void>()

function subscribe(listener: () => void) {
  listeners.add(listener)
  return () => { listeners.delete(listener) }
}

export function useLanguage() {
  return useSyncExternalStore(subscribe, () => language)
}

function updateDocument() {
  document.documentElement.lang = language === 'zh' ? 'zh-CN' : 'en'
  document.title = language === 'zh' ? 'Skyrim 3D 服装与纹身预览器' : 'Skyrim Outfit & Tattoo Previewer'
}

if (typeof document !== 'undefined') updateDocument()

export function toggleLanguage() {
  language = language === 'zh' ? 'en' : 'zh'
  // WebView2 uses a different loopback port on each launch. Cookies span ports.
  document.cookie = `skyrimPreviewLang=${language}; Path=/; Max-Age=31536000; SameSite=Strict`
  updateDocument()
  listeners.forEach(listener => listener())
}

const translations = new Map(Object.entries(english))
export function t(source: string, translation?: string) {
  return language === 'zh' ? source : translation ?? translations.get(source) ?? source
}
