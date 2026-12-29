import { useCallback, useEffect, useState } from 'react'
import {
  applyConfig,
  browseFolder,
  inspectConfig,
  type ConfigInspectResponse,
  type StatusResponse,
} from '../api/client'

interface SetupWizardModalProps {
  open: boolean
  required: boolean
  canBrowseFolder: boolean
  initialMo2Root: string
  initialGameDataDir: string
  initialProfile: string
  initialPreset: string
  onClose: () => void
  onConfigured: (nextStatus: StatusResponse) => void
}

export function SetupWizardModal({
  open,
  required,
  canBrowseFolder,
  initialMo2Root,
  initialGameDataDir,
  initialProfile,
  initialPreset,
  onClose,
  onConfigured,
}: SetupWizardModalProps) {
  const [mo2Root, setMo2Root] = useState(initialMo2Root)
  const [gameDataDir, setGameDataDir] = useState(initialGameDataDir)
  const [profile, setProfile] = useState(initialProfile)
  const [defaultPreset, setDefaultPreset] = useState(initialPreset)

  const [inspecting, setInspecting] = useState(false)
  const [saving, setSaving] = useState(false)
  const [inspect, setInspect] = useState<ConfigInspectResponse | null>(null)
  const [error, setError] = useState<string | null>(null)

  useEffect(() => {
    if (!open) return
    setMo2Root(initialMo2Root)
    setGameDataDir(initialGameDataDir)
    setProfile(initialProfile)
    setDefaultPreset(initialPreset)
    setError(null)
    if (initialMo2Root.trim()) {
      void runInspect(initialMo2Root, initialGameDataDir)
    } else {
      setInspect(null)
    }
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [open, initialMo2Root, initialGameDataDir, initialProfile, initialPreset])

  const runInspect = useCallback(async (root: string, explicitDataDir?: string) => {
    const trimmed = root.trim()
    if (!trimmed) {
      setInspect(null)
      return
    }
    setInspecting(true)
    setError(null)
    try {
      const res = await inspectConfig(trimmed, explicitDataDir?.trim() || undefined)
      setInspect(res)
      if (!explicitDataDir?.trim() && res.detectedGameDataDir) {
        setGameDataDir(res.detectedGameDataDir)
      }
      if (res.profiles.length > 0) {
        setProfile((prev) =>
          prev && res.profiles.some((p) => p.toLowerCase() === prev.toLowerCase())
            ? prev
            : res.detectedProfile || res.profiles[0],
        )
      }
    } catch (err) {
      setError(err instanceof Error ? err.message : String(err))
    } finally {
      setInspecting(false)
    }
  }, [])

  if (!open) return null

  const handleBrowseMo2 = async () => {
    const res = await browseFolder('选择 Mod Organizer 2 (MO2) 根目录', mo2Root)
    if (res.path) {
      setMo2Root(res.path)
      setGameDataDir('')
      await runInspect(res.path, '')
    }
  }

  const handleBrowseData = async () => {
    const res = await browseFolder('选择上古卷轴 5 游戏 Data 目录（含 Skyrim.esm）', gameDataDir || mo2Root)
    if (res.path) {
      setGameDataDir(res.path)
      await runInspect(mo2Root, res.path)
    }
  }

  const handleSave = async () => {
    setError(null)
    setSaving(true)
    try {
      const next = await applyConfig({
        mo2Root: mo2Root.trim(),
        gameDataDir: gameDataDir.trim(),
        defaultProfile: profile.trim(),
        defaultPreset: defaultPreset.trim(),
      })
      onConfigured(next)
    } catch (err) {
      setError(err instanceof Error ? err.message : String(err))
    } finally {
      setSaving(false)
    }
  }

  const canSave = Boolean(inspect?.mo2RootValid && inspect?.gameDataValid && !saving && !inspecting)

  return (
    <div className="wizard-backdrop">
      <div className="wizard-modal" role="dialog" aria-modal="true" aria-label="初始化路径向导">
        <div className="wizard-header">
          <div>
            <div className="wizard-title">Skyrim 3D 预览器 · 初始化路径向导</div>
            <div className="wizard-subtitle">首次使用请选择你的 MO2 实例目录，程序将自动识别游戏路径与配置</div>
          </div>
          <span className="badge-ro">只读安全模式</span>
        </div>

        <div className="wizard-body">
          <div className="wizard-field">
            <label className="field-label">
              <span>MO2 根目录（包含 mods / profiles / ModOrganizer.ini）</span>
            </label>
            <div className="wizard-input-row">
              <input
                type="text"
                placeholder="例如 D:\MAOMAO V1RE"
                value={mo2Root}
                onChange={(e) => setMo2Root(e.target.value)}
                onBlur={() => void runInspect(mo2Root, gameDataDir)}
              />
              {canBrowseFolder && (
                <button type="button" className="btn" onClick={handleBrowseMo2}>
                  浏览...
                </button>
              )}
              <button
                type="button"
                className="btn"
                disabled={inspecting || !mo2Root.trim()}
                onClick={() => void runInspect(mo2Root, '')}
              >
                {inspecting ? '检测中...' : '检测路径'}
              </button>
            </div>
          </div>

          {inspect && (
            <div className={`wizard-status-box ${inspect.mo2RootValid && inspect.gameDataValid ? 'wizard-status-ok' : 'wizard-status-warn'}`}>
              <div className="wizard-status-msg">{inspect.message}</div>
              <div className="wizard-checks">
                <span className={inspect.hasModOrganizerIni ? 'chk-ok' : 'chk-muted'}>
                  {inspect.hasModOrganizerIni ? '✓' : '·'} ModOrganizer.ini
                </span>
                <span className={inspect.hasModsDir ? 'chk-ok' : 'chk-warn'}>
                  {inspect.hasModsDir ? '✓' : '×'} mods ({inspect.modCount})
                </span>
                <span className={inspect.hasProfilesDir && inspect.profiles.length > 0 ? 'chk-ok' : 'chk-warn'}>
                  {inspect.hasProfilesDir && inspect.profiles.length > 0 ? '✓' : '×'} profiles ({inspect.profiles.length})
                </span>
                <span className={inspect.hasSkyrimEsm ? 'chk-ok' : 'chk-warn'}>
                  {inspect.hasSkyrimEsm ? '✓' : '×'} Skyrim.esm
                </span>
              </div>
            </div>
          )}

          <div className="wizard-field">
            <label className="field-label">
              <span>游戏 Data 目录（自动识别，也可手动指定）</span>
            </label>
            <div className="wizard-input-row">
              <input
                type="text"
                placeholder="例如 D:\...\Skyrim Special Edition\Data"
                value={gameDataDir}
                onChange={(e) => setGameDataDir(e.target.value)}
                onBlur={() => {
                  if (mo2Root.trim()) void runInspect(mo2Root, gameDataDir)
                }}
              />
              {canBrowseFolder && (
                <button type="button" className="btn" onClick={handleBrowseData}>
                  浏览...
                </button>
              )}
            </div>
          </div>

          <div className="wizard-grid-2">
            <div className="wizard-field">
              <label className="field-label">
                <span>默认 MO2 配置 (Profile)</span>
              </label>
              <select
                value={profile}
                onChange={(e) => setProfile(e.target.value)}
                disabled={!inspect || inspect.profiles.length === 0}
              >
                {inspect && inspect.profiles.length > 0 ? (
                  inspect.profiles.map((p) => (
                    <option key={p} value={p}>
                      {p}
                      {p === inspect.detectedProfile ? ' (当前)' : ''}
                    </option>
                  ))
                ) : (
                  <option value="">请先选择有效 MO2 目录</option>
                )}
              </select>
            </div>

            <div className="wizard-field">
              <label className="field-label">
                <span>默认 BodySlide 预设名（可选）</span>
              </label>
              <input
                type="text"
                placeholder="留空自动选择首个预设（如 MAOMAO）"
                value={defaultPreset}
                onChange={(e) => setDefaultPreset(e.target.value)}
              />
            </div>
          </div>

          <div className="wizard-note">
            仅以只读方式读取 MO2 与游戏目录，绝不修改任何游戏文件；配置（user-config.json）与贴图缓存仅保存在程序本地目录，可随时在右侧栏「身形外观」中重新设置。
          </div>

          {error && (
            <div className="pill error" style={{ maxWidth: '100%' }}>
              {error}
            </div>
          )}
        </div>

        <div className="wizard-footer">
          {!required && (
            <button type="button" className="btn" disabled={saving} onClick={onClose}>
              取消
            </button>
          )}
          <button type="button" className="btn wizard-submit" disabled={!canSave} onClick={handleSave}>
            {saving ? '保存并加载中...' : '保存配置并进入预览'}
          </button>
        </div>
      </div>
    </div>
  )
}
