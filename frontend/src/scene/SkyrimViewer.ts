import { StudioEffects } from './StudioEffects'
import { applyEmission, configureSurface } from './Surface'
import { LoadQueue } from './LoadQueue'
import { qualities, type Quality } from './Quality'
import { ResourceCache } from './ResourceCache'
import { assetUrl } from '../api/client'
import * as THREE from 'three'
import { OrbitControls } from 'three/examples/jsm/controls/OrbitControls.js'
import { RoomEnvironment } from 'three/examples/jsm/environments/RoomEnvironment.js'
import type { ParsedMeshPacket } from './BinaryMeshParser'

export type LightingMode = 'studio' | 'daylight' | 'rim' | 'flat'
export type BackgroundTheme = 'dark' | 'gray' | 'warm' | 'light'
export type CameraPreset = 'full' | 'upper' | 'head' | 'back'
export type TattooArea = 'body' | 'face' | 'hands' | 'feet'

export interface TattooLayer {
  uid: string
  id: string
  name: string
  area: TattooArea
  texturePath: string
  color: string
  tintMode: 'multiply' | 'solid'
  opacity: number
  visible: boolean
}

export interface PartLoadStats {
  partId: string
  vertices: number
  triangles: number
  appliedMorphs: number
  hhOffset: number
  source: string
  boundsMin: [number, number, number]
  boundsMax: [number, number, number]
}

const BG_THEMES: Record<
  BackgroundTheme,
  { css: string; floorColor: string; gridCenter: string; gridLine: string; shadowOpacity: number }
> = {
  dark: {
    css: 'radial-gradient(circle at 50% 34%, #252b38 0%, #13161d 68%, #0b0d11 100%)',
    floorColor: '#1a1e26',
    gridCenter: '#3a455d',
    gridLine: '#242b38',
    shadowOpacity: 0.34,
  },
  gray: {
    css: 'radial-gradient(circle at 50% 38%, #4b5059 0%, #2d3138 68%, #1d2025 100%)',
    floorColor: '#363a42',
    gridCenter: '#5c6472',
    gridLine: '#424752',
    shadowOpacity: 0.28,
  },
  warm: {
    css: 'radial-gradient(circle at 50% 36%, #3f3834 0%, #211d1b 70%, #12100f 100%)',
    floorColor: '#272220',
    gridCenter: '#5a4e47',
    gridLine: '#342e2a',
    shadowOpacity: 0.32,
  },
  light: {
    css: 'radial-gradient(circle at 50% 42%, #dfe4ec 0%, #bcc4d0 70%, #98a2b0 100%)',
    floorColor: '#c3cad5',
    gridCenter: '#8d98a8',
    gridLine: '#abb4c2',
    shadowOpacity: 0.22,
  },
}

export class SkyrimViewer {
  private readonly container: HTMLElement
  private readonly renderer: THREE.WebGLRenderer
  private readonly scene: THREE.Scene
  private readonly camera: THREE.PerspectiveCamera
  private readonly controls: OrbitControls
  private readonly modelRoot: THREE.Group
  private readonly lightRig: THREE.Group
  private readonly pmremGenerator: THREE.PMREMGenerator
  private readonly envRT: THREE.WebGLRenderTarget
  private readonly floorMesh: THREE.Mesh
  private readonly shadowCatcher: THREE.Mesh
  private readonly gridHelper: THREE.GridHelper

  private readonly partGroups = new Map<string, THREE.Group>()
  private readonly textureCache = new ResourceCache<THREE.Texture>(
    384 * 1024 ** 2,
    (tex) => Math.ceil(tex.image.width * tex.image.height * 4 * 4 / 3),
    (tex) => tex.dispose(),
  )
  private readonly imageCache = new ResourceCache<HTMLImageElement>(
    96 * 1024 ** 2, (img) => img.naturalWidth * img.naturalHeight * 4,
  )
  private readonly pending = new Map<string, symbol>()
  private readonly visibility = new Map<string, boolean>()
  private presetHairVisible = true
  private readonly leases = new WeakMap<THREE.Group, Set<() => void>>()
  private readonly compositeTextures = new Map<string, THREE.CanvasTexture>()
  private readonly compositeGen = new Map<string, symbol>()
  private readonly loads = new LoadQueue(6)
  private quality: Quality = 'balanced'
  private effects: StudioEffects | null = null
  private frameCount = 0
  private shadowPasses = 0
  private shadowDirty = true
  private readonly textureLoader = new THREE.TextureLoader()
  private readonly resizeObserver: ResizeObserver

  private readonly hemiLight: THREE.HemisphereLight
  private readonly keyLight: THREE.DirectionalLight
  private readonly fillLight: THREE.DirectionalLight
  private readonly rimLight: THREE.DirectionalLight

  private readonly tintCache = new Map<string, HTMLCanvasElement>()
  private readonly previewTimers = new Map<TattooArea, ReturnType<typeof setTimeout>>()
  private animFrameId = 0
  private disposed = false
  private dirty = true
  private boundsDirty = false
  private framing: CameraPreset | null = null
  private stopFraming = () => { this.framing = null }
  private autoRotate = false
  private wireframe = false
  private hairTintHex = '#ffffff'
  private faceSkinBrightness = 1.12
  private bodySkinBrightness = 1.0
  private tattooLayers: TattooLayer[] = []

  constructor(container: HTMLElement) {
    this.container = container
    this.scene = new THREE.Scene()

    const w = Math.max(1, container.clientWidth)
    const h = Math.max(1, container.clientHeight)
    this.camera = new THREE.PerspectiveCamera(35, w / h, 0.05, 50)
    this.camera.position.set(0, 1.15, 3.25)

    this.renderer = new THREE.WebGLRenderer({
      antialias: true,
      alpha: true,
      powerPreference: 'high-performance',
    })
    this.renderer.setPixelRatio(Math.min(window.devicePixelRatio || 1, qualities[this.quality].pixelRatio))
    this.renderer.setSize(w, h)
    this.renderer.outputColorSpace = THREE.SRGBColorSpace
    this.renderer.toneMapping = THREE.ACESFilmicToneMapping
    this.renderer.toneMappingExposure = 1.02
    this.renderer.shadowMap.autoUpdate = false
    this.renderer.shadowMap.enabled = true
    this.renderer.shadowMap.type = THREE.PCFSoftShadowMap
    this.container.appendChild(this.renderer.domElement)
    this.renderer.domElement.className = 'viewport-canvas'

    // Offline studio IBL reflections via Three.js RoomEnvironment.
    this.pmremGenerator = new THREE.PMREMGenerator(this.renderer)
    this.pmremGenerator.compileEquirectangularShader()
    const roomEnv = new RoomEnvironment()
    this.envRT = this.pmremGenerator.fromScene(roomEnv, 0.04)
    roomEnv.dispose()
    this.scene.environment = this.envRT.texture
    this.scene.environmentIntensity = 0.72

    this.controls = new OrbitControls(this.camera, this.renderer.domElement)
    this.controls.enableDamping = true
    this.controls.dampingFactor = 0.09
    this.controls.minDistance = 0.25
    this.controls.maxDistance = 8
    this.controls.autoRotate = false
    this.controls.autoRotateSpeed = 1.6
    this.controls.target.set(0, 0.96, 0)
    this.controls.addEventListener('start', this.stopFraming)
    this.controls.addEventListener('change', this.markDirty)
    this.controls.update()

    // Rotatable 3-point lighting rig + hemisphere fill.
    this.lightRig = new THREE.Group()
    this.hemiLight = new THREE.HemisphereLight('#f4f7ff', '#3a3430', 0.65)
    this.keyLight = new THREE.DirectionalLight('#fff5ea', 1.85)
    this.keyLight.position.set(2.1, 3.1, 2.8)
    this.keyLight.castShadow = true
    this.keyLight.shadow.mapSize.setScalar(qualities[this.quality].shadow)
    this.keyLight.shadow.camera.near = 0.5
    this.keyLight.shadow.camera.far = 11
    this.keyLight.shadow.camera.left = -1.6
    this.keyLight.shadow.camera.right = 1.6
    this.keyLight.shadow.camera.top = 2.4
    this.keyLight.shadow.camera.bottom = -0.4
    this.keyLight.shadow.bias = -0.0005
    this.keyLight.shadow.normalBias = 0.02
    this.keyLight.shadow.radius = 3

    this.fillLight = new THREE.DirectionalLight('#c8dcff', 0.72)
    this.fillLight.position.set(-2.6, 1.7, 2.0)

    this.rimLight = new THREE.DirectionalLight('#dde9ff', 1.15)
    this.rimLight.position.set(-0.6, 2.4, -2.8)

    this.lightRig.add(this.keyLight, this.fillLight, this.rimLight)
    this.scene.add(this.hemiLight, this.lightRig)

    // Studio floor disc + soft shadow catcher + toggleable grid.
    const floorGeo = new THREE.CircleGeometry(1.5, 64)
    const floorMat = new THREE.MeshStandardMaterial({
      color: BG_THEMES.dark.floorColor,
      roughness: 0.88,
      metalness: 0.06,
      envMapIntensity: 0.45,
    })
    this.floorMesh = new THREE.Mesh(floorGeo, floorMat)
    this.floorMesh.rotation.x = -Math.PI / 2
    this.floorMesh.position.y = -0.002
    this.floorMesh.receiveShadow = true
    this.scene.add(this.floorMesh)

    const shadowGeo = new THREE.CircleGeometry(1.5, 64)
    const shadowMat = new THREE.ShadowMaterial({ opacity: BG_THEMES.dark.shadowOpacity })
    this.shadowCatcher = new THREE.Mesh(shadowGeo, shadowMat)
    this.shadowCatcher.rotation.x = -Math.PI / 2
    this.shadowCatcher.position.y = 0.0005
    this.shadowCatcher.receiveShadow = true
    this.scene.add(this.shadowCatcher)

    this.gridHelper = new THREE.GridHelper(3.0, 15, BG_THEMES.dark.gridCenter, BG_THEMES.dark.gridLine)
    this.gridHelper.position.y = 0.001
    this.scene.add(this.gridHelper)

    this.modelRoot = new THREE.Group()
    this.scene.add(this.modelRoot)

    this.setBackgroundTheme('dark')

    this.resizeObserver = new ResizeObserver(() => this.handleResize())
    this.resizeObserver.observe(container)

    this.animate()
  }

  public markDirty = () => {
    this.dirty = true
  }

  private handleResize() {
    if (this.disposed) return
    const w = Math.max(1, this.container.clientWidth)
    const h = Math.max(1, this.container.clientHeight)
    this.camera.aspect = w / h
    this.camera.updateProjectionMatrix()
    this.renderer.setSize(w, h)
    this.boundsDirty = true
    this.markDirty()
  }

  private animate = () => {
    if (this.disposed) return
    this.animFrameId = requestAnimationFrame(this.animate)
    if (this.boundsDirty) {
      this.boundsDirty = false
      if (this.framing) this.setCameraPreset(this.framing)
    }
    this.controls.update()
    if (this.dirty || this.autoRotate) {
      this.dirty = false
      if (this.shadowDirty && this.renderer.shadowMap.enabled) {
        this.renderer.shadowMap.needsUpdate = true
        this.shadowDirty = false
        this.shadowPasses++
      }
      // Count all passes, including the shadow map and optional fullscreen effects.
      this.renderer.info.autoReset = false
      this.renderer.info.reset()
      if (this.effects && !this.wireframe) this.effects.render(this.renderer, this.scene, this.camera)
      else this.renderer.render(this.scene, this.camera)
      this.frameCount++
    }
  }

  public setStudioEffects(ao: boolean, bloom: boolean) {
    this.effects?.dispose()
    this.effects = ao || bloom ? new StudioEffects(this.renderer, ao, bloom) : null
    this.markDirty()
  }

  public getDiagnostics() {
    const { memory, render } = this.renderer.info
    let bytes = this.textureCache.sizeBytes
    for (const tex of this.compositeTextures.values()) {
      bytes += tex.image.width * tex.image.height * 4 * 4 / 3
    }
    return {
      frames: this.frameCount, shadowPasses: this.shadowPasses, calls: render.calls,
      textures: memory.textures, textureMiB: Math.round(bytes / 1024 ** 2),
    }
  }

  public setQuality(quality: Quality) {
    if (quality === this.quality) return
    this.quality = quality
    const config = qualities[quality]
    this.renderer.setPixelRatio(Math.min(window.devicePixelRatio || 1, config.pixelRatio))
    const shadow = this.keyLight.shadow
    shadow.mapSize.setScalar(config.shadow)
    shadow.map?.dispose()
    shadow.map = null
    this.shadowDirty = true
    this.markDirty()
  }

  public setLightingMode(mode: LightingMode) {
    if (mode === 'studio') {
      this.hemiLight.color.set('#f4f7ff')
      this.hemiLight.groundColor.set('#3a3430')
      this.hemiLight.intensity = 0.65
      this.keyLight.color.set('#fff5ea')
      this.keyLight.intensity = 1.85
      this.fillLight.color.set('#c8dcff')
      this.fillLight.intensity = 0.72
      this.rimLight.color.set('#dde9ff')
      this.rimLight.intensity = 1.15
    } else if (mode === 'daylight') {
      this.hemiLight.color.set('#eef6ff')
      this.hemiLight.groundColor.set('#665c52')
      this.hemiLight.intensity = 1.05
      this.keyLight.color.set('#fffaf0')
      this.keyLight.intensity = 2.15
      this.fillLight.color.set('#d8ebff')
      this.fillLight.intensity = 0.65
      this.rimLight.color.set('#fff4e2')
      this.rimLight.intensity = 0.85
    } else if (mode === 'rim') {
      this.hemiLight.color.set('#c7d4f2')
      this.hemiLight.groundColor.set('#1c1a1f')
      this.hemiLight.intensity = 0.35
      this.keyLight.color.set('#ffeede')
      this.keyLight.intensity = 1.55
      this.fillLight.color.set('#8db4ff')
      this.fillLight.intensity = 0.38
      this.rimLight.color.set('#d7e7ff')
      this.rimLight.intensity = 2.85
    } else {
      this.hemiLight.color.set('#ffffff')
      this.hemiLight.groundColor.set('#a8aab0')
      this.hemiLight.intensity = 1.55
      this.keyLight.color.set('#ffffff')
      this.keyLight.intensity = 0.75
      this.fillLight.color.set('#f2f4f8')
      this.fillLight.intensity = 0.75
      this.rimLight.color.set('#f2f4f8')
      this.rimLight.intensity = 0.45
    }
    this.markDirty()
  }

  public setLightAzimuth(degrees: number) {
    this.lightRig.rotation.y = THREE.MathUtils.degToRad(degrees)
    this.shadowDirty = true
    this.markDirty()
  }

  public setExposure(val: number) {
    this.renderer.toneMappingExposure = Math.max(0.4, Math.min(2.0, val))
    this.markDirty()
  }

  public setEnvIntensity(val: number) {
    this.scene.environmentIntensity = Math.max(0, Math.min(2.5, val))
    this.markDirty()
  }

  public setShadowsEnabled(enabled: boolean) {
    this.renderer.shadowMap.enabled = enabled
    this.shadowDirty = true
    this.keyLight.castShadow = enabled
    this.shadowCatcher.visible = enabled
    this.markDirty()
  }

  public setGridVisible(visible: boolean) {
    this.gridHelper.visible = visible
    this.markDirty()
  }

  public setAutoRotate(enabled: boolean) {
    if (enabled) this.stopFraming()
    this.autoRotate = enabled
    this.controls.autoRotate = enabled
    this.markDirty()
  }

  public setBackgroundTheme(theme: BackgroundTheme) {
    const cfg = BG_THEMES[theme]
    this.container.style.background = cfg.css
    const fMat = this.floorMesh.material as THREE.MeshStandardMaterial
    fMat.color.set(cfg.floorColor)
    const sMat = this.shadowCatcher.material as THREE.ShadowMaterial
    sMat.opacity = cfg.shadowOpacity
    const gMats = this.gridHelper.material
    if (Array.isArray(gMats) && gMats.length >= 2) {
      ;(gMats[0] as THREE.LineBasicMaterial).color.set(cfg.gridCenter)
      ;(gMats[1] as THREE.LineBasicMaterial).color.set(cfg.gridLine)
    }
    this.markDirty()
  }

  public setWireframe(enabled: boolean) {
    this.wireframe = enabled
    this.shadowDirty = true
    this.modelRoot.traverse((obj) => {
      if (obj instanceof THREE.Mesh && obj.material instanceof THREE.MeshStandardMaterial) {
        obj.material.wireframe = enabled
      }
    })
    this.markDirty()
  }

  public setHairTint(hex: string) {
    this.hairTintHex = hex
    const useOverride = hex.toLowerCase() !== '#ffffff'
    this.modelRoot.traverse((obj) => {
      if (obj instanceof THREE.Mesh && obj.userData.isHairTintable && obj.material instanceof THREE.MeshStandardMaterial) {
        if (useOverride) {
          obj.material.color.set(hex)
        } else {
          const defRgb = obj.userData.defaultTintRgb as [number, number, number] | null | undefined
          if (defRgb) {
            obj.material.color.setRGB(
              Math.min(1, defRgb[0]),
              Math.min(1, defRgb[1]),
              Math.min(1, defRgb[2]),
              THREE.SRGBColorSpace,
            )
          } else {
            obj.material.color.set('#ffffff')
          }
        }
      }
    })
    this.markDirty()
  }

  public setFaceSkinBrightness(val: number) {
    const clamped = Math.max(0.6, Math.min(2.0, val))
    this.faceSkinBrightness = clamped
    this.modelRoot.traverse((obj) => {
      if (obj instanceof THREE.Mesh && obj.userData.isFaceSkin && obj.material instanceof THREE.MeshStandardMaterial) {
        obj.material.color.setRGB(clamped, clamped, clamped)
      }
    })
    this.markDirty()
  }

  public setBodySkinBrightness(val: number) {
    const clamped = Math.max(0.6, Math.min(2.0, val))
    this.bodySkinBrightness = clamped
    this.modelRoot.traverse((obj) => {
      if (
        obj instanceof THREE.Mesh &&
        obj.userData.isSkin &&
        !obj.userData.isFaceSkin &&
        obj.material instanceof THREE.MeshStandardMaterial
      ) {
        obj.material.color.setRGB(clamped, clamped, clamped)
      }
    })
    this.markDirty()
  }

  public releaseUnusedTextures() {
    const tintBytes = this.tintBytes()
    this.tintCache.clear()
    return this.textureCache.trim(0) + this.imageCache.trim(0) + tintBytes
  }

  public resetAssets() {
    this.visibility.clear()
    this.tattooLayers = []
    this.compositeGen.clear()
    this.clearAllParts()
    this.loads.invalidate()
    this.textureCache.clear()
    this.imageCache.clear()
    this.tintCache.clear()
    for (const timer of this.previewTimers.values()) clearTimeout(timer)
    this.previewTimers.clear()
  }

  public clearAllParts() {
    this.pending.clear()
    for (const k of Array.from(this.partGroups.keys())) {
      this.removePart(k)
    }
    this.markDirty()
  }

  public setFacePresetHairVisible(visible: boolean) {
    this.presetHairVisible = visible
    this.shadowDirty = true
    this.boundsDirty = true
    const faceGroup = this.partGroups.get('facePreset')
    if (!faceGroup) return
    faceGroup.traverse((obj) => {
      if (obj instanceof THREE.Mesh && obj.userData.isHair) {
        obj.visible = visible
      }
    })
    this.markDirty()
  }

  public setPartVisible(partId: string, visible: boolean) {
    this.visibility.set(partId, visible)
    const g = this.partGroups.get(partId)
    if (g && g.visible !== visible) {
      g.visible = visible
      this.shadowDirty = true
      this.boundsDirty = true
      this.markDirty()
    }
  }

  public setVerticalOffset(offsetY: number) {
    if (this.modelRoot.position.y !== offsetY) {
      this.modelRoot.position.y = offsetY
      this.shadowDirty = true
      this.boundsDirty = true
      this.markDirty()
    }
  }

  public removePartsByPrefix(prefix: string) {
    for (const key of this.pending.keys()) {
      if (key.startsWith(prefix)) this.pending.delete(key)
    }
    const toRemove: string[] = []
    for (const k of this.partGroups.keys()) {
      if (k.startsWith(prefix)) toRemove.push(k)
    }
    for (const k of toRemove) this.removePart(k)
  }

  public removePart(partId: string) {
    this.pending.delete(partId)
    const old = this.partGroups.get(partId)
    if (!old) return
    this.disposeGroup(old)
    this.modelRoot.remove(old)
    this.partGroups.delete(partId)
    this.shadowDirty = true
    this.pruneComposites()
    this.boundsDirty = true
    this.markDirty()
  }

  public async setPartMesh(
    partId: string,
    packet: ParsedMeshPacket,
    options: { visible: boolean; isHair?: boolean; signal?: AbortSignal },
  ): Promise<PartLoadStats> {
    const token = Symbol(partId)
    this.pending.set(partId, token)
    const newGroup = new THREE.Group()
    const owner = new Set<() => void>()
    this.leases.set(newGroup, owner)
    const checkCurrent = () => {
      if (this.disposed || options.signal?.aborted || this.pending.get(partId) !== token) {
        throw new DOMException('Superseded mesh', 'AbortError')
      }
    }
    newGroup.name = partId
    newGroup.visible = options.visible

    let totalVerts = 0
    let totalTris = 0
    const useHairOverride = this.hairTintHex.toLowerCase() !== '#ffffff'

    try {
      checkCurrent()
      const texPromises: Promise<void>[] = []
      const config = qualities[this.quality]
      for (const sh of packet.shapes) {
        const geo = new THREE.BufferGeometry()
        geo.setAttribute('position', new THREE.BufferAttribute(sh.positions, 3))
        geo.setAttribute('normal', new THREE.BufferAttribute(sh.normals, 3))
        geo.setAttribute('uv', new THREE.BufferAttribute(sh.uvs, 2))
        geo.setIndex(new THREE.BufferAttribute(sh.indices, 1))
        geo.computeBoundingSphere()

        totalVerts += sh.header.vertexCount
        totalTris += Math.floor(sh.header.indexCount / 3)

        const isHairMesh = Boolean(options.isHair || sh.header.isHair)
        const isHairTintable = isHairMesh && !sh.header.isHairAccessory
        const isEyeMesh = Boolean(sh.header.isEye)
        const isSkinMesh = sh.header.isSkin && !isEyeMesh
        const normZoneEarly = normalizeSkinZone(sh.header.skinZone)
        const isFaceSkin = isSkinMesh && (normZoneEarly === 'face' || partId === 'facePreset' || partId === 'head')
        const side =
          sh.header.doubleSided || sh.header.alphaTest || isHairMesh ? THREE.DoubleSide : THREE.FrontSide

        const gloss = sh.header.glossiness ?? 32
        const spec = sh.header.specularStrength ?? 0.3
        const hasEnv = Boolean(sh.header.hasEnvMap)
        const envScale = sh.header.envMapScale ?? 1.0

        let mat: THREE.MeshStandardMaterial
        if (isEyeMesh) {
          mat = new THREE.MeshPhysicalMaterial({
            color: '#ffffff',
            roughness: 0.08,
            metalness: 0.0,
            clearcoat: 1.0,
            clearcoatRoughness: 0.04,
            envMapIntensity: 1.5,
            wireframe: this.wireframe,
            side,
          })
        } else if (isSkinMesh) {
          mat = new THREE.MeshPhysicalMaterial({
            color: '#ffffff',
            roughness: 0.62,
            metalness: 0.0,
            clearcoat: 0.0,
            sheen: 0.32,
            sheenRoughness: 0.68,
            sheenColor: new THREE.Color('#ffdcc8'),
            envMapIntensity: 0.5,
            wireframe: this.wireframe,
            side,
          })
          const skinB = isFaceSkin ? this.faceSkinBrightness : this.bodySkinBrightness
          mat.color.setRGB(skinB, skinB, skinB)
        } else if (!isHairMesh && hasEnv) {
          mat = new THREE.MeshPhysicalMaterial({
            color: '#ffffff',
            metalness: Math.max(0.2, Math.min(0.78, 0.25 + envScale * 0.25)),
            roughness: Math.max(0.16, Math.min(0.52, 0.65 - Math.log2(Math.max(2, gloss)) * 0.06)),
            clearcoat: 0.18,
            clearcoatRoughness: 0.32,
            envMapIntensity: 1.25,
            wireframe: this.wireframe,
            side,
          })
        } else if (isHairMesh) {
          mat = new THREE.MeshPhysicalMaterial({
            color: '#ffffff',
            roughness: 0.46,
            metalness: 0.04,
            envMapIntensity: 0.75,
            wireframe: this.wireframe,
            side,
          })
        } else {
          mat = new THREE.MeshPhysicalMaterial({
            color: '#ffffff',
            roughness: Math.max(0.34, Math.min(0.78, 0.82 - Math.min(1, spec) * 0.28)),
            metalness: 0.04,
            envMapIntensity: 0.65,
            wireframe: this.wireframe,
            side,
          })
        }

        configureSurface(mat, sh.header, isSkinMesh, isHairMesh, this.quality !== 'low')
        if (isHairTintable && useHairOverride) {
          mat.color.set(this.hairTintHex)
        } else if (!isSkinMesh && sh.header.tintRgb) {
          const [r, g, b] = sh.header.tintRgb
          mat.color.setRGB(Math.min(1, r), Math.min(1, g), Math.min(1, b), THREE.SRGBColorSpace)
        } else if (!isSkinMesh && sh.header.tintHex) {
          mat.color.set(sh.header.tintHex)
        }

        if (isEyeMesh) {
          // Keep eyeballs opaque with depth write to prevent z-sorting artifacts on CharGen presets.
          mat.transparent = false
          mat.depthWrite = true
        } else if (sh.header.alphaTest && !sh.header.alphaBlend) {
          mat.alphaTest = Math.max(0.05, Math.min(0.85, sh.header.alphaThreshold || 0.35))
          mat.transparent = false
          mat.depthWrite = true
        } else if (sh.header.alphaBlend) {
          mat.transparent = true
          mat.opacity = sh.header.opacity
          mat.alphaTest = sh.header.alphaTest ? Math.max(0.01, sh.header.alphaThreshold) : 0.01
          mat.depthWrite = false
        } else if (sh.header.opacity < 0.99) {
          mat.transparent = true
          mat.opacity = sh.header.opacity
          mat.depthWrite = false
        } else if (isHairTintable) {
          mat.alphaTest = 0.25
          mat.depthWrite = true
        }

        if (sh.header.depthWriteOverride != null) {
          mat.depthWrite = sh.header.depthWriteOverride
          if (mat.transparent && mat.depthWrite) {
            // Discard fully transparent cutouts (e.g. fishnet gaps) before writing depth.
            mat.alphaTest = Math.max(mat.alphaTest || 0, 0.12)
          }
        }

        // Smooth cutout edges with MSAA. Blended surfaces retain fractional alpha.
        mat.alphaToCoverage = !mat.transparent && mat.alphaTest > 0
        const mesh = new THREE.Mesh(geo, mat)
        newGroup.add(mesh)
        mesh.userData.baseTexture = null
        let baseTexUrl: string | null = null
        const maxSize = config.diffuse
        if (sh.header.diffusePath) {
          baseTexUrl = this.buildTextureUrl(sh.header.diffusePath, sh.header.tintMaskPath, sh.header.alphaMaskPath, maxSize)
          texPromises.push(
            this.loadTexture(sh.header.diffusePath, sh.header.tintMaskPath, sh.header.alphaMaskPath, maxSize, true, owner).then(
              (tex) => {
                mesh.userData.baseTexture = tex
                if (tex) {
                  mat.map = tex
                  mat.needsUpdate = true
                }
              },
            ),
          )
        }

        const h = sh.header
        if (h.glowPath) {
          texPromises.push(this.loadTexture(h.glowPath, undefined, undefined, maxSize, true, owner)
            .then((map) => applyEmission(mat, h, map)))
        } else {
          applyEmission(mat, h, null)
        }
        if (h.environmentMaskPath && h.hasEnvMap) {
          texPromises.push(this.loadTexture(h.environmentMaskPath, undefined, undefined, config.normal, false, owner)
            .then((map) => { mat.metalnessMap = map }))
        }
        if (h.specularPath && mat instanceof THREE.MeshPhysicalMaterial && this.quality !== 'low') {
          texPromises.push(this.loadTexture(h.specularPath, undefined, undefined, config.normal, false, owner)
            .then((map) => { mat.specularColorMap = map }))
        }
        if (sh.header.normalPath && !isEyeMesh && (!isSkinMesh || this.quality !== 'low')) {
          texPromises.push(
            this.loadTexture(sh.header.normalPath, undefined, undefined, config.normal, false, owner).then((nTex) => {
              if (nTex) {
                mat.normalMap = nTex
                mat.normalScale.set(0.7, 0.7)
                mat.needsUpdate = true
              }
            }),
          )
        }

        mesh.name = sh.header.name
        mesh.renderOrder = sh.header.renderOrder ?? 0
        // Cast soft floor shadows from opaque body/clothing; avoid blocky alpha-card shadows & face self-shadow acne.
        mesh.castShadow = !mat.transparent && !isHairMesh && !sh.header.alphaTest
        mesh.receiveShadow = false
        mesh.userData.isSkin = isSkinMesh
        mesh.userData.isFaceSkin = isFaceSkin
        mesh.userData.isHair = isHairMesh
        mesh.userData.isHairTintable = isHairTintable
        mesh.userData.defaultTintRgb = sh.header.tintRgb ?? null
        const normZone = normalizeSkinZone(sh.header.skinZone)
        mesh.userData.skinZone = normZone
        mesh.userData.baseTextureUrl = baseTexUrl
        if (partId === 'facePreset' && isHairMesh && !this.presetHairVisible) {
          mesh.visible = false
        }
      }
      await Promise.all(texPromises)
      checkCurrent()
    } catch (error) {
      if (this.pending.get(partId) === token) this.pending.delete(partId)
      this.disposeGroup(newGroup)
      throw error
    }

    newGroup.visible = this.visibility.get(partId) ?? options.visible
    this.boundsDirty = true
    // Swap atomically so the character doesn't blink blank during preset changes.
    this.removePart(partId)
    this.partGroups.set(partId, newGroup)
    this.modelRoot.add(newGroup)
    this.shadowDirty = true
    this.markDirty()

    const touchedZones = new Set<TattooArea>()
    newGroup.traverse((obj) => {
      if (obj instanceof THREE.Mesh && obj.userData.skinZone) {
        touchedZones.add(obj.userData.skinZone as TattooArea)
      }
    })
    for (const z of touchedZones) {
      if (this.tattooLayers.some((l) => l.visible && l.area === z && l.opacity > 0)) {
        void this.recompositeZone(z)
      }
    }

    return {
      partId,
      vertices: totalVerts,
      triangles: totalTris,
      appliedMorphs: packet.header.totalAppliedMorphs,
      hhOffset: packet.header.hhOffset || 0,
      source: packet.header.source,
      boundsMin: packet.header.boundsMin,
      boundsMax: packet.header.boundsMax,
    }
  }

  public setCameraPreset(preset: CameraPreset) {
    this.framing = this.autoRotate ? null : preset
    this.boundsDirty = false
    this.modelRoot.updateWorldMatrix(true, true)
    const box = new THREE.Box3()
    const tmp = new THREE.Box3()
    this.modelRoot.traverseVisible((obj) => {
      if (!(obj instanceof THREE.Mesh)) return
      if (!obj.geometry.boundingBox) obj.geometry.computeBoundingBox()
      box.union(tmp.copy(obj.geometry.boundingBox).applyMatrix4(obj.matrixWorld))
    })
    if (box.isEmpty() || !Number.isFinite(box.min.y)) return
    const center = box.getCenter(new THREE.Vector3())
    const size = box.getSize(new THREE.Vector3())
    const minY = box.min.y
    const maxY = box.max.y
    const height = Math.max(0.5, size.y)

    if (preset === 'full' || preset === 'back') {
      const tan = Math.tan(THREE.MathUtils.degToRad(this.camera.getEffectiveFOV() / 2))
      const distance = size.z / 2 + 1.08 * Math.max(height, size.x / this.camera.aspect) / (2 * tan)
      this.controls.maxDistance = Math.max(8, distance * 1.2)
      this.camera.far = Math.max(50, this.controls.maxDistance + size.length())
      this.camera.updateProjectionMatrix()
      this.controls.target.copy(center)
      this.camera.position.copy(center)
      this.camera.position.z += preset === 'back' ? -distance : distance
    } else if (preset === 'upper') {
      this.controls.target.set(center.x, minY + height * 0.72, center.z)
      this.camera.position.set(center.x, minY + height * 0.75, center.z + height * 0.78)
    } else if (preset === 'head') {
      const headY = maxY - height * 0.1
      this.controls.target.set(center.x, headY, center.z)
      this.camera.position.set(center.x, headY + 0.02, center.z + height * 0.34)
    }
    this.controls.update()
    this.markDirty()
  }

  public async setTattooLayers(layers: TattooLayer[]) {
    const prev = this.tattooLayers
    this.tattooLayers = layers
    const zones: TattooArea[] = ['body', 'face', 'hands', 'feet']
    await Promise.all(zones.map(async (zone) => {
      const matches = (l: TattooLayer) => l.area === zone && l.visible && l.opacity > 0.001
      const before = prev.filter(matches)
      const after = layers.filter(matches)
      // React updates layers immutably. Changes in other zones preserve identity and order.
      if (before.length === after.length && before.every((l, i) => l === after[i])) return
      clearTimeout(this.previewTimers.get(zone))
      this.previewTimers.delete(zone)
      const preview = after.length > 0 && before.length === after.length &&
        before.every((l, i) => l.uid === after[i].uid && l.texturePath === after[i].texturePath)
      if (preview) {
        this.previewTimers.set(zone, setTimeout(() => {
          this.previewTimers.delete(zone)
          void this.recompositeZone(zone)
        }, 140))
      }
      await this.recompositeZone(zone, preview)
    }))
  }

  private tintBytes() {
    let bytes = 0
    for (const canvas of this.tintCache.values()) bytes += canvas.width * canvas.height * 4
    return bytes
  }

  private tintedLayer(layer: TattooLayer, image: HTMLImageElement, w: number, h: number) {
    if (layer.color.toLowerCase() === '#ffffff' && layer.tintMode === 'multiply') return image
    // Opacity is applied when blending, so slider changes reuse the tinted pixels.
    const key = JSON.stringify([image.src, layer.tintMode, layer.color, w, h])
    let canvas = this.tintCache.get(key)
    if (canvas) {
      this.tintCache.delete(key)
      this.tintCache.set(key, canvas)
      return canvas
    }
    canvas = document.createElement('canvas')
    canvas.width = w
    canvas.height = h
    const ctx = canvas.getContext('2d')
    if (!ctx) return image
    ctx.drawImage(image, 0, 0, w, h)
    ctx.globalCompositeOperation = layer.tintMode === 'solid' ? 'source-in' : 'multiply'
    ctx.fillStyle = layer.color
    ctx.fillRect(0, 0, w, h)
    if (layer.tintMode === 'multiply') {
      ctx.globalCompositeOperation = 'destination-in'
      ctx.drawImage(image, 0, 0, w, h)
    }
    this.tintCache.set(key, canvas)
    let bytes = this.tintBytes()
    for (const [oldKey, old] of this.tintCache) {
      if (bytes <= 32 * 1024 ** 2) break
      bytes -= old.width * old.height * 4
      this.tintCache.delete(oldKey)
    }
    return canvas
  }

  private async recompositeZone(zone: TattooArea, preview = false) {
    if (this.disposed) return
    const nextGen = Symbol(zone)
    this.compositeGen.set(zone, nextGen)

    const meshes: THREE.Mesh[] = []
    this.modelRoot.traverse((obj) => {
      if (obj instanceof THREE.Mesh && obj.userData.skinZone === zone) {
        meshes.push(obj)
      }
    })
    if (meshes.length === 0) return

    const activeLayers = this.tattooLayers.filter((l) => l.visible && l.area === zone && l.opacity > 0.001)
    if (activeLayers.length === 0) {
      for (const m of meshes) {
        if (m.material instanceof THREE.MeshStandardMaterial) {
          m.material.map = (m.userData.baseTexture as THREE.Texture | null) ?? null
          m.material.needsUpdate = true
        }
      }
      this.pruneComposites()
      if (!this.tattooLayers.length) this.tintCache.clear()
      this.markDirty()
      return
    }

    const byUrl = new Map<string, THREE.Mesh[]>()
    for (const m of meshes) {
      const url = m.userData.baseTextureUrl as string | null
      if (!url) continue
      let list = byUrl.get(url)
      if (!list) {
        list = []
        byUrl.set(url, list)
      }
      list.push(m)
    }

    const tatMaxSize = Math.min(qualities[this.quality].diffuse, zone === 'body' ? 2048 : 1024)
    const tatImages = await Promise.all(
      activeLayers.map((l) => this.loadImage(this.buildTextureUrl(l.texturePath, undefined, undefined, tatMaxSize))),
    )
    if (this.disposed || this.compositeGen.get(zone) !== nextGen) return

    for (const [baseUrl, groupMeshes] of byUrl.entries()) {
      const baseImg = groupMeshes[0].userData.baseTexture?.image ?? await this.loadImage(baseUrl)
      if (this.disposed || this.compositeGen.get(zone) !== nextGen) return
      if (!baseImg || !groupMeshes.some((m) => m.parent?.parent === this.modelRoot)) continue

      const maxDim = preview ? 512 : tatMaxSize
      const natW = baseImg.naturalWidth || 1024
      const natH = baseImg.naturalHeight || 1024
      const scale = Math.min(1, maxDim / Math.max(natW, natH))
      const W = Math.max(64, Math.round(natW * scale))
      const H = Math.max(64, Math.round(natH * scale))

      const compKey = `${zone}|${baseUrl}`
      let compTex = this.compositeTextures.get(compKey)
      if (compTex && (compTex.image.width !== W || compTex.image.height !== H)) {
        compTex.dispose()
        compTex = undefined
      }
      if (!compTex) {
        const canvas = document.createElement('canvas')
        canvas.width = W
        canvas.height = H
        compTex = new THREE.CanvasTexture(canvas)
        compTex.flipY = false
        compTex.colorSpace = THREE.SRGBColorSpace
        compTex.wrapS = THREE.RepeatWrapping
        compTex.wrapT = THREE.RepeatWrapping
        compTex.anisotropy = Math.min(8, this.renderer.capabilities.getMaxAnisotropy())
        this.compositeTextures.set(compKey, compTex)
      }

      const ctx = (compTex.image as HTMLCanvasElement).getContext('2d')
      if (!ctx) continue
      ctx.globalCompositeOperation = 'source-over'
      ctx.globalAlpha = 1
      ctx.clearRect(0, 0, W, H)
      ctx.drawImage(baseImg, 0, 0, W, H)

      for (let i = 0; i < activeLayers.length; i++) {
        const layer = activeLayers[i]
        const tatImg = tatImages[i]
        if (!tatImg) continue

        ctx.globalAlpha = Math.max(0, Math.min(1, layer.opacity))
        ctx.drawImage(this.tintedLayer(layer, tatImg, W, H), 0, 0, W, H)
      }

      ctx.globalAlpha = 1
      compTex.needsUpdate = true

      for (const m of groupMeshes) {
        if (m.material instanceof THREE.MeshStandardMaterial) {
          if (m.material.map !== compTex) {
            m.material.map = compTex
            m.material.needsUpdate = true
          }
        }
      }
    }
    this.markDirty()
  }

  private buildTextureUrl(
    virtualPath: string,
    tintMaskPath: string | undefined,
    alphaMaskPath: string | undefined,
    maxSize: number,
  ): string {
    const params = new URLSearchParams({ path: virtualPath, maxSize: String(maxSize) })
    if (tintMaskPath) params.set('tintMask', tintMaskPath)
    if (alphaMaskPath) params.set('alphaMask', alphaMaskPath)
    return assetUrl('/api/texture', params)
  }

  private loadImage(url: string): Promise<HTMLImageElement | null> {
    return this.imageCache.acquire(url, () => this.loads.run(() => new Promise<HTMLImageElement | null>((resolve) => {
      const img = new Image()
      img.crossOrigin = 'anonymous'
      img.onload = () => resolve(img)
      img.onerror = () => resolve(null)
      img.src = url
    })))
  }

  private loadTexture(
    virtualPath: string,
    tintMaskPath: string | undefined,
    alphaMaskPath: string | undefined,
    maxSize: number,
    isSrgb: boolean,
    owner: Set<() => void>,
  ): Promise<THREE.Texture | null> {
    const url = this.buildTextureUrl(virtualPath, tintMaskPath, alphaMaskPath, maxSize) + (isSrgb ? '' : '&usage=data')
    const cacheKey = `${isSrgb ? 'c' : 'n'}|${url}`
    return this.textureCache.acquire(cacheKey, () => this.loads.run(() => new Promise<THREE.Texture | null>((resolve) => {
      this.textureLoader.load(
        url,
        (tex) => {
          tex.flipY = false
          tex.colorSpace = isSrgb ? THREE.SRGBColorSpace : THREE.NoColorSpace
          tex.wrapS = THREE.RepeatWrapping
          tex.wrapT = THREE.RepeatWrapping
          tex.anisotropy = Math.min(8, this.renderer.capabilities.getMaxAnisotropy())
          tex.needsUpdate = true
          this.markDirty()
          resolve(tex)
        },
        undefined,
        () => resolve(null),
      )
    })), owner)
  }

  private pruneComposites() {
    if (!this.compositeTextures.size) return
    const used = new Set<THREE.Texture>()
    this.modelRoot.traverse((obj) => {
      if (obj instanceof THREE.Mesh && obj.material.map) used.add(obj.material.map)
    })
    for (const [key, tex] of this.compositeTextures) {
      if (used.has(tex)) continue
      tex.dispose()
      this.compositeTextures.delete(key)
    }
  }

  private disposeGroup(group: THREE.Group) {
    this.leases.get(group)?.forEach((release) => release())
    this.leases.delete(group)
    group.traverse((obj) => {
      if (obj instanceof THREE.Mesh) {
        obj.geometry.dispose()
        if (Array.isArray(obj.material)) {
          obj.material.forEach((m) => m.dispose())
        } else {
          obj.material.dispose()
        }
      }
    })
  }

  public dispose() {
    this.disposed = true
    cancelAnimationFrame(this.animFrameId)
    this.resizeObserver.disconnect()
    this.controls.removeEventListener('start', this.stopFraming)
    this.controls.removeEventListener('change', this.markDirty)
    this.controls.dispose()
    for (const g of this.partGroups.values()) {
      this.disposeGroup(g)
    }
    this.partGroups.clear()
    this.pending.clear()
    this.loads.invalidate()
    this.textureCache.clear()
    for (const ct of this.compositeTextures.values()) {
      ct.dispose()
    }
    this.compositeTextures.clear()
    this.imageCache.clear()
    this.tintCache.clear()
    for (const timer of this.previewTimers.values()) clearTimeout(timer)
    this.previewTimers.clear()

    this.floorMesh.geometry.dispose()
    ;(this.floorMesh.material as THREE.Material).dispose()
    this.shadowCatcher.geometry.dispose()
    ;(this.shadowCatcher.material as THREE.Material).dispose()
    this.gridHelper.geometry.dispose()
    if (Array.isArray(this.gridHelper.material)) {
      this.gridHelper.material.forEach((m) => m.dispose())
    } else {
      this.gridHelper.material.dispose()
    }

    this.keyLight.shadow.dispose()
    this.envRT.dispose()
    this.pmremGenerator.dispose()
    this.effects?.dispose()
    this.renderer.dispose()
    if (this.renderer.domElement.parentElement === this.container) {
      this.container.removeChild(this.renderer.domElement)
    }
  }
}

function normalizeSkinZone(raw?: string | null): TattooArea | null {
  if (!raw) return null
  const s = raw.toLowerCase()
  if (s === 'head' || s === 'face') return 'face'
  if (s === 'body') return 'body'
  if (s === 'hands') return 'hands'
  if (s === 'feet') return 'feet'
  return null
}
