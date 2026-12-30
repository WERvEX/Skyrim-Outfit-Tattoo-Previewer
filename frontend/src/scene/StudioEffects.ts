import * as THREE from 'three'
import { FullScreenQuad } from 'three/examples/jsm/postprocessing/Pass.js'

const vertexShader = `
  varying vec2 texCoord;
  void main() {
    texCoord = uv;
    gl_Position = vec4(position.xy, 0., 1.);
  }
`

// The first pass thresholds HDR highlights while downsampling. The second pass
// blurs vertically. Both work before tone mapping and never clear the CSS backdrop.
const blurShader = `
  varying vec2 texCoord;
  uniform sampler2D source;
  uniform vec2 stepUV;
  uniform bool extract;
  void main() {
    vec3 sum = vec3(0.);
    float weight = 0.;
    for (int i = -5; i <= 5; i++) {
      float x = float(i);
      float w = exp(-0.12*x*x);
      vec3 c = texture2D(source, texCoord + x * stepUV).rgb;
      float peak = max(c.r, max(c.g, c.b));
      if (extract) c *= smoothstep(0.85, 1.65, peak);
      sum += c * w;
      weight += w;
    }
    gl_FragColor = vec4(sum / weight, 1.);
  }
`

const compositeShader = `
  varying vec2 texCoord;
  uniform sampler2D beauty;
  uniform sampler2D depthMap;
  uniform sampler2D halo;
  uniform bool aoEnabled, bloomEnabled;
  uniform mat4 inverseProjection;
  uniform vec2 focal;
  uniform vec2 pixel;
  vec3 positionAt(vec2 uv) {
    vec4 clip = vec4(uv, texture2D(depthMap, uv).r, 1.);
    vec4 p = inverseProjection * vec4(clip.xyz * 2. - 1., 1.);
    return p.xyz / p.w;
  }

  // Reconstruct view-space geometry from the same depth buffer used by cutouts.
  // Only nearby surfaces above the local tangent plane can darken a pixel.
  float visibility(vec2 uv) {
    vec3 p = positionAt(uv);
    vec3 n = normalize(cross(dFdx(p), dFdy(p)));
    if (texture2D(depthMap, uv).r >= 0.99999) return 1.;
    const float radius = 0.065;
    vec2 extent = min(focal * radius / max(-p.z, 0.01), pixel * 48.);
    vec2 dir = vec2(1.,0.);
    float occ = 0.;
    for (int i = 0; i < 16; i++) {
      vec2 q = uv + dir * extent * (float(i) + 1.) / 16.;
      dir = mat2(-0.73737, 0.67549, -0.67549, -0.73737) * dir;
      vec3 delta = positionAt(q) - p;
      float dist = max(length(delta), 0.0001);
      occ += max(dot(n, delta) / dist - 0.08, 0.) * (1. - smoothstep(0.01, radius, dist));
    }
    return 1. - min(0.45, occ * 0.105);
  }

  void main() {
    vec4 c = texture2D(beauty, texCoord);
    if (aoEnabled) c.rgb *= visibility(texCoord);
    if (bloomEnabled) {
      vec3 glow = texture2D(halo, texCoord).rgb * 0.24;
      c.rgb += glow;
      c.a = max(c.a, min(1., max(glow.r, max(glow.g, glow.b))));
    }
    gl_FragColor = vec4(c.rgb / max(c.a, 0.0001), c.a);
    #include <tonemapping_fragment>
    #include <colorspace_fragment>
    gl_FragColor.rgb *= gl_FragColor.a;
  }
`

export class StudioEffects {
  private target: THREE.WebGLRenderTarget
  private blurTargets: THREE.WebGLRenderTarget[] = []
  private size = new THREE.Vector2()
  private blur = new THREE.ShaderMaterial({
    vertexShader, fragmentShader: blurShader, depthTest: false, depthWrite: false,
    uniforms: { source: { value: null }, stepUV: { value: new THREE.Vector2() }, extract: { value: true } },
  })
  private composite = new THREE.ShaderMaterial({
    vertexShader, fragmentShader: compositeShader, depthTest: false, depthWrite: false,
    uniforms: {
      beauty: { value: null }, depthMap: { value: null }, halo: { value: null },
      aoEnabled: { value: false }, bloomEnabled: { value: false },
      inverseProjection: { value: null }, focal: { value: new THREE.Vector2() }, pixel: { value: new THREE.Vector2() },
    },
  })
  private quad = new FullScreenQuad(this.composite)

  constructor(renderer: THREE.WebGLRenderer, private ao: boolean, private bloom: boolean) {
    const type = renderer.extensions.has('EXT_color_buffer_float') ? THREE.HalfFloatType : THREE.UnsignedByteType
    this.target = new THREE.WebGLRenderTarget(1, 1, {
      type, samples: Math.min(renderer.capabilities.maxSamples, 4),
      depthTexture: new THREE.DepthTexture(1, 1, THREE.UnsignedIntType),
    })
    if (bloom) {
      for (let i = 0; i < 2; i++) this.blurTargets.push(new THREE.WebGLRenderTarget(1, 1, { type, depthBuffer: false }))
    }
  }

  render(renderer: THREE.WebGLRenderer, scene: THREE.Scene, camera: THREE.PerspectiveCamera) {
    const { x: w, y: h } = renderer.getDrawingBufferSize(this.size)
    this.target.setSize(w, h)
    renderer.setRenderTarget(this.target)
    renderer.render(scene, camera)
    if (this.bloom) {
      this.quad.material = this.blur
      const u = this.blur.uniforms
      for (const [i, target] of this.blurTargets.entries()) {
        target.setSize(Math.ceil(w / 4), Math.ceil(h / 4))
        u.source.value = i === 0 ? this.target.texture : this.blurTargets[0].texture
        u.stepUV.value.set(i === 0 ? 1 / target.width : 0, i === 1 ? 1 / target.height : 0)
        u.extract.value = i === 0
        renderer.setRenderTarget(target)
        this.quad.render(renderer)
      }
    }
    const u = this.composite.uniforms
    u.beauty.value = this.target.texture
    u.depthMap.value = this.target.depthTexture
    u.halo.value = this.blurTargets[1]?.texture ?? null
    u.aoEnabled.value = this.ao
    u.bloomEnabled.value = this.bloom
    u.inverseProjection.value = camera.projectionMatrixInverse
    const proj = camera.projectionMatrix.elements
    u.focal.value.set(proj[0] / 2, proj[5] / 2)
    u.pixel.value.set(1 / w, 1 / h)
    this.quad.material = this.composite
    renderer.setRenderTarget(null)
    this.quad.render(renderer)
  }

  dispose() {
    this.target.dispose()
    this.blurTargets.forEach((target) => target.dispose())
    this.composite.dispose()
    this.blur.dispose()
    this.quad.dispose()
  }
}
