import { t } from '../i18n'
import { useEffect, useRef, useState } from 'react'
import {
  type BackgroundTheme,
  type CameraPreset,
  type LightingMode,
  SkyrimViewer,
} from '../scene/SkyrimViewer'

interface Viewport3DProps {
  onViewerReady: (viewer: SkyrimViewer | null) => void
  loadingLabel: string | null
  errorMessage: string | null
  sidebarCollapsed: boolean
  onToggleSidebar: () => void
  rightPanelCollapsed: boolean
  onToggleRightPanel: () => void
  summaryLabel: string
  equippedCount: number
  tattooCount: number
  activeHhOffset: number
  onClearAllArmor: () => void
  onClearAllTattoos: () => void
  lightingMode: LightingMode
  onLightingModeChange: (mode: LightingMode) => void
  lightAzimuth: number
  onLightAzimuthChange: (deg: number) => void
  exposure: number
  onExposureChange: (val: number) => void
  envIntensity: number
  onEnvIntensityChange: (val: number) => void
  bgTheme: BackgroundTheme
  onBgThemeChange: (theme: BackgroundTheme) => void
  shadowsEnabled: boolean
  onShadowsEnabledChange: (val: boolean) => void
  gridVisible: boolean
  onGridVisibleChange: (val: boolean) => void
  autoRotate: boolean
  onAutoRotateChange: (val: boolean) => void
  wireframe: boolean
  onWireframeChange: (val: boolean) => void
  onCameraPreset: (preset: CameraPreset) => void
}

const LIGHT_MODES: { id: LightingMode; label: string }[] = [
  { id: 'studio', get label() { return t("棚拍柔光") } },
  { id: 'daylight', get label() { return t("清透日照") } },
  { id: 'rim', get label() { return t("戏剧轮廓") } },
  { id: 'flat', get label() { return t("纯平检视") } },
]

const BG_SWATCHES: { id: BackgroundTheme; label: string; color: string }[] = [
  { id: 'dark', get label() { return t("深邃暗灰") }, color: '#1a1e26' },
  { id: 'gray', get label() { return t("中性棚灰") }, color: '#454a54' },
  { id: 'warm', get label() { return t("暖调炭灰") }, color: '#3b332e' },
  { id: 'light', get label() { return t("浅灰影棚") }, color: '#cfd5df' },
]

export function Viewport3D({
  onViewerReady,
  loadingLabel,
  errorMessage,
  sidebarCollapsed,
  onToggleSidebar,
  rightPanelCollapsed,
  onToggleRightPanel,
  summaryLabel,
  equippedCount,
  tattooCount,
  activeHhOffset,
  onClearAllArmor,
  onClearAllTattoos,
  lightingMode,
  onLightingModeChange,
  lightAzimuth,
  onLightAzimuthChange,
  exposure,
  onExposureChange,
  envIntensity,
  onEnvIntensityChange,
  bgTheme,
  onBgThemeChange,
  shadowsEnabled,
  onShadowsEnabledChange,
  gridVisible,
  onGridVisibleChange,
  autoRotate,
  onAutoRotateChange,
  wireframe,
  onWireframeChange,
  onCameraPreset,
}: Viewport3DProps) {
  const containerRef = useRef<HTMLDivElement | null>(null)
  const viewerRef = useRef<SkyrimViewer | null>(null)
  const [ao, setAo] = useState(false)
  const [bloom, setBloom] = useState(false)
  const [lightOpen, setLightOpen] = useState(false)

  useEffect(() => {
    const el = containerRef.current
    if (!el) return
    const viewer = new SkyrimViewer(el)
    viewerRef.current = viewer
    onViewerReady(viewer)
    return () => {
      viewerRef.current = null
      onViewerReady(null)
      viewer.dispose()
    }
  }, [onViewerReady])

  useEffect(() => {
    viewerRef.current?.setStudioEffects(ao, bloom)
  }, [ao, bloom, onViewerReady])

  return (
    <div className="viewport-wrap" ref={containerRef}>
      {/* Sidebar collapse/expand buttons */}
      <button
        type="button"
        className="sidebar-toggle-fab"
        title={sidebarCollapsed ? t("展开左侧资源栏") : t("收起左侧资源栏")}
        onClick={onToggleSidebar}
      >
        {sidebarCollapsed ? '▶' : '◀'}
      </button>
      <button
        type="button"
        className="sidebar-toggle-fab-right"
        title={rightPanelCollapsed ? t("展开右侧控制面板") : t("收起右侧控制面板")}
        onClick={onToggleRightPanel}
      >
        {rightPanelCollapsed ? '◀' : '▶'}
      </button>

      {/* Top-left quick status summary */}
      <div className="hud-top-left">
        <div className="hud-chip">
          <span>{summaryLabel}</span>
          {activeHhOffset > 0 && <span className="hh-tag">{t("高跟 +")}{activeHhOffset.toFixed(1)}</span>}
          {equippedCount > 0 && (
            <>
              <span className="hud-sep">·</span>
              <span>{t("已穿")} {equippedCount} {t("件")}</span>
              {rightPanelCollapsed && (
                <button type="button" className="hud-mini-action" onClick={onClearAllArmor}>
                  {t("脱光")}
                </button>
              )}
            </>
          )}
          {tattooCount > 0 && (
            <>
              <span className="hud-sep">·</span>
              <span>{t("纹身")} {tattooCount} {t("层")}</span>
              {rightPanelCollapsed && (
                <button type="button" className="hud-mini-action" onClick={onClearAllTattoos}>
                  {t("清纹身")}
                </button>
              )}
            </>
          )}
        </div>
      </div>

      {/* Top-right loading/error notifications */}
      <div className="viewport-overlay">
        {loadingLabel && <div className="pill loading">{loadingLabel}</div>}
        {errorMessage && <div className="pill error">{errorMessage}</div>}
      </div>

      {/* Bottom-center floating studio dock */}
      <div className="hud-dock-wrap">
        {lightOpen && (
          <div className="hud-popover">
            <div className="popover-header">
              <span>{t("光照与环境反射")}</span>
              <button type="button" className="icon-x" onClick={() => setLightOpen(false)}>
                ×
              </button>
            </div>
            <div className="btn-grid-2">
              {LIGHT_MODES.map((m) => (
                <button
                  key={m.id}
                  type="button"
                  className={`btn${lightingMode === m.id ? ' active' : ''}`}
                  onClick={() => onLightingModeChange(m.id)}
                >
                  {m.label}
                </button>
              ))}
            </div>

            <div className="field-label">
              <span>{t("光源角度")}</span>
              <span className="field-value">{Math.round(lightAzimuth)}°</span>
            </div>
            <input
              type="range"
              min={0}
              max={360}
              step={1}
              value={lightAzimuth}
              onChange={(e) => onLightAzimuthChange(Number(e.target.value))}
            />

            <div className="field-label">
              <span>{t("画面曝光")}</span>
              <span className="field-value">{exposure.toFixed(2)}</span>
            </div>
            <input
              type="range"
              min={0.6}
              max={1.6}
              step={0.02}
              value={exposure}
              onChange={(e) => onExposureChange(Number(e.target.value))}
            />

            <div className="field-label">
              <span>{t("环境反射 (IBL)")}</span>
              <span className="field-value">{envIntensity.toFixed(2)}</span>
            </div>
            <input
              type="range"
              min={0}
              max={1.8}
              step={0.02}
              value={envIntensity}
              onChange={(e) => onEnvIntensityChange(Number(e.target.value))}
            />

            <div className="field-label">
              <span>{t("背景主题")}</span>
            </div>
            <div className="swatch-row">
              {BG_SWATCHES.map((s) => (
                <button
                  key={s.id}
                  type="button"
                  className={`swatch${bgTheme === s.id ? ' active' : ''}`}
                  style={{ background: s.color }}
                  title={s.label}
                  onClick={() => onBgThemeChange(s.id)}
                />
              ))}
            </div>

            <div className="popover-toggles">
              <label className="toggle-line" title={t("增强衣物接触处的阴影，线框模式下暂停")}>
                <span>{t("环境光遮蔽")}</span>
                <input type="checkbox" checked={ao} onChange={(e) => setAo(e.target.checked)} />
              </label>
              <label className="toggle-line" title={t("为发光材质和高亮区域添加柔光，线框模式下暂停")}>
                <span>{t("辉光")}</span>
                <input type="checkbox" checked={bloom} onChange={(e) => setBloom(e.target.checked)} />
              </label>
              <label className="toggle-line">
                <span>{t("地面阴影")}</span>
                <input
                  type="checkbox"
                  checked={shadowsEnabled}
                  onChange={(e) => onShadowsEnabledChange(e.target.checked)}
                />
              </label>
              <label className="toggle-line">
                <span>{t("地面网格")}</span>
                <input
                  type="checkbox"
                  checked={gridVisible}
                  onChange={(e) => onGridVisibleChange(e.target.checked)}
                />
              </label>
            </div>
          </div>
        )}

        <div className="hud-dock">
          <button type="button" className="dock-btn" onClick={() => onCameraPreset('full')}>
            {t("全身")}
          </button>
          <button type="button" className="dock-btn" onClick={() => onCameraPreset('upper')}>
            {t("半身")}
          </button>
          <button type="button" className="dock-btn" onClick={() => onCameraPreset('head')}>
            {t("特写")}
          </button>
          <button type="button" className="dock-btn" onClick={() => onCameraPreset('back')}>
            {t("背面")}
          </button>
          <span className="dock-divider" />
          <button
            type="button"
            className={`dock-btn${autoRotate ? ' active' : ''}`}
            onClick={() => onAutoRotateChange(!autoRotate)}
          >
            {t("旋转")}
          </button>
          <button
            type="button"
            className={`dock-btn${wireframe ? ' active' : ''}`}
            onClick={() => onWireframeChange(!wireframe)}
          >
            {t("线框")}
          </button>
          <span className="dock-divider" />
          <button
            type="button"
            className={`dock-btn${lightOpen ? ' active' : ''}`}
            onClick={() => setLightOpen((v) => !v)}
          >
            {t("灯光与环境")} {lightOpen ? '▴' : '▾'}
          </button>
        </div>
      </div>

      <div className="viewport-hint">{t("左键旋转 · 右键平移 · 滚轮缩放")}</div>
    </div>
  )
}
