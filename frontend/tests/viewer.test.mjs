import { after, test } from 'node:test'
import assert from 'node:assert/strict'
import { createServer } from 'vite'
import * as T from 'three'

const vite = await createServer({
  configFile: false, server: { middlewareMode: true, hmr: false, watch: null },
  optimizeDeps: { noDiscovery: true },
})
after(() => vite.close())
const { SkyrimViewer } = await vite.ssrLoadModule('/src/scene/SkyrimViewer.ts')
const { ResourceCache } = await vite.ssrLoadModule('/src/scene/ResourceCache.ts')
const { LoadQueue } = await vite.ssrLoadModule('/src/scene/LoadQueue.ts')
const api = await vite.ssrLoadModule('/src/api/client.ts')

// Use real Three.js geometry, materials and projection without a GPU or MO2.
function viewer() {
  const v = Object.assign(Object.create(SkyrimViewer.prototype), {
    quality: 'balanced', loads: new LoadQueue(6),
    modelRoot: new T.Group(), camera: new T.PerspectiveCamera(35, 0.5, 0.05, 50),
    partGroups: new Map(), pending: new Map(), visibility: new Map(), leases: new WeakMap(),
    tintCache: new Map(), previewTimers: new Map(),
    compositeTextures: new Map(), compositeGen: new Map(), tattooLayers: [],
    hairTintHex: '#ffffff', wireframe: false, markDirty() {},
    textureCache: new ResourceCache(1024, () => 32, t => t.dispose()),
    imageCache: new ResourceCache(1024, () => 32),
    renderer: { capabilities: { getMaxAnisotropy: () => 4 } },
  })
  v.controls = { target: new T.Vector3(), update() {
    v.camera.lookAt(this.target)
    v.camera.updateMatrixWorld()
  } }
  return v
}

function packet(path) {
  return { header: {}, shapes: [{
    header: { name: path, diffusePath: path, vertexCount: 1, indexCount: 0 },
    positions: new Float32Array(3), normals: new Float32Array(3),
    indices: new Uint32Array(), uvs: new Float32Array(2),
  }] }
}

for (const action of ['clear', 'replace', 'abort', 'reset']) {
  test('delayed texture completion after ' + action, async () => {
    const v = viewer()
    const controller = new AbortController()
    let finish
    v.textureLoader = { load(url, ok) { finish = ok } }
    const old = v.setPartMesh('outfit:X', packet('old'), { visible: true, signal: controller.signal })
    const resolveOld = finish
    if (action === 'clear') v.removePartsByPrefix('outfit:')
    if (action === 'abort') controller.abort()
    if (action === 'reset') v.resetAssets()
    if (action === 'replace') {
      const next = v.setPartMesh('outfit:X', packet('new'), { visible: true })
      finish(new T.Texture())
      await next
    }
    resolveOld(new T.Texture())
    await assert.rejects(old, { name: 'AbortError' })
    assert.equal(v.pending.size, 0)
    assert.deepEqual(v.modelRoot.children.map(g => g.children[0].name), action === 'replace' ? ['new'] : [])
  })
}

test('shared textures stay pinned until both groups leave, failures retry', async () => {
  const v = viewer()
  let calls = 0, disposed = 0
  const tex = new T.Texture()
  tex.addEventListener('dispose', () => disposed++)
  v.textureLoader = { load(url, ok, progress, fail) { ++calls === 1 ? fail() : ok(tex) } }
  for (const key of ['a', 'a', 'b']) await v.setPartMesh(key, packet('shared'), { visible: true })
  assert.equal(calls, 2)
  v.removePart('a')
  assert.equal(v.releaseUnusedTextures(), 0)
  assert.equal(disposed, 0)
  v.removePart('b')
  assert.equal(v.releaseUnusedTextures(), 32)
  assert.equal(disposed, 1)
})

test('LRU evicts oldest unused resource and reset discards late results', async () => {
  const disposed = []
  const cache = new ResourceCache(2, () => 1, t => disposed.push(t.key))
  for (const key of ['a', 'b', 'a', 'c']) await cache.acquire(key, async () => ({ key }))
  assert.deepEqual(disposed, ['b'])
  const late = cache.acquire('x', async () => ({ key: 'old' }))
  cache.clear()
  const fresh = cache.acquire('x', async () => ({ key: 'new' }))
  assert.equal(await late, null)
  assert.equal((await fresh).key, 'new')
  assert.ok(disposed.includes('old'))
})

test('profile changes invalidate both preview and thumbnail URLs', () => {
  const v = viewer()
  const urls = () => [v.buildTextureUrl('a.dds', null, null, 1024), api.getTattooThumbUrl('a.dds')]
  const before = urls()
  api.renewAssetVersion()
  urls().forEach((url, i) => assert.notEqual(url, before[i]))
})

test('full and back frame all visible corners and ignore hidden subtrees', () => {
  const v = viewer()
  v.modelRoot.add(new T.Mesh(new T.BoxGeometry(1.4, 1.8, 0.4)))
  const hidden = new T.Group()
  hidden.add(new T.Mesh(new T.BoxGeometry(100, 100, 100)))
  hidden.visible = false
  v.modelRoot.add(hidden)
  for (const aspect of [0.25, 0.5, 1, 2]) {
    v.camera.aspect = aspect
    for (const preset of ['full', 'back']) {
      v.setCameraPreset(preset)
      let edge = 0
      for (const x of [-0.7, 0.7]) for (const y of [-0.9, 0.9]) for (const z of [-0.2, 0.2]) {
        const p = new T.Vector3(x, y, z).project(v.camera)
        assert.ok(Math.abs(p.z) < 1)
        edge = Math.max(edge, Math.abs(p.x), Math.abs(p.y))
      }
      assert.ok(edge < 1 && edge > 0.9)
    }
  }
})

test('multi-shape loads share a six-request limit and keep original shape order', async () => {
  const v = viewer()
  const pending = []
  let peak = 0
  v.textureLoader = { load(url, ok) {
    pending.push(() => ok(new T.Texture()))
    peak = Math.max(peak, pending.length)
  } }
  const shapes = Array.from({ length: 12 }, (_, i) => packet(String(i)).shapes[0])
  const done = v.setPartMesh('outfit:X', { header: {}, shapes }, { visible: true })
  assert.equal(pending.length, 6)
  for (let i = 0; i < shapes.length; i++) {
    pending.pop()()
    await new Promise(resolve => setImmediate(resolve))
  }
  await done
  assert.equal(peak, 6)
  assert.deepEqual(v.partGroups.get('outfit:X').children.map(m => m.name), shapes.map(s => s.header.name))
})

test('profile reset skips queued work but allows new loads', async () => {
  const queue = new LoadQueue(1)
  let finish
  const active = queue.run(() => new Promise(resolve => { finish = resolve }))
  const stale = queue.run(() => assert.fail('stale task executed'))
  queue.invalidate()
  const fresh = queue.run(async () => 'ok')
  finish('old')
  assert.deepEqual(await Promise.all([active, stale, fresh]), ['old', null, 'ok'])
})

test('tattoo edits preview only changed zones and coalesce the final redraw', async () => {
  const v = viewer()
  const calls = []
  v.recompositeZone = async (zone, preview = false) => calls.push([zone, preview])
  const body = { area: 'body', uid: 'a', visible: true, opacity: 1 }
  const face = { area: 'face', uid: 'b', visible: true, opacity: 1 }
  await v.setTattooLayers([body, face])
  calls.length = 0
  await v.setTattooLayers([{ ...body, opacity: 0.5 }, face])
  await v.setTattooLayers([{ ...body, opacity: 0.4 }, face])
  await new Promise(resolve => setTimeout(resolve, 175))
  assert.deepEqual(calls, [['body', true], ['body', true], ['body', false]])
  await v.setTattooLayers([face])
  assert.deepEqual(calls.at(-1), ['body', false])
})

test('quality controls actual diffuse and normal request sizes', async () => {
  for (const [quality, expected] of Object.entries({
    low: [1024, 512], balanced: [2048, 1024], high: [4096, 2048], ultra: [4096, 4096],
  })) {
    const v = viewer()
    v.quality = quality
    const sizes = []
    v.textureLoader = { load(url, ok) {
      sizes.push(Number(new URL(url, 'http://localhost').searchParams.get('maxSize')))
      ok(new T.Texture())
    } }
    const input = packet('diffuse')
    input.shapes[0].header.normalPath = 'normal'
    await v.setPartMesh('outfit:X', input, { visible: true })
    assert.deepEqual(sizes, expected)
  }
})

async function materialFor(header, quality = 'balanced', missing = '') {
  const v = viewer()
  v.quality = quality
  v.bodySkinBrightness = 1
  v.textureLoader = { load(url, ok, progress, fail) {
    const params = new URL(url, 'http://localhost').searchParams
    if (params.get('path') === missing) return fail()
    const tex = new T.Texture()
    tex.userData.usage = params.get('usage')
    ok(tex)
  } }
  const input = packet('base')
  Object.assign(input.shapes[0].header, { opacity: 1 }, header)
  await v.setPartMesh('probe', input, { visible: true })
  return v.partGroups.get('probe').children[0].material
}

test('MSN and specular textures use linear RGB, diffuse stays sRGB', async () => {
  const header = { isSkin: true, normalPath: 'skin_msn.dds', specularPath: 'skin_s.dds' }
  const mat = await materialFor(header)
  assert.equal(mat.normalMapType, T.ObjectSpaceNormalMap)
  assert.equal(mat.normalMap.userData.usage, 'data')
  assert.equal(mat.normalMap.colorSpace, T.NoColorSpace)
  assert.equal(mat.specularColorMap.userData.usage, 'data')
  assert.equal(mat.map.colorSpace, T.SRGBColorSpace)
  const shader = { fragmentShader: T.ShaderLib.physical.fragmentShader }
  mat.onBeforeCompile(shader)
  assert.match(shader.fragmentShader, /vec3\(-sk.x, sk.y, sk.z\)/)
  assert.match(shader.fragmentShader, /skinLight/)
  const low = await materialFor(header, 'low')
  assert.equal(low.normalMap, null)
  assert.equal(low.specularColorMap, null)
})

test('emission uses its own map and missing glow does not illuminate a whole mesh', async () => {
  const h = { glowPath: 'glow', emissiveRgb: [1, 0.2, 0.1], emissiveStrength: 3 }
  const mat = await materialFor(h)
  assert.equal(mat.emissiveMap.colorSpace, T.SRGBColorSpace)
  assert.equal(mat.emissiveIntensity, 3)
  assert.deepEqual(mat.emissive.toArray(), h.emissiveRgb)
  const missing = await materialFor(h, 'balanced', 'glow')
  assert.equal(missing.emissive.getHex(), 0)
  assert.equal(missing.emissiveMap, null)
})

test('hair, leather, fabric and masked metal have distinct responses', async () => {
  assert.ok((await materialFor({ isHair: true })).anisotropy > 0)
  assert.ok((await materialFor({ name: 'leather' })).clearcoat > 0)
  assert.ok((await materialFor({ name: 'linen' })).sheen > 0)
  const metal = await materialFor({ hasEnvMap: true, environmentMaskPath: 'mask' })
  assert.equal(metal.metalnessMap.userData.usage, 'data')
  assert.ok(metal.metalness > 0)
})

test('cutouts use coverage, blended layers respect explicit depth-write overrides', async () => {
  const cutout = await materialFor({ alphaTest: true, alphaThreshold: 0.4 })
  assert.equal(cutout.alphaToCoverage, true)
  assert.equal(cutout.depthWrite, true)
  assert.equal(cutout.transparent, false)
  const glass = await materialFor({ opacity: 0.3 })
  assert.equal(glass.transparent, true)
  assert.equal(glass.depthWrite, false)
  const overlay = await materialFor({ alphaBlend: true, depthWriteOverride: true })
  assert.equal(overlay.depthWrite, true)
  assert.equal(overlay.alphaToCoverage, false)
  assert.ok(overlay.alphaTest >= 0.12)
})

test('UI language honors a saved choice, otherwise follows the system locale', async () => {
  const { preferredLanguage } = await vite.ssrLoadModule('/src/i18n.ts')
  assert.equal(preferredLanguage('', 'zh-CN'), 'zh')
  assert.equal(preferredLanguage('', 'de-DE'), 'en')
  assert.equal(preferredLanguage('a=b; skyrimPreviewLang=en', 'zh-TW'), 'en')
  assert.equal(preferredLanguage('skyrimPreviewLang=zh; a=b', 'en-US'), 'zh')
  assert.equal(preferredLanguage('skyrimPreviewLang=unknown', 'zh'), 'zh')
})
