import { t } from '../i18n'
export interface StatusResponse {
  needsSetup: boolean
  canBrowseFolder: boolean
  activeProfile: string
  availableProfiles: string[]
  activeModCount: number
  bsaCount: number
  defaultPreset: string
  presetCount: number
  defaultHairPath: string | null
  skeletonPath: string
  mo2Root: string
  gameDataDir: string
  cacheDir: string
  readOnlyMode: boolean
}

export interface ConfigInspectResponse {
  mo2Root: string
  mo2RootValid: boolean
  hasModOrganizerIni: boolean
  hasModsDir: boolean
  hasProfilesDir: boolean
  profiles: string[]
  detectedProfile: string
  detectedGameDataDir: string
  gameDataValid: boolean
  hasSkyrimEsm: boolean
  modCount: number
  message: string
}

export interface ConfigApplyRequest {
  mo2Root: string
  gameDataDir: string
  defaultProfile: string
  defaultPreset?: string
}

export interface PresetSummary {
  id: string
  name: string
  set: string
  sliderCount: number
  isDefault: boolean
}

export interface CharacterPartInfo {
  id: string
  label: string
  category: string
  meshPath: string
  visibleByDefault: boolean
  fallbackDiffusePath?: string | null
  tintHex?: string | null
  isHair?: boolean
}

export interface HairOptionInfo {
  name: string
  meshPath: string
  sourceMod: string
}

export interface BaseCharacterResponse {
  profile: string
  defaultPreset: string
  parts: CharacterPartInfo[]
  hairOptions: HairOptionInfo[]
}

export interface FacePresetSummary {
  id: string
  name: string
  sourceMod: string
  nifPath: string
  tintMaskPath?: string | null
  jslotWeight?: number | null
  hairColorHex?: string | null
}

export interface ArmorCatalogStatus {
  ready: boolean
  pluginCount: number
  outfitPluginCount: number
  totalArmors: number
  scanMs: number
  error?: string | null
}

export interface ArmorPluginSummary {
  pluginName: string
  modName: string
  isVanilla: boolean
  isClothingMod: boolean
  groupCount: number
  variantCount: number
  defaultSetFormKeys: string[]
}

export interface ArmorPluginListResponse {
  status: ArmorCatalogStatus
  plugins: ArmorPluginSummary[]
}

export interface ArmorVariantInfo {
  formKey: string
  name: string
  variantLabel: string
  slotsMask: number
  slotLabels: string[]
  hasTxstOverrides: boolean
}

export interface ArmorItemGroup {
  groupId: string
  baseName: string
  slotsMask: number
  slotLabels: string[]
  primaryMeshPath: string
  variants: ArmorVariantInfo[]
}

export interface ArmorPluginDetail {
  pluginName: string
  modName: string
  groups: ArmorItemGroup[]
  defaultSetFormKeys: string[]
}

export async function fetchArmorPlugins(filter: 'clothing' | 'all', query: string, scope: string): Promise<ArmorPluginListResponse> {
  const params = new URLSearchParams({ filter })
  params.set('scope', scope)
  if (query.trim()) params.set('q', query.trim())
  const res = await fetch(`/api/armors/plugins?${params.toString()}`)
  if (!res.ok) throw new Error(t(`HTTP ${res.status}: 获取服装列表失败`, `HTTP ${res.status}: Could not load outfits`))
  return res.json()
}

export async function fetchArmorPluginDetail(pluginName: string): Promise<ArmorPluginDetail> {
  const res = await fetch(`/api/armors/plugin/${encodeURIComponent(pluginName)}`)
  if (!res.ok) throw new Error(t(`HTTP ${res.status}: 获取插件详情失败 (${pluginName})`, `HTTP ${res.status}: Could not load plugin (${pluginName})`))
  return res.json()
}

export async function fetchArmorMeshPacket(
  formKey: string,
  preset: string,
  weight: number,
  signal?: AbortSignal,
): Promise<ArrayBuffer> {
  const params = new URLSearchParams({ weight: String(weight) })
  if (preset) params.set('preset', preset)
  const res = await fetch(`/api/armor/${encodeURIComponent(formKey)}/mesh?${params.toString()}`, { signal })
  if (!res.ok) {
    const text = await res.text().catch(() => '')
    throw new Error(t(`加载服装失败 (${res.status}): ${formKey} ${text.slice(0, 120)}`, `Outfit load failed (${res.status}): ${formKey} ${text.slice(0, 120)}`))
  }
  return res.arrayBuffer()
}

export type TattooArea = 'body' | 'face' | 'hands' | 'feet'

export interface TattooCatalogStatus {
  ready: boolean
  packCount: number
  totalItems: number
  slaveTatsCount: number
  raceMenuCount: number
  scanMs: number
  error?: string | null
}

export interface TattooPackSummary {
  id: string
  name: string
  source: 'slavetats' | 'racemenu'
  sourceMod: string
  itemCount: number
  areas: TattooArea[]
}

export interface TattooItemInfo {
  id: string
  name: string
  packId: string
  packName: string
  source: 'slavetats' | 'racemenu'
  sourceMod: string
  area: TattooArea
  texturePath: string
  defaultColorHex?: string | null
}

export interface TattooPackListResponse {
  status: TattooCatalogStatus
  packs: TattooPackSummary[]
}

export interface TattooItemListResponse {
  status: TattooCatalogStatus
  totalMatched: number
  page: number
  pageSize: number
  items: TattooItemInfo[]
}

export async function fetchTattooPacks(area: string, source: string, query: string, scope: string): Promise<TattooPackListResponse> {
  const params = new URLSearchParams()
  if (area && area !== 'all') params.set('area', area)
  if (source && source !== 'all') params.set('source', source)
  params.set('scope', scope)
  if (query.trim()) params.set('q', query.trim())
  const res = await fetch(`/api/tattoos/packs?${params.toString()}`)
  if (!res.ok) throw new Error(t(`HTTP ${res.status}: 获取纹身包失败`, `HTTP ${res.status}: Could not load tattoo packs`))
  return res.json()
}

export async function fetchTattooItems(
  packId: string,
  area: string,
  source: string,
  query: string,
  page: number,
  pageSize = 60,
  scope = 'all',
): Promise<TattooItemListResponse> {
  const params = new URLSearchParams({
    page: String(page),
    pageSize: String(pageSize),
  })
  if (packId) params.set('pack', packId)
  if (area && area !== 'all') params.set('area', area)
  if (source && source !== 'all') params.set('source', source)
  params.set('scope', scope)
  if (query.trim()) params.set('q', query.trim())
  const res = await fetch(`/api/tattoos/items?${params.toString()}`)
  if (!res.ok) throw new Error(t(`HTTP ${res.status}: 获取纹身列表失败`, `HTTP ${res.status}: Could not load tattoos`))
  return res.json()
}

// New namespace even when the new profile uses identical virtual paths.
let assetVersion = crypto.randomUUID()
export function renewAssetVersion() {
  assetVersion = crypto.randomUUID()
}

export function assetUrl(endpoint: string, params: URLSearchParams) {
  params.set('v', assetVersion)
  return endpoint + '?' + params.toString()
}

export function getTattooThumbUrl(texturePath: string, size = 192): string {
  const params = new URLSearchParams({ path: texturePath, size: String(size) })
  return assetUrl('/api/tattoo/thumb', params)
}

export async function fetchStatus(): Promise<StatusResponse> {
  const res = await fetch('/api/status')
  if (!res.ok) throw new Error(t(`HTTP ${res.status}: 获取状态失败`, `HTTP ${res.status}: Could not load status`))
  return res.json()
}

export async function inspectConfig(mo2Root: string, gameDataDir?: string): Promise<ConfigInspectResponse> {
  const res = await fetch('/api/config/inspect', {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ mo2Root, gameDataDir: gameDataDir || null }),
  })
  if (!res.ok) throw new Error(t(`HTTP ${res.status}: 检测目录失败`, `HTTP ${res.status}: Could not inspect paths`))
  return res.json()
}

export async function browseFolder(title?: string, initialPath?: string): Promise<{ supported: boolean; path: string | null }> {
  const res = await fetch('/api/config/browse', {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ title: title || null, initialPath: initialPath || null }),
  })
  if (!res.ok) return { supported: false, path: null }
  return res.json()
}

export async function applyConfig(payload: ConfigApplyRequest): Promise<StatusResponse> {
  const res = await fetch('/api/config/apply', {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify(payload),
  })
  if (!res.ok) {
    const err = await res.json().catch(() => ({ error: `HTTP ${res.status}` }))
    throw new Error(t(err.error || "").trim() || t("保存配置失败"))
  }
  return res.json()
}

export async function switchProfile(profile: string): Promise<void> {
  const res = await fetch('/api/profile', {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ profile }),
  })
  if (!res.ok) {
    const err = await res.json().catch(() => ({ error: `HTTP ${res.status}` }))
    throw new Error(t(err.error || "").trim() || t("切换 Profile 失败"))
  }
}

export async function fetchPresets(): Promise<PresetSummary[]> {
  const res = await fetch('/api/presets')
  if (!res.ok) throw new Error(t(`HTTP ${res.status}: 获取预设失败`, `HTTP ${res.status}: Could not load presets`))
  return res.json()
}

export async function fetchBaseCharacter(): Promise<BaseCharacterResponse> {
  const res = await fetch('/api/character/base')
  if (!res.ok) throw new Error(t(`HTTP ${res.status}: 获取素体列表失败`, `HTTP ${res.status}: Could not load body parts`))
  return res.json()
}

export async function fetchFacePresets(): Promise<FacePresetSummary[]> {
  const res = await fetch('/api/face-presets')
  if (!res.ok) throw new Error(t(`HTTP ${res.status}: 获取捏脸预设失败`, `HTTP ${res.status}: Could not load faces`))
  return res.json()
}

export async function fetchMeshPacket(
  meshPath: string,
  preset: string,
  weight: number,
  fallbackDiffuse?: string | null,
  tint?: string | null,
  fallbackTintMask?: string | null,
  disableTintMask?: boolean,
  signal?: AbortSignal,
): Promise<ArrayBuffer> {
  const params = new URLSearchParams({
    path: meshPath,
    weight: String(weight),
  })
  if (preset) params.set('preset', preset)
  if (fallbackDiffuse) params.set('fallbackDiffuse', fallbackDiffuse)
  if (tint) params.set('tint', tint)
  if (fallbackTintMask) params.set('fallbackTintMask', fallbackTintMask)
  if (disableTintMask) params.set('disableTintMask', 'true')

  const res = await fetch(`/api/mesh?${params.toString()}`, { signal })
  if (!res.ok) {
    const text = await res.text().catch(() => '')
    throw new Error(t(`加载模型失败 (${res.status}): ${meshPath} ${text.slice(0, 120)}`, `Mesh load failed (${res.status}): ${meshPath} ${text.slice(0, 120)}`))
  }
  return res.arrayBuffer()
}
