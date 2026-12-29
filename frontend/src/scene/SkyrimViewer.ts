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
  private readonly textureCache = new Map<string, Promise<THREE.Texture | null>>()
  private readonly imageCache = new Map<string, Promise<HTMLImageElement | null>>()
  private readonly compositeTextures = new Map<string, THREE.CanvasTexture>()
  private readonly compositeGen = new Map<string, number>()
  private readonly textureLoader = new THREE.TextureLoader()
  private readonly resizeObserver: ResizeObserver

  private readonly hemiLight: THREE.HemisphereLight
  private readonly keyLight: THREE.DirectionalLight
  private readonly fillLight: THREE.DirectionalLight
  private readonly rimLight: THREE.DirectionalLight

  private scratchCanvas: HTMLCanvasElement | null = null
  private animFrameId = 0
  private disposed = false
  private dirty = true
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
    this.renderer.setPixelRatio(Math.min(window.devicePixelRatio || 1, 1.75))
    this.renderer.setSize(w, h)
    this.renderer.outputColorSpace = THREE.SRGBColorSpace
    this.renderer.toneMapping = THREE.ACESFilmicToneMapping
    this.renderer.toneMappingExposure = 1.02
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
    this.controls.addEventListener('change', this.markDirty)
    this.controls.update()

    // Rotatable 3-point lighting rig + hemisphere fill.
    this.lightRig = new THREE.Group()
    this.hemiLight = new THREE.HemisphereLight('#f4f7ff', '#3a3430', 0.65)
    this.keyLight = new THREE.DirectionalLight('#fff5ea', 1.85)
    this.keyLight.position.set(2.1, 3.1, 2.8)
    this.keyLight.castShadow = true
    this.keyLight.shadow.mapSize.set(1024, 1024)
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
    this.markDirty()
  }

  private animate = () => {
    if (this.disposed) return
    this.animFrameId = requestAnimationFrame(this.animate)
    this.controls.update()
    if (this.dirty || this.autoRotate) {
      this.dirty = false
      this.renderer.render(this.scene, this.camera)
    }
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
    this.keyLight.castShadow = enabled
    this.shadowCatcher.visible = enabled
    this.markDirty()
  }

  public setGridVisible(visible: boolean) {
    this.gridHelper.visible = visible
    this.markDirty()
  }

  public setAutoRotate(enabled: boolean) {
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

  public clearAllParts() {
    for (const k of Array.from(this.partGroups.keys())) {
      this.removePart(k)
    }
    this.markDirty()
  }

  public setFacePresetHairVisible(visible: boolean) {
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
    const g = this.partGroups.get(partId)
    if (g && g.visible !== visible) {
      g.visible = visible
      this.markDirty()
    }
  }

  public setVerticalOffset(offsetY: number) {
    if (this.modelRoot.position.y !== offsetY) {
      this.modelRoot.position.y = offsetY
      this.markDirty()
    }
  }

  public removePartsByPrefix(prefix: string) {
    const toRemove: string[] = []
    for (const k of this.partGroups.keys()) {
      if (k.startsWith(prefix)) toRemove.push(k)
    }
    for (const k of toRemove) this.removePart(k)
  }

  public removePart(partId: string) {
    const old = this.partGroups.get(partId)
    if (!old) return
    this.disposeGroup(old)
    this.modelRoot.remove(old)
    this.partGroups.delete(partId)
    this.markDirty()
  }

  public async setPartMesh(
    partId: string,
    packet: ParsedMeshPacket,
    options: { visible: boolean; isHair?: boolean; showPresetHair?: boolean; maxTexSize?: number },
  ): Promise<PartLoadStats> {
    const newGroup = new THREE.Group()
    newGroup.name = partId
    newGroup.visible = options.visible

    let totalVerts = 0
    let totalTris = 0
    const useHairOverride = this.hairTintHex.toLowerCase() !== '#ffffff'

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
        mat = new THREE.MeshStandardMaterial({
          color: '#ffffff',
          roughness: 0.46,
          metalness: 0.04,
          envMapIntensity: 0.75,
          wireframe: this.wireframe,
          side,
        })
      } else {
        mat = new THREE.MeshStandardMaterial({
          color: '#ffffff',
          roughness: Math.max(0.34, Math.min(0.78, 0.82 - Math.min(1, spec) * 0.28)),
          metalness: 0.04,
          envMapIntensity: 0.65,
          wireframe: this.wireframe,
          side,
        })
      }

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
        mat.alphaTest = sh.header.alphaTest ? Math.min(sh.header.alphaThreshold || 0.05, 0.08) : 0.01
        mat.depthWrite = false
      } else if (sh.header.opacity < 0.99) {
        mat.transparent = true
        mat.opacity = sh.header.opacity
        mat.depthWrite = true
      } else if (options.isHair) {
        mat.alphaTest = 0.25
        mat.depthWrite = true
      }

      if (sh.header.depthWriteOverride !== undefined) {
        mat.depthWrite = sh.header.depthWriteOverride
        if (mat.transparent && mat.depthWrite) {
          // Discard fully transparent cutouts (e.g. fishnet gaps) before writing depth.
          mat.alphaTest = Math.max(mat.alphaTest || 0, 0.12)
        }
      }

      let baseTex: THREE.Texture | null = null
      let baseTexUrl: string | null = null
      const maxSize = options.maxTexSize ?? 2048

      const texPromises: Promise<void>[] = []
      if (sh.header.diffusePath) {
        baseTexUrl = this.buildTextureUrl(sh.header.diffusePath, sh.header.tintMaskPath, sh.header.alphaMaskPath, maxSize)
        texPromises.push(
          this.loadTexture(sh.header.diffusePath, sh.header.tintMaskPath, sh.header.alphaMaskPath, maxSize, true).then(
            (tex) => {
              baseTex = tex
              if (tex) {
                mat.map = tex
                mat.needsUpdate = true
              }
            },
          ),
        )
      }

      if (sh.header.normalPath && !isSkinMesh && !isHairMesh && !isEyeMesh) {
        texPromises.push(
          this.loadTexture(sh.header.normalPath, undefined, undefined, Math.min(1024, maxSize), false).then((nTex) => {
            if (nTex) {
              mat.normalMap = nTex
              mat.normalScale.set(0.7, 0.7)
              mat.needsUpdate = true
            }
          }),
        )
      }

      await Promise.all(texPromises)

      const mesh = new THREE.Mesh(geo, mat)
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
      mesh.userData.baseTexture = baseTex
      mesh.userData.baseTextureUrl = baseTexUrl
      if (partId === 'facePreset' && isHairMesh && options.showPresetHair === false) {
        mesh.visible = false
      }
      newGroup.add(mesh)
    }

    // Swap atomically so the character doesn't blink blank during preset changes.
    this.removePart(partId)
    this.partGroups.set(partId, newGroup)
    this.modelRoot.add(newGroup)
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
    const box = new THREE.Box3().setFromObject(this.modelRoot)
    const hasBounds = !box.isEmpty() && Number.isFinite(box.min.y)
    const minY = hasBounds ? box.min.y : 0
    const maxY = hasBounds ? box.max.y : 1.9
    const height = Math.max(0.5, maxY - minY)
    const center = new THREE.Vector3(0, minY + height * 0.5, 0)
    if (hasBounds) {
      box.getCenter(center)
    }

    if (preset === 'full') {
      this.controls.target.set(center.x, minY + height * 0.52, center.z)
      this.camera.position.set(center.x, minY + height * 0.58, center.z + height * 1.72)
    } else if (preset === 'upper') {
      this.controls.target.set(center.x, minY + height * 0.72, center.z)
      this.camera.position.set(center.x, minY + height * 0.75, center.z + height * 0.78)
    } else if (preset === 'head') {
      const headY = maxY - height * 0.1
      this.controls.target.set(center.x, headY, center.z)
      this.camera.position.set(center.x, headY + 0.02, center.z + height * 0.34)
    } else if (preset === 'back') {
      this.controls.target.set(center.x, minY + height * 0.52, center.z)
      this.camera.position.set(center.x, minY + height * 0.58, center.z - height * 1.72)
    }
    this.controls.update()
    this.markDirty()
  }

  public async setTattooLayers(layers: TattooLayer[]) {
    this.tattooLayers = layers
    const zones: TattooArea[] = ['body', 'face', 'hands', 'feet']
    await Promise.all(zones.map((z) => this.recompositeZone(z)))
    this.markDirty()
  }

  private async recompositeZone(zone: TattooArea) {
    if (this.disposed) return
    const nextGen = (this.compositeGen.get(zone) ?? 0) + 1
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

    const tatMaxSize = zone === 'body' ? 2048 : 1024
    const tatImages = await Promise.all(
      activeLayers.map((l) => this.loadImage(this.buildTextureUrl(l.texturePath, undefined, undefined, tatMaxSize))),
    )
    if (this.disposed || this.compositeGen.get(zone) !== nextGen) return

    for (const [baseUrl, groupMeshes] of byUrl.entries()) {
      const baseImg = await this.loadImage(baseUrl)
      if (this.disposed || this.compositeGen.get(zone) !== nextGen) return
      if (!baseImg) continue

      const maxDim = zone === 'body' ? 2048 : 1024
      const natW = baseImg.naturalWidth || 1024
      const natH = baseImg.naturalHeight || 1024
      const scale = Math.min(1, maxDim / Math.max(natW, natH))
      const W = Math.max(64, Math.round(natW * scale))
      const H = Math.max(64, Math.round(natH * scale))

      const compKey = `${zone}|${baseUrl}`
      let compTex = this.compositeTextures.get(compKey)
      let canvas: HTMLCanvasElement
      if (compTex && compTex.image instanceof HTMLCanvasElement) {
        canvas = compTex.image
        if (canvas.width !== W || canvas.height !== H) {
          canvas.width = W
          canvas.height = H
        }
      } else {
        canvas = document.createElement('canvas')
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

      const ctx = canvas.getContext('2d')
      if (!ctx) continue
      ctx.globalCompositeOperation = 'source-over'
      ctx.globalAlpha = 1
      ctx.clearRect(0, 0, W, H)
      ctx.drawImage(baseImg, 0, 0, W, H)

      for (let i = 0; i < activeLayers.length; i++) {
        const layer = activeLayers[i]
        const tatImg = tatImages[i]
        if (!tatImg) continue

        const isUntinted = layer.color.toLowerCase() === '#ffffff' && layer.tintMode === 'multiply'
        if (isUntinted) {
          ctx.globalCompositeOperation = 'source-over'
          ctx.globalAlpha = Math.max(0, Math.min(1, layer.opacity))
          ctx.drawImage(tatImg, 0, 0, W, H)
        } else {
          // Reuse a single scratch canvas to avoid allocating huge buffers on every slider tick.
          if (!this.scratchCanvas) this.scratchCanvas = document.createElement('canvas')
          if (this.scratchCanvas.width !== W || this.scratchCanvas.height !== H) {
            this.scratchCanvas.width = W
            this.scratchCanvas.height = H
          }
          const sctx = this.scratchCanvas.getContext('2d')
          if (!sctx) continue
          sctx.globalCompositeOperation = 'source-over'
          sctx.globalAlpha = 1
          sctx.clearRect(0, 0, W, H)
          sctx.drawImage(tatImg, 0, 0, W, H)

          if (layer.tintMode === 'solid') {
            sctx.globalCompositeOperation = 'source-in'
            sctx.fillStyle = layer.color
            sctx.fillRect(0, 0, W, H)
          } else {
            sctx.globalCompositeOperation = 'multiply'
            sctx.fillStyle = layer.color
            sctx.fillRect(0, 0, W, H)
            sctx.globalCompositeOperation = 'destination-in'
            sctx.drawImage(tatImg, 0, 0, W, H)
          }

          ctx.globalCompositeOperation = 'source-over'
          ctx.globalAlpha = Math.max(0, Math.min(1, layer.opacity))
          ctx.drawImage(this.scratchCanvas, 0, 0, W, H)
        }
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
    return `/api/texture?${params.toString()}`
  }

  private loadImage(url: string): Promise<HTMLImageElement | null> {
    const existing = this.imageCache.get(url)
    if (existing) return existing

    const promise = new Promise<HTMLImageElement | null>((resolve) => {
      const img = new Image()
      img.crossOrigin = 'anonymous'
      img.onload = () => resolve(img)
      img.onerror = () => resolve(null)
      img.src = url
    })
    this.imageCache.set(url, promise)
    return promise
  }

  private loadTexture(
    virtualPath: string,
    tintMaskPath: string | undefined,
    alphaMaskPath: string | undefined,
    maxSize: number,
    isSrgb: boolean,
  ): Promise<THREE.Texture | null> {
    const url = this.buildTextureUrl(virtualPath, tintMaskPath, alphaMaskPath, maxSize)
    const cacheKey = `${isSrgb ? 'c' : 'n'}|${url}`
    const existing = this.textureCache.get(cacheKey)
    if (existing) return existing

    const promise = new Promise<THREE.Texture | null>((resolve) => {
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
    })

    this.textureCache.set(cacheKey, promise)
    return promise
  }

  private disposeGroup(group: THREE.Group) {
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
    this.controls.removeEventListener('change', this.markDirty)
    this.controls.dispose()
    for (const g of this.partGroups.values()) {
      this.disposeGroup(g)
    }
    this.partGroups.clear()
    for (const p of this.textureCache.values()) {
      p.then((t) => t?.dispose())
    }
    this.textureCache.clear()
    for (const ct of this.compositeTextures.values()) {
      ct.dispose()
    }
    this.compositeTextures.clear()
    this.imageCache.clear()
    this.scratchCanvas = null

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

    this.envRT.dispose()
    this.pmremGenerator.dispose()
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
