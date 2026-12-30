import * as THREE from 'three'
import type { ShapeHeader } from './BinaryMeshParser'

// Skyrim MSN stores the up component in green, unlike the Z-up NIF vertices.
// In viewer space use (-R, G, B), checked against the face, hands, feet and body UVs.
export function configureSurface(
  mat: THREE.MeshStandardMaterial, h: ShapeHeader, skin: boolean, hair: boolean, advanced: boolean,
) {
  const msn = h.modelSpaceNormal || /_msn\.dds$/i.test(h.normalPath ?? '')
  if (msn) mat.normalMapType = THREE.ObjectSpaceNormalMap
  if (skin || msn) {
    mat.customProgramCacheKey = () => 'skyrim-' + Number(msn) + '-' + Number(skin && advanced)
    mat.onBeforeCompile = (shader) => {
      if (msn) {
        shader.fragmentShader = shader.fragmentShader.replace('#include <normal_fragment_maps>', `
          #ifdef USE_NORMALMAP_OBJECTSPACE
            vec3 sk = texture2D(normalMap, vNormalMapUv).rgb * 2.0 - 1.0;
            vec3 mapped = normalMatrix * vec3(-sk.x, sk.y, sk.z);
            #ifdef DOUBLE_SIDED
              mapped *= faceDirection;
            #endif
            // Keep deformed geometry authoritative when the original pose disagrees.
            float alignment = dot(normal, mapped);
            normal = normalize(mix(normal, mapped, 0.78 * smoothstep(0.18, 0.82, alignment)));
          #endif
        `)
      }
      if (skin && advanced) {
        // Warm diffuse wrap around the terminator. Specular still uses the actual N.L.
        const diffuse = 'reflectedLight.directDiffuse += irradiance * BRDF_Lambert( material.diffuseColor );'
        const lighting = THREE.ShaderChunk.lights_physical_pars_fragment.replace(diffuse, `
          float wrap = saturate((dot(geometryNormal, directLight.direction) + 0.28) / 1.28);
          vec3 skinLight = mix(irradiance, directLight.color * wrap, vec3(0.44, 0.19, 0.11));
          reflectedLight.directDiffuse += skinLight * BRDF_Lambert(material.diffuseColor);
        `)
        shader.fragmentShader = shader.fragmentShader.replace('#include <lights_physical_pars_fragment>', lighting)
      }
    }
  }

  if (mat instanceof THREE.MeshPhysicalMaterial && !h.isEye) {
    const gloss = Math.log2(Math.max(2, h.glossiness ?? 32))
    const spec = THREE.MathUtils.clamp(h.specularStrength ?? 0.3, 0, 2)
    mat.specularIntensity = THREE.MathUtils.clamp(0.32 + spec * 0.65, 0.3, 1.25)
    if (hair) {
      if (advanced && !h.isHairAccessory) {
        mat.anisotropy = 0.55
        mat.anisotropyRotation = Math.PI / 2
      }
    } else if (skin) {
      mat.roughness = THREE.MathUtils.clamp(0.75 - gloss * 0.032, 0.48, 0.7)
      mat.specularIntensity = Math.min(mat.specularIntensity, 0.78)
    } else if (!h.hasEnvMap) {
      const name = h.name + ' ' + (h.diffusePath ?? '')
      const leather = /leather|hide|皮革/i.test(name)
      const cloth = /cloth|fabric|linen|velvet|silk|wool|cotton|布料|绒/i.test(name)
      mat.roughness = THREE.MathUtils.clamp(0.91 - gloss * 0.047 - spec * 0.1, 0.32, 0.88)
      mat.metalness = 0
      if (leather) {
        mat.clearcoat = 0.16
        mat.clearcoatRoughness = 0.42
      } else if (cloth && advanced) {
        mat.sheen = 0.35
        mat.sheenRoughness = 0.78
        mat.sheenColor.setRGB(0.52, 0.48, 0.45)
      }
    }
  }
}

export function applyEmission(mat: THREE.MeshStandardMaterial, h: ShapeHeader, map: THREE.Texture | null) {
  if (h.glowPath && !map) return
  if (!h.emissiveRgb && !map) return
  const [r, g, b] = h.emissiveRgb ?? [1, 1, 1]
  mat.emissive.setRGB(r, g, b)
  mat.emissiveIntensity = THREE.MathUtils.clamp(h.emissiveStrength ?? 1, 0, 12)
  mat.emissiveMap = map
}
