import { t, toggleLanguage } from '../i18n'
import { useCallback, useEffect, useRef, useState } from 'react'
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

  const revision = useRef(0)
  const timer = useRef<number | undefined>(undefined)

  const runInspect = useCallback(async (root: string, explicitDataDir?: string) => {
    window.clearTimeout(timer.current)
    const id = ++revision.current
    setInspect(null)
    setInspecting(false)
    const trimmed = root.trim()
    if (!trimmed) {
      setInspect(null)
      return
    }
    setInspecting(true)
    setError(null)
    try {
      const res = await inspectConfig(trimmed, explicitDataDir?.trim() || undefined)
      if (id !== revision.current) return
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
      if (id !== revision.current) return
      setError(err instanceof Error ? err.message : String(err))
    } finally {
      if (id === revision.current) setInspecting(false)
    }
  }, [])

  useEffect(() => {
    if (!open) return
    setMo2Root(initialMo2Root)
    setGameDataDir(initialGameDataDir)
    setProfile(initialProfile)
    setDefaultPreset(initialPreset)
    setError(null)
    void runInspect(initialMo2Root, initialGameDataDir)
    return () => {
      revision.current++
      window.clearTimeout(timer.current)
    }
  }, [open, initialMo2Root, initialGameDataDir, initialProfile, initialPreset, runInspect])

  function editPaths(root: string, data: string) {
    revision.current++
    window.clearTimeout(timer.current)
    setMo2Root(root)
    setGameDataDir(data)
    setInspect(null)
    setError(null)
    setInspecting(Boolean(root.trim()))
    if (root.trim()) timer.current = window.setTimeout(() => void runInspect(root, data), 400)
  }

  if (!open) return null

  const handleBrowseMo2 = async () => {
    const res = await browseFolder(t("选择 Mod Organizer 2 (MO2) 根目录"), mo2Root)
    if (res.path) {
      setMo2Root(res.path)
      setGameDataDir('')
      await runInspect(res.path, '')
    }
  }

  const handleBrowseData = async () => {
    const res = await browseFolder(t("选择上古卷轴 5 游戏 Data 目录（含 Skyrim.esm）"), gameDataDir || mo2Root)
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
      <div className="wizard-modal" role="dialog" aria-modal="true" aria-label={t("初始化路径向导")}>
        <div className="wizard-header">
          <div>
            <div className="wizard-title">{required ? t("初始化路径向导") : t("路径与默认预设")}</div>
            <div className="wizard-subtitle">{t("选择 MO2 实例后，程序会自动查找游戏目录和当前配置。")}</div>
          </div>
          <button type="button" className="language-btn" onClick={toggleLanguage}>
            {t('English', '中文')}
          </button>
          <span className="badge-ro">{t("只读安全模式")}</span>
        </div>

        <fieldset disabled={saving} className="wizard-body">
          <div className="wizard-field">
            <label className="field-label" htmlFor="setup-mo2">
              <span>{t("MO2 实例目录")}</span>
            </label>
            <small>{t("选择包含 mods 和 profiles 的上级目录。")}</small>
            <div className="wizard-input-row">
              <input id="setup-mo2"
                type="text"
                placeholder={t("例如 D:\\Modding\\MO2")}
                value={mo2Root}
                onChange={(e) => editPaths(e.target.value, '')}
              />
              {canBrowseFolder && (
                <button type="button" className="btn" onClick={handleBrowseMo2}>
                  {t("浏览...")}
                </button>
              )}
              <button
                type="button"
                className="btn"
                disabled={inspecting || !mo2Root.trim()}
                onClick={() => void runInspect(mo2Root, gameDataDir)}
              >
                {inspecting ? t("检测中...") : t("检测路径")}
              </button>
            </div>
          </div>

          <div className="wizard-field">
            <label className="field-label" htmlFor="setup-data">
              <span>{t("游戏 Data 目录")}</span>
            </label>
            <small>{t("自动识别有误时，请指定包含 Skyrim.esm 的 Data 文件夹。")}</small>
            <div className="wizard-input-row">
              <input id="setup-data"
                type="text"
                placeholder={t("例如 D:\\...\\Skyrim Special Edition\\Data")}
                value={gameDataDir}
                onChange={(e) => editPaths(mo2Root, e.target.value)}
              />
              {canBrowseFolder && (
                <button type="button" className="btn" onClick={handleBrowseData}>
                  {t("浏览...")}
                </button>
              )}
            </div>
          </div>

          {inspect && (
            <div role="status" className={`wizard-status-box ${inspect.mo2RootValid && inspect.gameDataValid ? 'wizard-status-ok' : 'wizard-status-warn'}`}>
              <div className="wizard-status-msg">{t(inspect.message,
                !inspect.hasProfilesDir ? 'Select the MO2 instance containing the profiles folder.'
                  : !inspect.profiles.length ? 'Create at least one MO2 profile.'
                  : !inspect.mo2RootValid ? 'Check your MO2 instance folder.'
                  : !inspect.gameDataValid ? 'Select the game Data folder containing Skyrim.esm.'
                  : 'Paths verified. Choose your defaults below.')}</div>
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

          <div className="wizard-grid-2">
            <div className="wizard-field">
              <label className="field-label" htmlFor="setup-profile">
                <span>{t("默认 MO2 配置 (Profile)")}</span>
              </label>
              <select id="setup-profile"
                value={profile}
                onChange={(e) => setProfile(e.target.value)}
                disabled={!inspect || inspect.profiles.length === 0}
              >
                {inspect && inspect.profiles.length > 0 ? (
                  inspect.profiles.map((p) => (
                    <option key={p} value={p}>
                      {p}
                      {p === inspect.detectedProfile ? t(" (当前)") : ''}
                    </option>
                  ))
                ) : (
                  <option value="">{t("请先选择有效 MO2 目录")}</option>
                )}
              </select>
            </div>

            <div className="wizard-field">
              <label className="field-label" htmlFor="setup-preset">
                <span>{t("默认 BodySlide 预设名（可选）")}</span>
              </label>
              <input id="setup-preset"
                type="text"
                placeholder={t("留空使用首个预设")}
                value={defaultPreset}
                onChange={(e) => setDefaultPreset(e.target.value)}
              />
            </div>
          </div>

          <div className="wizard-note">
            {t("配置和贴图缓存保存在本地。之后可在右栏「设置」中更改路径。")}
          </div>

          {error && (
            <div role="alert" className="pill error" style={{ maxWidth: '100%' }}>
              {error}
            </div>
          )}
        </fieldset>

        <div className="wizard-footer">
          {!required && (
            <button type="button" className="btn" disabled={saving} onClick={onClose}>
              {t("取消")}
            </button>
          )}
          <button type="button" className="btn wizard-submit" disabled={!canSave} onClick={handleSave}>
            {saving ? t("保存并加载中...") : t("保存配置并进入预览")}
          </button>
        </div>
      </div>
    </div>
  )
}
