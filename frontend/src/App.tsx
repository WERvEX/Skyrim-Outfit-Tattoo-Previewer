import { t, useLanguage, toggleLanguage } from './i18n'
import type { Quality } from './scene/Quality'
import { useCallback, useEffect, useMemo, useRef, useState } from 'react'
import {
  renewAssetVersion,
  fetchArmorMeshPacket,
  fetchBaseCharacter,
  fetchFacePresets,
  fetchMeshPacket,
  fetchPresets,
  fetchStatus,
  switchProfile,
  type ArmorItemGroup,
  type ArmorPluginDetail,
  type ArmorVariantInfo,
  type CharacterPartInfo,
  type FacePresetSummary,
  type HairOptionInfo,
  type PresetSummary,
  type StatusResponse,
  type TattooItemInfo,
} from './api/client'
import { parseBinaryMeshPacket } from './scene/BinaryMeshParser'
import {
  type BackgroundTheme,
  type CameraPreset,
  type LightingMode,
  type PartLoadStats,
  SkyrimViewer,
  type TattooLayer,
} from './scene/SkyrimViewer'
import { Viewport3D } from './components/Viewport3D'
import { WardrobePanel, type EquippedArmorItem } from './components/WardrobePanel'
import { TattooPanel } from './components/TattooPanel'
import { RightInspectorPanel } from './components/RightInspectorPanel'
import { SetupWizardModal } from './components/SetupWizardModal'

const FACE_REPLACED_IDS = new Set(['head', 'eyes', 'mouth', 'brows'])
const SLOT_BODY_BIT = 1 << 2   // 32
const SLOT_HANDS_BIT = 1 << 3  // 33
const SLOT_FEET_BIT = 1 << 7   // 37
const WORLD_SCALE = 0.015

export default function App() {
  const language = useLanguage()
  const viewerRef = useRef<SkyrimViewer | null>(null)
  const loadAbortRef = useRef<AbortController | null>(null)
  const faceAbortRef = useRef<AbortController | null>(null)
  const outfitIntent = useRef(0)
  const armorLoads = useRef(new Map<string, AbortController>())
  const metadataRequest = useRef(0)
  const initialCameraDoneRef = useRef(false)
  const dragStartRef = useRef<{ x: number; width: number } | null>(null)

  const [activeTab, setActiveTab] = useState<'wardrobe' | 'tattoo'>('wardrobe')
  const [sidebarWidth, setSidebarWidth] = useState(340)
  const [sidebarCollapsed, setSidebarCollapsed] = useState(false)
  const [rightPanelCollapsed, setRightPanelCollapsed] = useState(false)

  const [quality, setQuality] = useState<Quality>('balanced')
  const [viewerReady, setViewerReady] = useState(false)
  const [status, setStatus] = useState<StatusResponse | null>(null)
  const [presets, setPresets] = useState<PresetSummary[]>([])
  const [facePresets, setFacePresets] = useState<FacePresetSummary[]>([])
  const [parts, setParts] = useState<CharacterPartInfo[]>([])
  const [hairOptions, setHairOptions] = useState<HairOptionInfo[]>([])

  const [selectedPreset, setSelectedPreset] = useState('')
  const [selectedFaceId, setSelectedFaceId] = useState('')
  const [showPresetHair, setShowPresetHair] = useState(true)
  const [overrideHair, setOverrideHair] = useState(false)
  const [applyFaceTintMask, setApplyFaceTintMask] = useState(true)

  const [weight, setWeight] = useState(100)
  const [debouncedWeight, setDebouncedWeight] = useState(100)
  const [selectedHairPath, setSelectedHairPath] = useState('')
  const [hairTint, setHairTint] = useState('#ffffff')
  const [faceSkinBrightness, setFaceSkinBrightness] = useState(1.12)
  const [bodySkinBrightness, setBodySkinBrightness] = useState(1.0)
  const [visibility, setVisibility] = useState<Record<string, boolean>>({})
  const [setupOpen, setSetupOpen] = useState(false)
  const [switchingProfile, setSwitchingProfile] = useState(false)
  const [catalogEpoch, setCatalogEpoch] = useState(0)

  // Studio lighting & environment controls (moved into Viewport HUD)
  const [lightingMode, setLightingMode] = useState<LightingMode>('studio')
  const [lightAzimuth, setLightAzimuth] = useState(0)
  const [exposure, setExposure] = useState(1.02)
  const [envIntensity, setEnvIntensity] = useState(0.72)
  const [bgTheme, setBgTheme] = useState<BackgroundTheme>('dark')
  const [shadowsEnabled, setShadowsEnabled] = useState(true)
  const [gridVisible, setGridVisible] = useState(true)
  const [autoRotate, setAutoRotate] = useState(false)
  const [wireframe, setWireframe] = useState(false)

  const [loadingLabel, setLoadingLabel] = useState<string | null>(t("正在连接后端..."))
  const [errorMessage, setErrorMessage] = useState<string | null>(null)
  const [partStats, setPartStats] = useState<Record<string, PartLoadStats>>({})
  const [lastLoadMs, setLastLoadMs] = useState(0)

  // M2 Wardrobe state
  const [equipped, setEquipped] = useState<Record<string, EquippedArmorItem>>({})
  const [slotMutex, setSlotMutex] = useState(true)
  const [hhLiftEnabled, setHhLiftEnabled] = useState(true)
  const equippedRef = useRef<Record<string, EquippedArmorItem>>({})
  equippedRef.current = equipped

  // M3 Tattoo state
  const [tattooLayers, setTattooLayers] = useState<TattooLayer[]>([])
  const tatUidRef = useRef(1)

  // Sidebar drag resize handlers
  useEffect(() => {
    const onMove = (e: MouseEvent) => {
      if (!dragStartRef.current) return
      const delta = e.clientX - dragStartRef.current.x
      const next = Math.max(300, Math.min(560, dragStartRef.current.width + delta))
      setSidebarWidth(next)
    }
    const onUp = () => {
      if (dragStartRef.current) {
        dragStartRef.current = null
        document.body.style.cursor = ''
        document.body.style.userSelect = ''
      }
    }
    window.addEventListener('mousemove', onMove)
    window.addEventListener('mouseup', onUp)
    return () => {
      window.removeEventListener('mousemove', onMove)
      window.removeEventListener('mouseup', onUp)
    }
  }, [])

  const startSidebarResize = (e: React.MouseEvent) => {
    e.preventDefault()
    dragStartRef.current = { x: e.clientX, width: sidebarWidth }
    document.body.style.cursor = 'col-resize'
    document.body.style.userSelect = 'none'
  }

  const activeFacePreset = useMemo(
    () => (selectedFaceId ? facePresets.find((f) => f.id === selectedFaceId) ?? null : null),
    [facePresets, selectedFaceId],
  )

  const occupiedSlotsMask = useMemo(() => {
    let mask = 0
    for (const item of Object.values(equipped)) {
      mask = (mask | item.slotsMask) >>> 0
    }
    return mask
  }, [equipped])

  const activeHhOffset = useMemo(() => {
    let best = 0
    for (const item of Object.values(equipped)) {
      if (item.hhOffset > best) best = item.hhOffset
    }
    return best
  }, [equipped])

  const isBasePartCovered = useCallback(
    (partId: string) => {
      if (partId === 'body') return (occupiedSlotsMask & SLOT_BODY_BIT) !== 0
      if (partId === 'hands') return (occupiedSlotsMask & SLOT_HANDS_BIT) !== 0
      if (partId === 'feet') return (occupiedSlotsMask & SLOT_FEET_BIT) !== 0
      return false
    },
    [occupiedSlotsMask],
  )

  useEffect(() => {
    if (viewerReady) viewerRef.current?.setQuality(quality)
  }, [viewerReady, quality])

  const handleViewerReady = useCallback((v: SkyrimViewer | null) => {
    viewerRef.current = v
    setViewerReady(v !== null)
    if (v) {
      v.setFaceSkinBrightness(faceSkinBrightness)
      v.setBodySkinBrightness(bodySkinBrightness)
    }
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [])

  useEffect(() => {
    const t = setTimeout(() => setDebouncedWeight(weight), 150)
    return () => clearTimeout(t)
  }, [weight])

  useEffect(() => {
    if (!viewerReady || !viewerRef.current) return
    viewerRef.current.setVerticalOffset(hhLiftEnabled ? activeHhOffset * WORLD_SCALE : 0)
  }, [viewerReady, activeHhOffset, hhLiftEnabled])

  useEffect(() => {
    if (!viewerReady || !viewerRef.current) return
    const t = requestAnimationFrame(() => {
      void viewerRef.current?.setTattooLayers(tattooLayers)
    })
    return () => cancelAnimationFrame(t)
  }, [viewerReady, tattooLayers])

  useEffect(() => {
    if (!viewerReady || !viewerRef.current) return
    for (const p of parts) {
      const covered = isBasePartCovered(p.id)
      const manual = visibility[p.id] ?? p.visibleByDefault
      viewerRef.current.setPartVisible(p.id, manual && !covered)
    }
  }, [viewerReady, parts, visibility, isBasePartCovered])

  const saveQueue = useRef(Promise.resolve())
  const remember = (change: { face?: string; body?: string; weight?: number }) => {
    if (!status) return
    const body = JSON.stringify({ root: status.mo2Root, profile: status.activeProfile,
      face: selectedFaceId, body: selectedPreset, weight, ...change })
    saveQueue.current = saveQueue.current.then(async () => {
      const response = await fetch('/api/selection', {
        method: 'POST', headers: { 'Content-Type': 'application/json' }, body, keepalive: true,
      })
      if (!response.ok) throw new Error(String(response.status))
    }).catch(() => setErrorMessage(t('无法保存预设', 'Could not save presets')))
  }

  const loadMetadata = useCallback(async () => {
    setErrorMessage(null)
    setLoadingLabel(t("正在检查配置与索引 MO2 资产..."))
    const request = ++metadataRequest.current
    const st = await fetchStatus()
    if (request !== metadataRequest.current) return
    setStatus(st)
    if (st.needsSetup) {
      setParts([])
      setPresets([])
      setFacePresets([])
      setHairOptions([])
      setSetupOpen(true)
      setLoadingLabel(null)
      return
    }

    const [pr, base, faces, saved] = await Promise.all([
      fetchPresets(),
      fetchBaseCharacter(),
      fetchFacePresets(),
      fetch('/api/selection').then(r => r.json()).catch(() => null),

    ])
    if (request !== metadataRequest.current) return
    setPresets(pr)
    setFacePresets(faces)
    setParts(base.parts)
    setHairOptions(base.hairOptions)
    const cached = saved?.root === st.mo2Root && saved?.profile === st.activeProfile ? saved : null
    setWeight(Number.isInteger(cached?.weight) && cached.weight >= 0 && cached.weight <= 100 ? cached.weight : 100)
    setSelectedPreset(cached?.body === '' || pr.some(p => p.id === cached?.body)
      ? cached.body : base.defaultPreset || st.defaultPreset || '')

    setSelectedFaceId(() => {
      if (cached?.face === '' || faces.some(f => f.id === cached?.face)) return cached.face
      const preferredName = (st.defaultPreset || '').toLowerCase()
      const preferred = preferredName ? faces.find((f) => f.id.toLowerCase() === preferredName) : faces[0]
      return preferred?.id ?? ''
    })

    const vis: Record<string, boolean> = {}
    for (const p of base.parts) vis[p.id] = p.visibleByDefault
    setVisibility((prev) => (Object.keys(prev).length === 0 ? vis : prev))

    const hairPart = base.parts.find((p) => p.isHair)
    setSelectedHairPath(hairPart?.meshPath || base.hairOptions[0]?.meshPath || '')
  }, [])

  useEffect(() => {
    loadMetadata().catch((err) => {
      setLoadingLabel(null)
      setErrorMessage(err instanceof Error ? err.message : String(err))
    })
  }, [loadMetadata])

  useEffect(() => {
    if (!viewerReady || !viewerRef.current || parts.length === 0) return

    loadAbortRef.current?.abort()
    const controller = new AbortController()
    loadAbortRef.current = controller

    const run = async () => {
      const t0 = performance.now()
      setErrorMessage(null)
      setLoadingLabel(t(`正在加载素体 (${selectedPreset || '零滑块'} / 体重 ${debouncedWeight})...`, `Loading body (${selectedPreset || 'Zeroed Sliders'} / weight ${debouncedWeight})...`))

      const usingFacePreset = Boolean(activeFacePreset)
      const activeParts = parts.map((p) =>
        p.isHair && selectedHairPath ? { ...p, meshPath: selectedHairPath } : p,
      )

      const statsUpdates: Record<string, PartLoadStats> = {}
      const errors: string[] = []

      await Promise.all(
        activeParts.map(async (part) => {
          const replacedByFace =
            usingFacePreset && (FACE_REPLACED_IDS.has(part.id) || (part.isHair && !overrideHair))
          const isVisible = !replacedByFace && !isBasePartCovered(part.id) && (visibility[part.id] ?? part.visibleByDefault)

          if (replacedByFace) {
            viewerRef.current?.removePart(part.id)
            return
          }

          try {
            const buf = await fetchMeshPacket(
              part.meshPath,
              selectedPreset,
              debouncedWeight,
              part.fallbackDiffusePath,
              part.tintHex,
              null,
              false,
              controller.signal,
            )
            if (controller.signal.aborted || !viewerRef.current) return
            const packet = parseBinaryMeshPacket(buf)
            const st = await viewerRef.current.setPartMesh(part.id, packet, {
              visible: isVisible,
              signal: controller.signal,
              isHair: part.isHair,
            })
            statsUpdates[part.id] = st
          } catch (err) {
            if (controller.signal.aborted) return
            errors.push(err instanceof Error ? err.message : String(err))
          }
        }),
      )

      if (controller.signal.aborted) return
      setPartStats((prev) => {
        const next: Record<string, PartLoadStats> = { ...prev }
        for (const k of Object.keys(next)) {
          if (!k.startsWith('outfit:') && k !== 'facePreset') delete next[k]
        }
        return { ...next, ...statsUpdates }
      })
      setLastLoadMs(Math.round(performance.now() - t0))
      setLoadingLabel(null)
      if (errors.length > 0) setErrorMessage(errors[0])

      if (!initialCameraDoneRef.current && viewerRef.current) {
        initialCameraDoneRef.current = true
        viewerRef.current.setCameraPreset('full')
      }
    }

    run()
    return () => controller.abort()
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [viewerReady, quality, parts, selectedPreset, debouncedWeight, selectedHairPath, activeFacePreset, overrideHair])

  useEffect(() => {
    if (!viewerReady || !viewerRef.current) return

    faceAbortRef.current?.abort()
    if (!activeFacePreset) {
      viewerRef.current.removePart('facePreset')
      setPartStats((prev) => {
        if (!prev.facePreset) return prev
        const next = { ...prev }
        delete next.facePreset
        return next
      })
      return
    }

    const controller = new AbortController()
    faceAbortRef.current = controller

    const runFace = async () => {
      try {
        setLoadingLabel(t(`正在加载捏脸数据 (${activeFacePreset.name})...`, `Loading face (${activeFacePreset.name})...`))
        setErrorMessage(null)
        const buf = await fetchMeshPacket(
          activeFacePreset.nifPath,
          '',
          debouncedWeight,
          'textures\\actors\\character\\female\\femalehead.dds',
          null,
          applyFaceTintMask ? (activeFacePreset.tintMaskPath ?? null) : null,
          !applyFaceTintMask,
          controller.signal,
        )
        if (controller.signal.aborted || !viewerRef.current) return
        const packet = parseBinaryMeshPacket(buf)
        const st = await viewerRef.current.setPartMesh('facePreset', packet, {
          visible: true,
          signal: controller.signal,
        })
        if (controller.signal.aborted) return
        setPartStats((prev) => ({ ...prev, facePreset: st }))
        setLoadingLabel(null)
      } catch (err) {
        if (controller.signal.aborted) return
        setLoadingLabel(null)
        setErrorMessage(err instanceof Error ? err.message : String(err))
      }
    }

    runFace()
    return () => controller.abort()
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [viewerReady, quality, activeFacePreset, applyFaceTintMask])

  useEffect(() => {
    if (!viewerReady || !viewerRef.current || !activeFacePreset) return
    viewerRef.current.setFacePresetHairVisible(overrideHair ? false : showPresetHair)
  }, [viewerReady, activeFacePreset, showPresetHair, overrideHair])

  const removeArmor = useCallback((fk: string) => {
    armorLoads.current.get(fk)?.abort()
    armorLoads.current.delete(fk)
    viewerRef.current?.removePart(`outfit:${fk}`)
  }, [])

  const cancelArmorLoads = useCallback(() => {
    outfitIntent.current++
    for (const controller of armorLoads.current.values()) controller.abort()
    armorLoads.current.clear()
  }, [])

  const loadArmorItems = useCallback(
    async (items: EquippedArmorItem[], presetId: string, w: number) => {
      const viewer = viewerRef.current
      if (!viewer) return
      await Promise.all(items.map(async ({ formKey }) => {
        armorLoads.current.get(formKey)?.abort()
        const controller = new AbortController()
        armorLoads.current.set(formKey, controller)
        const { signal } = controller
        try {
          const buf = await fetchArmorMeshPacket(formKey, presetId, w, signal)
          if (signal.aborted || viewerRef.current !== viewer) return
          const partId = `outfit:${formKey}`
          const st = await viewer.setPartMesh(partId, parseBinaryMeshPacket(buf), {
            visible: true, signal,
          })
          if (signal.aborted || viewerRef.current !== viewer) return
          setEquipped((prev) => prev[formKey]
            ? { ...prev, [formKey]: { ...prev[formKey], hhOffset: st.hhOffset } }
            : prev)
          setPartStats((prev) => ({ ...prev, [partId]: st }))
        } catch (err) {
          if (signal.aborted || viewerRef.current !== viewer) return
          setErrorMessage(err instanceof Error ? err.message : String(err))
          // A failed first load must not leave the underlying body hidden.
          removeArmor(formKey)
          setEquipped((prev) => {
            const next = { ...prev }
            delete next[formKey]
            return next
          })
          setPartStats((prev) => {
            const next = { ...prev }
            delete next[`outfit:${formKey}`]
            return next
          })
        } finally {
          if (armorLoads.current.get(formKey) === controller) armorLoads.current.delete(formKey)
        }
      }))
      if (!armorLoads.current.size) setLoadingLabel((prev) => prev && /^(正在穿戴|Equipping )/.test(prev) ? null : prev)
    },
    [removeArmor],
  )

  useEffect(() => {
    if (!viewerReady) return
    const items = Object.values(equippedRef.current)
    if (items.length) void loadArmorItems(items, selectedPreset, debouncedWeight)
    return cancelArmorLoads
  }, [viewerReady, quality, selectedPreset, debouncedWeight, loadArmorItems, cancelArmorLoads])

  const handleEquipVariant = useCallback(
    async (pluginName: string, group: ArmorItemGroup, variant: ArmorVariantInfo) => {
      outfitIntent.current++
      const next: Record<string, EquippedArmorItem> = { ...equippedRef.current }
      const toRemove: string[] = []

      for (const [fk, existing] of Object.entries(next)) {
        const sameGroup = existing.groupId === group.groupId
        const slotConflict =
          slotMutex && variant.slotsMask !== 0 && ((existing.slotsMask & variant.slotsMask) !== 0)
        if (sameGroup || slotConflict) {
          toRemove.push(fk)
          delete next[fk]
        }
      }

      const newItem: EquippedArmorItem = {
        formKey: variant.formKey,
        groupId: group.groupId,
        pluginName,
        name: variant.name,
        variantLabel: variant.variantLabel,
        slotsMask: variant.slotsMask,
        slotLabels: variant.slotLabels,
        hhOffset: 0,
      }
      next[variant.formKey] = newItem

      for (const fk of toRemove) removeArmor(fk)
      setPartStats((prev) => {
        const p = { ...prev }
        for (const fk of toRemove) delete p[`outfit:${fk}`]
        return p
      })
      setEquipped(next)

      setErrorMessage(null)
      setLoadingLabel(t(`正在穿戴 ${variant.name}...`, `Equipping ${variant.name}...`))
      await loadArmorItems([newItem], selectedPreset, debouncedWeight)
    },
    [slotMutex, removeArmor, loadArmorItems, selectedPreset, debouncedWeight],
  )

  const handleUnequip = useCallback((formKey: string) => {
    outfitIntent.current++
    removeArmor(formKey)
    setEquipped((prev) => {
      const next = { ...prev }
      delete next[formKey]
      return next
    })
    setPartStats((prev) => {
      const next = { ...prev }
      delete next[`outfit:${formKey}`]
      return next
    })
  }, [removeArmor])

  const handleUnequipPlugin = useCallback((pluginName: string) => {
    outfitIntent.current++
    const toRemove = Object.values(equippedRef.current)
      .filter((item) => item.pluginName === pluginName)
      .map((item) => item.formKey)
    if (toRemove.length === 0) return
    for (const fk of toRemove) removeArmor(fk)
    setEquipped((prev) => {
      const next = { ...prev }
      for (const fk of toRemove) delete next[fk]
      return next
    })
    setPartStats((prev) => {
      const next = { ...prev }
      for (const fk of toRemove) delete next[`outfit:${fk}`]
      return next
    })
  }, [removeArmor])

  const handleClearAll = useCallback(() => {
    cancelArmorLoads()
    viewerRef.current?.removePartsByPrefix('outfit:')
    setEquipped({})
    setPartStats((prev) => {
      const next = { ...prev }
      for (const k of Object.keys(next)) {
        if (k.startsWith('outfit:')) delete next[k]
      }
      return next
    })
  }, [cancelArmorLoads])

  const handleEquipFullSet = useCallback(
    async (request: Promise<ArmorPluginDetail | null>) => {
      // Plugin details may still be loading when the user clears or replaces a set.
      const intent = ++outfitIntent.current
      const detail = await request
      if (!detail || intent !== outfitIntent.current) return
      const defaultKeys = new Set(detail.defaultSetFormKeys)
      const itemsToWear: EquippedArmorItem[] = []
      let setMask = 0

      for (const grp of detail.groups) {
        const picked = grp.variants.find((v) => defaultKeys.has(v.formKey))
        if (!picked) continue
        itemsToWear.push({
          formKey: picked.formKey,
          groupId: grp.groupId,
          pluginName: detail.pluginName,
          name: picked.name,
          variantLabel: picked.variantLabel,
          slotsMask: picked.slotsMask,
          slotLabels: picked.slotLabels,
          hhOffset: 0,
        })
        setMask = (setMask | picked.slotsMask) >>> 0
      }
      if (itemsToWear.length === 0) return

      const next: Record<string, EquippedArmorItem> = {}
      const toRemove: string[] = []
      for (const [fk, existing] of Object.entries(equippedRef.current)) {
        const samePlugin = existing.pluginName === detail.pluginName
        const conflict = slotMutex && setMask !== 0 && ((existing.slotsMask & setMask) !== 0)
        if (samePlugin || conflict) {
          toRemove.push(fk)
        } else {
          next[fk] = existing
        }
      }
      for (const it of itemsToWear) next[it.formKey] = it

      for (const fk of toRemove) removeArmor(fk)
      setPartStats((prev) => {
        const p = { ...prev }
        for (const fk of toRemove) delete p[`outfit:${fk}`]
        return p
      })
      setEquipped(next)

      setErrorMessage(null)
      setLoadingLabel(t(`正在穿戴整套：${detail.modName} (${itemsToWear.length} 件)...`, `Equipping ${detail.modName} (${itemsToWear.length} items)...`))
      await loadArmorItems(itemsToWear, selectedPreset, debouncedWeight)
    },
    [slotMutex, removeArmor, loadArmorItems, selectedPreset, debouncedWeight],
  )

  const handleTogglePart = (partId: string) => {
    setVisibility((prev) => {
      const next = !(prev[partId] ?? true)
      viewerRef.current?.setPartVisible(partId, next && !isBasePartCovered(partId))
      return { ...prev, [partId]: next }
    })
  }

  const resetProfileAssets = useCallback(() => {
    metadataRequest.current++
    loadAbortRef.current?.abort()
    faceAbortRef.current?.abort()
    handleClearAll()
    renewAssetVersion()
    viewerRef.current?.resetAssets()
    setParts([])
    setFacePresets([])
    setTattooLayers([])
    setPartStats({})
    setVisibility({})
    setCatalogEpoch((n) => n + 1)
    initialCameraDoneRef.current = false
  }, [handleClearAll])

  const handleProfileChange = async (profile: string) => {
    if (switchingProfile) return
    setSwitchingProfile(true)
    try {
      setLoadingLabel(t(`正在切换 Profile: ${profile}...`, `Switching profile to ${profile}...`))
      setErrorMessage(null)
      await switchProfile(profile)
      resetProfileAssets()
      await loadMetadata()
    } catch (err) {
      setLoadingLabel(null)
      setErrorMessage(err instanceof Error ? err.message : String(err))
    } finally {
      setSwitchingProfile(false)
    }
  }

  const handleLightingChange = (mode: LightingMode) => {
    setLightingMode(mode)
    viewerRef.current?.setLightingMode(mode)
  }

  const handleLightAzimuthChange = (deg: number) => {
    setLightAzimuth(deg)
    viewerRef.current?.setLightAzimuth(deg)
  }

  const handleExposureChange = (val: number) => {
    setExposure(val)
    viewerRef.current?.setExposure(val)
  }

  const handleEnvIntensityChange = (val: number) => {
    setEnvIntensity(val)
    viewerRef.current?.setEnvIntensity(val)
  }

  const handleBgThemeChange = (theme: BackgroundTheme) => {
    setBgTheme(theme)
    viewerRef.current?.setBackgroundTheme(theme)
  }

  const handleShadowsEnabledChange = (val: boolean) => {
    setShadowsEnabled(val)
    viewerRef.current?.setShadowsEnabled(val)
  }

  const handleGridVisibleChange = (val: boolean) => {
    setGridVisible(val)
    viewerRef.current?.setGridVisible(val)
  }

  const handleAutoRotateChange = (val: boolean) => {
    setAutoRotate(val)
    viewerRef.current?.setAutoRotate(val)
  }

  const handleCameraPreset = (preset: CameraPreset) => {
    viewerRef.current?.setCameraPreset(preset)
  }

  const handleWireframeChange = (next: boolean) => {
    setWireframe(next)
    viewerRef.current?.setWireframe(next)
  }

  const handleHairTint = (hex: string) => {
    setHairTint(hex)
    viewerRef.current?.setHairTint(hex)
  }

  const handleFaceSkinBrightnessChange = (val: number) => {
    setFaceSkinBrightness(val)
    viewerRef.current?.setFaceSkinBrightness(val)
  }

  const handleBodySkinBrightnessChange = (val: number) => {
    setBodySkinBrightness(val)
    viewerRef.current?.setBodySkinBrightness(val)
  }

  const handleConfigApplied = useCallback(
    (nextStatus: StatusResponse) => {
      setStatus(nextStatus)
      setSetupOpen(false)
      resetProfileAssets()
      setSelectedFaceId('')
      setSelectedPreset('')
      void loadMetadata()
    },
    [resetProfileAssets, loadMetadata],
  )

  const handleAddOrToggleTattoo = useCallback((item: TattooItemInfo) => {
    setTattooLayers((prev) => {
      const existingIdx = prev.findIndex((l) => l.id === item.id)
      if (existingIdx >= 0) return prev.filter((_, i) => i !== existingIdx)
      const uid = `tat-${tatUidRef.current++}`
      const next: TattooLayer = {
        uid,
        id: item.id,
        name: item.name,
        area: item.area,
        texturePath: item.texturePath,
        color: item.defaultColorHex || '#ffffff',
        tintMode: 'multiply',
        opacity: 0.9,
        visible: true,
      }
      return [...prev, next]
    })
  }, [])

  const handleUpdateTattooLayer = useCallback((uid: string, patch: Partial<TattooLayer>) => {
    setTattooLayers((prev) => prev.map((l) => (l.uid === uid ? { ...l, ...patch } : l)))
  }, [])

  const handleMoveTattooLayer = useCallback((uid: string, dir: -1 | 1) => {
    setTattooLayers((prev) => {
      const idx = prev.findIndex((l) => l.uid === uid)
      const target = idx + dir
      if (idx < 0 || target < 0 || target >= prev.length) return prev
      const copy = [...prev]
      const [moved] = copy.splice(idx, 1)
      copy.splice(target, 0, moved)
      return copy
    })
  }, [])

  const handleRemoveTattooLayer = useCallback((uid: string) => {
    setTattooLayers((prev) => prev.filter((l) => l.uid !== uid))
  }, [])

  const handleClearTattoos = useCallback(() => {
    setTattooLayers([])
  }, [])

  const visibleBaseParts = useMemo(
    () =>
      parts.filter((p) => {
        if (!activeFacePreset) return true
        return !FACE_REPLACED_IDS.has(p.id) && !(p.isHair && !overrideHair)
      }),
    [parts, activeFacePreset, overrideHair],
  )

  const totals = useMemo(() => {
    let vertices = 0
    let triangles = 0
    let morphs = 0
    let minY = Infinity
    let maxY = -Infinity
    for (const s of Object.values(partStats)) {
      vertices += s.vertices
      triangles += s.triangles
      morphs += s.appliedMorphs
      if (Number.isFinite(s.boundsMin[1])) minY = Math.min(minY, s.boundsMin[1])
      if (Number.isFinite(s.boundsMax[1])) maxY = Math.max(maxY, s.boundsMax[1])
    }
    return {
      vertices,
      triangles,
      morphs,
      heightText: Number.isFinite(minY) && Number.isFinite(maxY) ? `${minY.toFixed(2)} ~ ${maxY.toFixed(2)}` : '-',
    }
  }, [partStats])

  const activeTattooIds = useMemo(() => new Set(tattooLayers.map((l) => l.id)), [tattooLayers])

  const summaryLabel = t(`${activeFacePreset?.name || '素体'} · ${selectedPreset || '零滑块'} (${weight})`, `${activeFacePreset?.name || 'Base'} · ${selectedPreset || 'Zeroed Sliders'} (${weight})`)

  return (
    <div className="app-shell">
      <div style={{ display: sidebarCollapsed ? 'none' : 'contents' }}>
          <aside className="sidebar" style={{ width: sidebarWidth, '--rail': sidebarWidth + 'px' } as React.CSSProperties}>
            <div className="sidebar-header">
              <div className="app-title">
                <span>{t("Skyrim 3D 预览器")}</span>
                <div style={{ display: 'flex', alignItems: 'center', gap: 5 }}>
                  <button type="button" className="language-btn" onClick={toggleLanguage}>
                    {language === 'zh' ? 'English' : '中文'}
                  </button>
                  <span className="badge-ro">{t("只读安全")}</span>
                  <button
                    type="button"
                    className="header-gear-btn"
                    disabled={switchingProfile}
                    title={t("路径与初始化设置")}
                    onClick={() => setSetupOpen(true)}
                  >
                    ⚙
                  </button>
                </div>
              </div>
              <div className="app-subtitle">
                <span>{status?.needsSetup ? t("待初始化") : status?.activeProfile || t("加载中")}</span>
                {status && !status.needsSetup && <span>· {status.activeModCount} Mod</span>}
                {status && !status.needsSetup && <span>· {status.bsaCount} BSA</span>}
              </div>
            </div>

            <div className="tabs tabs-2">
              <button
                className={`tab-btn${activeTab === 'wardrobe' ? ' active' : ''}`}
                type="button"
                onClick={() => setActiveTab('wardrobe')}
              >
                {t("服装衣柜")}{Object.keys(equipped).length > 0 ? ` (${Object.keys(equipped).length})` : ''}
              </button>
              <button
                className={`tab-btn${activeTab === 'tattoo' ? ' active' : ''}`}
                type="button"
                onClick={() => setActiveTab('tattoo')}
              >
                {t("纹身图鉴")}{tattooLayers.length > 0 ? ` (${tattooLayers.length})` : ''}
              </button>
            </div>

            <div className="sidebar-body" hidden={activeTab !== 'wardrobe'}>
                <WardrobePanel
                  key={`w-${catalogEpoch}`}
                  equipped={equipped}
                  onEquipVariant={handleEquipVariant}
                  onUnequip={handleUnequip}
                  onUnequipPlugin={handleUnequipPlugin}
                  onEquipFullSet={handleEquipFullSet}
                />
            </div>
            <div className="sidebar-body" hidden={activeTab !== 'tattoo'}>
                <TattooPanel
                  key={`t-${catalogEpoch}`}
                  activeLayerIds={activeTattooIds}
                  onAddOrToggle={handleAddOrToggleTattoo}
                />
            </div>
          </aside>
          <div className="sidebar-resizer" onMouseDown={startSidebarResize} title={t("拖动调整侧栏宽度")} />
      </div>

      <main style={{ flex: 1, height: '100%', minWidth: 0 }}>
        <Viewport3D
          onViewerReady={handleViewerReady}
          loadingLabel={loadingLabel}
          errorMessage={errorMessage}
          sidebarCollapsed={sidebarCollapsed}
          onToggleSidebar={() => setSidebarCollapsed((v) => !v)}
          rightPanelCollapsed={rightPanelCollapsed}
          onToggleRightPanel={() => setRightPanelCollapsed((v) => !v)}
          summaryLabel={summaryLabel}
          equippedCount={Object.keys(equipped).length}
          tattooCount={tattooLayers.length}
          activeHhOffset={hhLiftEnabled ? activeHhOffset : 0}
          onClearAllArmor={handleClearAll}
          onClearAllTattoos={handleClearTattoos}
          lightingMode={lightingMode}
          onLightingModeChange={handleLightingChange}
          lightAzimuth={lightAzimuth}
          onLightAzimuthChange={handleLightAzimuthChange}
          exposure={exposure}
          onExposureChange={handleExposureChange}
          envIntensity={envIntensity}
          onEnvIntensityChange={handleEnvIntensityChange}
          bgTheme={bgTheme}
          onBgThemeChange={handleBgThemeChange}
          shadowsEnabled={shadowsEnabled}
          onShadowsEnabledChange={handleShadowsEnabledChange}
          gridVisible={gridVisible}
          onGridVisibleChange={handleGridVisibleChange}
          autoRotate={autoRotate}
          onAutoRotateChange={handleAutoRotateChange}
          wireframe={wireframe}
          onWireframeChange={handleWireframeChange}
          onCameraPreset={handleCameraPreset}
        />
      </main>

      {!rightPanelCollapsed && (
        <RightInspectorPanel
          equipped={equipped}
          slotMutex={slotMutex}
          onSlotMutexChange={setSlotMutex}
          hhLiftEnabled={hhLiftEnabled}
          onHhLiftChange={setHhLiftEnabled}
          activeHhOffset={activeHhOffset}
          onUnequip={handleUnequip}
          onClearAllArmor={handleClearAll}
          tattooLayers={tattooLayers}
          onUpdateTattooLayer={handleUpdateTattooLayer}
          onMoveTattooLayer={handleMoveTattooLayer}
          onRemoveTattooLayer={handleRemoveTattooLayer}
          onClearAllTattoos={handleClearTattoos}
          status={status}
          onProfileChange={handleProfileChange}
          facePresets={facePresets}
          selectedFaceId={selectedFaceId}
          onSelectFaceId={value => { setSelectedFaceId(value); remember({ face: value }) }}
          activeFacePreset={activeFacePreset}
          showPresetHair={showPresetHair}
          onShowPresetHairChange={setShowPresetHair}
          overrideHair={overrideHair}
          onOverrideHairChange={setOverrideHair}
          applyFaceTintMask={applyFaceTintMask}
          onApplyFaceTintMaskChange={setApplyFaceTintMask}
          hairOptions={hairOptions}
          selectedHairPath={selectedHairPath}
          onSelectHairPath={setSelectedHairPath}
          hairTint={hairTint}
          onHairTintChange={handleHairTint}
          presets={presets}
          selectedPreset={selectedPreset}
          onSelectPreset={value => { setSelectedPreset(value); remember({ body: value }) }}
          weight={weight}
          onWeightChange={value => { setWeight(value); remember({ weight: value }) }}
          faceSkinBrightness={faceSkinBrightness}
          onFaceSkinBrightnessChange={handleFaceSkinBrightnessChange}
          bodySkinBrightness={bodySkinBrightness}
          onBodySkinBrightnessChange={handleBodySkinBrightnessChange}
          quality={quality}
          onQualityChange={setQuality}
          viewer={viewerRef.current}
          switchingProfile={switchingProfile}
          onReleaseTextures={() => viewerRef.current?.releaseUnusedTextures() ?? 0}
          onOpenSetup={() => setSetupOpen(true)}
          visibleBaseParts={visibleBaseParts}
          visibility={visibility}
          isBasePartCovered={isBasePartCovered}
          partStats={partStats}
          onTogglePart={handleTogglePart}
          totals={totals}
          lastLoadMs={lastLoadMs}
        />
      )}

      <SetupWizardModal
        open={setupOpen}
        required={Boolean(status?.needsSetup)}
        canBrowseFolder={Boolean(status?.canBrowseFolder)}
        initialMo2Root={status?.mo2Root || ''}
        initialGameDataDir={status?.gameDataDir || ''}
        initialProfile={status?.activeProfile || ''}
        initialPreset={status?.defaultPreset || ''}
        onClose={() => setSetupOpen(false)}
        onConfigured={handleConfigApplied}
      />
    </div>
  )
}
