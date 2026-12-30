import { qualities, type Quality } from '../scene/Quality'
import { useEffect, useState } from 'react'
import type {
  CharacterPartInfo,
  FacePresetSummary,
  HairOptionInfo,
  PresetSummary,
  StatusResponse,
  TattooArea,
} from '../api/client'
import type { SkyrimViewer, PartLoadStats, TattooLayer } from '../scene/SkyrimViewer'
import type { EquippedArmorItem } from './WardrobePanel'

const AREA_LABEL: Record<TattooArea, string> = {
  body: '身体',
  face: '脸部',
  hands: '手部',
  feet: '脚部',
}

const TAT_SWATCHES = ['#ffffff', '#141418', '#b82535', '#d95f8e', '#7e4dc4', '#c9a23f', '#38a3b8']

const HAIR_SWATCHES = [
  { label: '原色', hex: '#ffffff' },
  { label: '黑', hex: '#28252b' },
  { label: '深棕', hex: '#4f3829' },
  { label: '亚麻', hex: '#a98560' },
  { label: '金', hex: '#d7b87d' },
  { label: '银白', hex: '#d8dce6' },
  { label: '绯红', hex: '#8e2d39' },
]

interface RightInspectorPanelProps {
  // Loadout tab
  equipped: Record<string, EquippedArmorItem>
  slotMutex: boolean
  onSlotMutexChange: (v: boolean) => void
  hhLiftEnabled: boolean
  onHhLiftChange: (v: boolean) => void
  activeHhOffset: number
  onUnequip: (formKey: string) => void
  onClearAllArmor: () => void

  tattooLayers: TattooLayer[]
  onUpdateTattooLayer: (uid: string, patch: Partial<TattooLayer>) => void
  onMoveTattooLayer: (uid: string, dir: -1 | 1) => void
  onRemoveTattooLayer: (uid: string) => void
  onClearAllTattoos: () => void

  // Appearance tab
  status: StatusResponse | null
  onProfileChange: (profile: string) => void

  facePresets: FacePresetSummary[]
  selectedFaceId: string
  onSelectFaceId: (id: string) => void
  activeFacePreset: FacePresetSummary | null
  showPresetHair: boolean
  onShowPresetHairChange: (v: boolean) => void
  overrideHair: boolean
  onOverrideHairChange: (v: boolean) => void
  applyFaceTintMask: boolean
  onApplyFaceTintMaskChange: (v: boolean) => void
  hairOptions: HairOptionInfo[]
  selectedHairPath: string
  onSelectHairPath: (path: string) => void
  hairTint: string
  onHairTintChange: (hex: string) => void

  presets: PresetSummary[]
  selectedPreset: string
  onSelectPreset: (id: string) => void
  weight: number
  onWeightChange: (w: number) => void
  faceSkinBrightness: number
  onFaceSkinBrightnessChange: (val: number) => void
  bodySkinBrightness: number
  onBodySkinBrightnessChange: (val: number) => void
  quality: Quality
  onQualityChange: (quality: Quality) => void
  viewer: SkyrimViewer | null
  onOpenSetup: () => void
  onReleaseTextures: () => number
  switchingProfile: boolean

  visibleBaseParts: CharacterPartInfo[]
  visibility: Record<string, boolean>
  isBasePartCovered: (partId: string) => boolean
  partStats: Record<string, PartLoadStats>
  onTogglePart: (partId: string) => void

  totals: {
    vertices: number
    triangles: number
    morphs: number
    heightText: string
  }
  lastLoadMs: number
}

export function RightInspectorPanel({
  equipped,
  slotMutex,
  onSlotMutexChange,
  hhLiftEnabled,
  onHhLiftChange,
  activeHhOffset,
  onUnequip,
  onClearAllArmor,
  tattooLayers,
  onUpdateTattooLayer,
  onMoveTattooLayer,
  onRemoveTattooLayer,
  onClearAllTattoos,
  status,
  onProfileChange,
  facePresets,
  selectedFaceId,
  onSelectFaceId,
  activeFacePreset,
  showPresetHair,
  onShowPresetHairChange,
  overrideHair,
  onOverrideHairChange,
  applyFaceTintMask,
  onApplyFaceTintMaskChange,
  hairOptions,
  selectedHairPath,
  onSelectHairPath,
  hairTint,
  onHairTintChange,
  presets,
  selectedPreset,
  onSelectPreset,
  weight,
  onWeightChange,
  faceSkinBrightness,
  onFaceSkinBrightnessChange,
  bodySkinBrightness,
  onBodySkinBrightnessChange,
  quality, onQualityChange, viewer,
  onOpenSetup,
  onReleaseTextures,
  switchingProfile,
  visibleBaseParts,
  visibility,
  isBasePartCovered,
  partStats,
  onTogglePart,
  totals,
  lastLoadMs,
}: RightInspectorPanelProps) {
  const [showStats, setShowStats] = useState(false)
  const [released, setReleased] = useState<number | null>(null)
  const [rightTab, setRightTab] = useState<'loadout' | 'appearance' | 'settings'>('loadout')
  const equippedList = Object.values(equipped)

  return (
    <aside className="sidebar-right">
      {/* Always-visible quick clear strip */}
      <div className="right-quick-bar">
        <span className="right-quick-counts">
          {equippedList.length} 衣 · {tattooLayers.length} 纹
        </span>
        <div className="right-quick-actions">
          <button
            type="button"
            className="btn-xs danger"
            disabled={equippedList.length === 0}
            onClick={onClearAllArmor}
          >
            清空服装
          </button>
          <button
            type="button"
            className="btn-xs danger"
            disabled={tattooLayers.length === 0}
            onClick={onClearAllTattoos}
          >
            清空纹身
          </button>
        </div>
      </div>

      <div className="tabs">
        <button
          type="button"
          className={`tab-btn${rightTab === 'loadout' ? ' active' : ''}`}
          onClick={() => setRightTab('loadout')}
        >
          当前装配
        </button>
        <button
          type="button"
          className={`tab-btn${rightTab === 'appearance' ? ' active' : ''}`}
          onClick={() => setRightTab('appearance')}
        >
          身形外观
        </button>
        <button
          type="button"
          className={`tab-btn${rightTab === 'settings' ? ' active' : ''}`}
          onClick={() => setRightTab('settings')}
        >
          设置
        </button>
      </div>

      <div key={rightTab} className="sidebar-right-body">
        {rightTab === 'loadout' ? (
          <>
            {/* Section 1: Equipped Outfit */}
            <div className="section inspector-section">
              <div className="section-title">
                <span>当前穿戴服装 ({equippedList.length})</span>
                <button
                  type="button"
                  className="btn-xs danger"
                  disabled={equippedList.length === 0}
                  onClick={onClearAllArmor}
                >
                  一键清空
                </button>
              </div>
              <div className="toggle-line">
                <span>槽位互斥 (BOD2)</span>
                <input type="checkbox" checked={slotMutex} onChange={(e) => onSlotMutexChange(e.target.checked)} />
              </div>
              <div className="toggle-line">
                <span>
                  高跟抬升 (HH/SDTA)
                  {activeHhOffset > 0 && hhLiftEnabled && (
                    <span className="hh-tag" style={{ marginLeft: 5 }}>
                      +{activeHhOffset.toFixed(1)}
                    </span>
                  )}
                </span>
                <input type="checkbox" checked={hhLiftEnabled} onChange={(e) => onHhLiftChange(e.target.checked)} />
              </div>

              {equippedList.length === 0 ? (
                <div className="muted-note" style={{ padding: '6px 0 2px' }}>
                  尚未穿戴服装，请在左侧衣柜点击“穿整套”或单件穿上
                </div>
              ) : (
                <div className="equipped-card-list">
                  {equippedList.map((item) => (
                    <div key={item.formKey} className="equipped-item-card">
                      <div className="equipped-item-meta">
                        <div className="equipped-item-top">
                          <span className="slot-tag">{item.slotLabels[0] || '其他'}</span>
                          <span className="equipped-chip-name" title={item.name}>
                            {item.name}
                          </span>
                        </div>
                        <div className="plugin-esp" title={item.pluginName}>
                          {item.pluginName}
                          {item.hhOffset > 0 ? ` · 高跟 +${item.hhOffset.toFixed(1)}` : ''}
                        </div>
                      </div>
                      <button type="button" className="btn-xs danger" onClick={() => onUnequip(item.formKey)}>
                        脱下
                      </button>
                    </div>
                  ))}
                </div>
              )}
            </div>

            {/* Section 2: Tattoo Layers */}
            <div className="section inspector-section">
              <div className="section-title">
                <span>当前叠加纹身 ({tattooLayers.length})</span>
                <button
                  type="button"
                  className="btn-xs danger"
                  disabled={tattooLayers.length === 0}
                  onClick={onClearAllTattoos}
                >
                  清空
                </button>
              </div>
              {tattooLayers.length === 0 ? (
                <div className="muted-note" style={{ padding: '6px 0 2px' }}>
                  尚未叠加纹身，切换左侧“纹身图鉴”点击缩略图即可叠加
                </div>
              ) : (
                <div className="tat-layer-list">
                  {tattooLayers.map((layer, idx) => (
                    <div key={layer.uid} className={`tat-layer-card${layer.visible ? '' : ' hidden-layer'}`}>
                      <div className="tat-layer-top">
                        <label className="part-row-left" style={{ minWidth: 0, cursor: 'pointer' }}>
                          <input
                            type="checkbox"
                            checked={layer.visible}
                            onChange={(e) => onUpdateTattooLayer(layer.uid, { visible: e.target.checked })}
                          />
                          <span className="slot-tag">{AREA_LABEL[layer.area]}</span>
                          <span className="equipped-chip-name" title={layer.name}>
                            {layer.name}
                          </span>
                        </label>
                        <div className="armor-actions">
                          <button
                            type="button"
                            className="icon-x"
                            title="上移图层"
                            disabled={idx === 0}
                            onClick={() => onMoveTattooLayer(layer.uid, -1)}
                          >
                            ↑
                          </button>
                          <button
                            type="button"
                            className="icon-x"
                            title="下移图层"
                            disabled={idx === tattooLayers.length - 1}
                            onClick={() => onMoveTattooLayer(layer.uid, 1)}
                          >
                            ↓
                          </button>
                          <button
                            type="button"
                            className="icon-x"
                            title="移除"
                            onClick={() => onRemoveTattooLayer(layer.uid)}
                          >
                            ×
                          </button>
                        </div>
                      </div>

                      <div className="tat-layer-controls">
                        <input
                          type="color"
                          className="tat-color-input"
                          value={layer.color}
                          title="自定义颜色"
                          onChange={(e) => onUpdateTattooLayer(layer.uid, { color: e.target.value })}
                        />
                        {TAT_SWATCHES.map((hex) => (
                          <button
                            key={hex}
                            type="button"
                            className={`tat-swatch-mini${layer.color.toLowerCase() === hex ? ' active' : ''}`}
                            style={{ background: hex }}
                            title={hex === '#ffffff' ? '原色' : hex}
                            onClick={() => onUpdateTattooLayer(layer.uid, { color: hex })}
                          />
                        ))}
                        <button
                          type="button"
                          className={`btn-xs${layer.tintMode === 'solid' ? '' : ' secondary'}`}
                          title="纯色可给纯黑纹身改色；叠色保留原有花纹明暗"
                          onClick={() =>
                            onUpdateTattooLayer(layer.uid, {
                              tintMode: layer.tintMode === 'multiply' ? 'solid' : 'multiply',
                            })
                          }
                        >
                          {layer.tintMode === 'solid' ? '纯色' : '叠色'}
                        </button>
                      </div>

                      <div className="field-label">
                        <span>透明度</span>
                        <span className="field-value">{Math.round(layer.opacity * 100)}%</span>
                      </div>
                      <input
                        type="range"
                        min={5}
                        max={100}
                        step={1}
                        value={Math.round(layer.opacity * 100)}
                        onChange={(e) => onUpdateTattooLayer(layer.uid, { opacity: Number(e.target.value) / 100 })}
                      />
                    </div>
                  ))}
                </div>
              )}
            </div>
          </>
        ) : rightTab === 'appearance' ? (
          <>
            {/* Face preset & hair */}
            <div className="section inspector-section">
              <div className="section-title">
                <span>捏脸与发型</span>
                <span className="part-row-meta">{facePresets.length} 个预设</span>
              </div>
              <select value={selectedFaceId} onChange={(e) => onSelectFaceId(e.target.value)}>
                <option value="">(默认素体头模)</option>
                {facePresets.map((f) => (
                  <option key={f.id} value={f.id}>
                    {f.name} ({f.sourceMod}){f.tintMaskPath ? ' ·含妆容' : ''}
                  </option>
                ))}
              </select>

              {activeFacePreset && (
                <div className="inspector-subtoggles">
                  <label className="toggle-line">
                    <span>显示预设自带发型</span>
                    <input
                      type="checkbox"
                      checked={showPresetHair}
                      disabled={overrideHair}
                      onChange={(e) => onShowPresetHairChange(e.target.checked)}
                    />
                  </label>
                  <label className="toggle-line">
                    <span>使用自定义发型覆盖</span>
                    <input
                      type="checkbox"
                      checked={overrideHair}
                      onChange={(e) => onOverrideHairChange(e.target.checked)}
                    />
                  </label>
                  <label className="toggle-line">
                    <span>应用捏脸妆容 (TintMask)</span>
                    <input
                      type="checkbox"
                      checked={applyFaceTintMask}
                      onChange={(e) => onApplyFaceTintMaskChange(e.target.checked)}
                    />
                  </label>
                  {activeFacePreset.jslotWeight != null && (
                    <button
                      type="button"
                      className="btn"
                      onClick={() => onWeightChange(Math.round(activeFacePreset.jslotWeight!))}
                    >
                      同步捏脸体重 ({Math.round(activeFacePreset.jslotWeight)})
                    </button>
                  )}
                </div>
              )}

              {hairOptions.length > 0 && (
                <>
                  {(!activeFacePreset || overrideHair) && (
                    <>
                      <div className="field-label">
                        <span>自定义发型</span>
                        <span className="part-row-meta">{hairOptions.length} 款</span>
                      </div>
                      <select value={selectedHairPath} onChange={(e) => onSelectHairPath(e.target.value)}>
                        {hairOptions.map((h) => (
                          <option key={h.meshPath} value={h.meshPath}>
                            {h.name} ({h.sourceMod})
                          </option>
                        ))}
                      </select>
                    </>
                  )}
                  <div className="field-label">
                    <span>发色染色</span>
                  </div>
                  <div className="swatch-row">
                    {HAIR_SWATCHES.map((sw) => (
                      <button
                        key={sw.hex}
                        type="button"
                        className={`swatch${hairTint === sw.hex ? ' active' : ''}`}
                        style={{ background: sw.hex }}
                        title={sw.label}
                        onClick={() => onHairTintChange(sw.hex)}
                      />
                    ))}
                  </div>
                </>
              )}
            </div>

            {/* BodySlide & skin brightness */}
            <div className="section inspector-section">
              <div className="section-title">
                <span>BodySlide 身形与肤色</span>
                <span className="part-row-meta">{presets.length} 套</span>
              </div>
              <select value={selectedPreset} onChange={(e) => onSelectPreset(e.target.value)}>
                <option value="">(零滑块 / Zeroed Sliders)</option>
                {presets.map((p) => (
                  <option key={p.id} value={p.id}>
                    {p.name}
                    {p.isDefault ? ' ★默认' : ''} ({p.sliderCount})
                  </option>
                ))}
              </select>

              <div className="field-label">
                <span>体重 Weight</span>
                <span className="field-value">{weight}</span>
              </div>
              <input
                type="range"
                min={0}
                max={100}
                step={1}
                value={weight}
                onChange={(e) => onWeightChange(Number(e.target.value))}
              />

              <div className="field-label">
                <span>面部肤色提亮</span>
                <span className="field-value" style={{ display: 'flex', gap: 6, alignItems: 'center' }}>
                  <span>{Math.round(faceSkinBrightness * 100)}%</span>
                  {Math.abs(faceSkinBrightness - 1.12) > 0.01 && (
                    <button
                      type="button"
                      className="btn-xs secondary"
                      style={{ padding: '1px 5px', fontSize: 10 }}
                      onClick={() => onFaceSkinBrightnessChange(1.12)}
                    >
                      重置
                    </button>
                  )}
                </span>
              </div>
              <input
                type="range"
                min={0.7}
                max={1.8}
                step={0.02}
                value={faceSkinBrightness}
                onChange={(e) => onFaceSkinBrightnessChange(Number(e.target.value))}
              />

              <div className="field-label">
                <span>身体肤色提亮</span>
                <span className="field-value" style={{ display: 'flex', gap: 6, alignItems: 'center' }}>
                  <span>{Math.round(bodySkinBrightness * 100)}%</span>
                  {Math.abs(bodySkinBrightness - 1.0) > 0.01 && (
                    <button
                      type="button"
                      className="btn-xs secondary"
                      style={{ padding: '1px 5px', fontSize: 10 }}
                      onClick={() => onBodySkinBrightnessChange(1.0)}
                    >
                      重置
                    </button>
                  )}
                </span>
              </div>
              <input
                type="range"
                min={0.7}
                max={1.8}
                step={0.02}
                value={bodySkinBrightness}
                onChange={(e) => onBodySkinBrightnessChange(Number(e.target.value))}
              />
            </div>

            {/* Base part visibility */}
            <div className="section inspector-section">
              <div className="section-title">素体部件显示</div>
              <div className="part-list">
                {visibleBaseParts.map((p) => {
                  const st = partStats[p.id]
                  const covered = isBasePartCovered(p.id)
                  return (
                    <label key={p.id} className="part-row">
                      <span className="part-row-left">
                        <input
                          type="checkbox"
                          checked={visibility[p.id] ?? p.visibleByDefault}
                          onChange={() => onTogglePart(p.id)}
                        />
                        <span>
                          {p.label}
                          {covered ? ' (已穿衣)' : ''}
                        </span>
                      </span>
                      <span className="part-row-meta">{st ? `${(st.triangles / 1000).toFixed(1)}k 面` : '—'}</span>
                    </label>
                  )
                })}
                {activeFacePreset && partStats.facePreset && (
                  <div className="part-row" style={{ cursor: 'default' }}>
                    <span className="part-row-left">
                      <span>捏脸头模 ({activeFacePreset.name})</span>
                    </span>
                    <span className="part-row-meta">{`${(partStats.facePreset.triangles / 1000).toFixed(1)}k 面`}</span>
                  </div>
                )}
              </div>
            </div>

          </>
        ) : (
          <>
            {/* MO2 profile */}
            <div className="section inspector-section">
              <div className="section-title">
                <span>MO2 配置 (Profile)</span>
              </div>
              <select
                value={status?.activeProfile || ''}
                onChange={(e) => onProfileChange(e.target.value)}
                disabled={switchingProfile || !status || status.needsSetup}
              >
                {(status?.availableProfiles || []).map((p) => (
                  <option key={p} value={p}>
                    {p}
                  </option>
                ))}
              </select>
              <button type="button" className="btn" disabled={switchingProfile} onClick={onOpenSetup}>
                配置路径与默认预设
              </button>
            </div>

            <section className="section inspector-section">
              <label className="section-title" htmlFor="render-quality">渲染画质</label>
              <select id="render-quality" value={quality}
                onChange={(e) => onQualityChange(e.target.value as Quality)}>
                {Object.entries(qualities).map(([key, q]) => (
                  <option key={key} value={key}>{q.label} · 贴图 {q.diffuse} / 阴影 {q.shadow}</option>
                ))}
              </select>
              <span className="diag-k" style={{ fontSize: 11 }}>
                法线 {qualities[quality].normal} · 像素比上限 {qualities[quality].pixelRatio}× · 切换后重载模型
              </span>
            </section>
            {/* Diagnostics (collapsible) */}
            <details className="section inspector-section diag-details" onToggle={(e) => setShowStats(e.currentTarget.open)}>
              <summary className="diag-summary">诊断信息</summary>
              <div className="diag-grid" style={{ marginTop: 8 }}>
                {showStats && viewer && <RenderStats viewer={viewer} />}
                <span className="diag-k">总顶点数</span>
                <span className="diag-v">{totals.vertices.toLocaleString()}</span>
                <span className="diag-k">总三角面</span>
                <span className="diag-v">{totals.triangles.toLocaleString()}</span>
                <span className="diag-k">生效 .tri 形变</span>
                <span className="diag-v">{totals.morphs}</span>
                <span className="diag-k">Y 范围 (缩放后)</span>
                <span className="diag-v">{totals.heightText}</span>
                <span className="diag-k">加载耗时</span>
                <span className="diag-v">{lastLoadMs > 0 ? `${lastLoadMs} ms` : '—'}</span>
              </div>
              <button type="button" className="btn" title="保留使用中的贴图和磁盘缓存"
                onClick={() => setReleased(onReleaseTextures())}>
                释放闲置贴图
              </button>
              {released !== null && <span className="diag-v" role="status">
                估算释放 {(released / 1024 ** 2).toFixed(1)} MiB
              </span>}
            </details>
          </>
        )}
      </div>
    </aside>
  )
}

function RenderStats({ viewer }: { viewer: SkyrimViewer }) {
  const [sample, setSample] = useState(() => ({ ...viewer.getDiagnostics(), fps: 0 }))
  useEffect(() => {
    let previous = viewer.getDiagnostics().frames
    let start = performance.now()
    const timer = window.setInterval(() => {
      const next = viewer.getDiagnostics()
      const now = performance.now()
      const delta = next.frames - previous
      setSample({ ...next, fps: delta ? Math.max(1, Math.round(delta * 1000 / (now - start))) : 0 })
      previous = next.frames
      start = now
    }, 1000)
    return () => window.clearInterval(timer)
  }, [viewer])
  return <>
    <span className="diag-k">实际渲染帧率</span>
    <span className="diag-v">{sample.fps ? `${sample.fps} FPS` : '静止 · 按需渲染'}</span>
    <span className="diag-k">上帧绘制调用</span><span className="diag-v">{sample.calls}</span>
    <span className="diag-k">阴影更新次数</span><span className="diag-v">{sample.shadowPasses}</span>
    <span className="diag-k">WebGL 纹理数</span><span className="diag-v">{sample.textures}</span>
    <span className="diag-k" title="模型贴图和纹身合成图的估算值，不含其他 GPU 资源">模型贴图估算</span>
    <span className="diag-v">{sample.textureMiB} MiB</span>
  </>
}
