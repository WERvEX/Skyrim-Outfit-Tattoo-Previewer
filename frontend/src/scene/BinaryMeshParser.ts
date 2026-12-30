export interface ShapeHeader {
  name: string
  vertexCount: number
  indexCount: number
  positionOffset: number
  normalOffset: number
  uvOffset: number
  indexOffset: number
  diffusePath?: string
  normalPath?: string
  modelSpaceNormal?: boolean
  environmentMaskPath?: string
  emissiveRgb?: [number, number, number]
  emissiveStrength?: number
  glowPath?: string
  specularPath?: string
  tintMaskPath?: string
  alphaMaskPath?: string
  skinZone?: string
  isSkin: boolean
  isHair?: boolean
  isHairAccessory?: boolean
  isEye?: boolean
  doubleSided: boolean
  alphaTest: boolean
  alphaThreshold: number
  alphaBlend: boolean
  opacity: number
  depthWriteOverride?: boolean
  renderOrder?: number
  glossiness?: number
  specularStrength?: number
  hasEnvMap?: boolean
  envMapScale?: number
  tintHex?: string
  tintRgb?: [number, number, number]
  appliedMorphCount: number
  skinned: boolean
}

export interface MeshBundleHeader {
  meshPath: string
  source: string
  preset?: string
  weight: number
  usedWeightInterpolation: boolean
  triPath?: string
  totalAppliedMorphs: number
  hhOffset: number
  slotsMask?: number
  boundsMin: [number, number, number]
  boundsMax: [number, number, number]
  shapes: ShapeHeader[]
}

export interface ParsedShape {
  header: ShapeHeader
  positions: Float32Array
  normals: Float32Array
  uvs: Float32Array
  indices: Uint32Array
}

export interface ParsedMeshPacket {
  header: MeshBundleHeader
  shapes: ParsedShape[]
}

const textDecoder = new TextDecoder('utf-8')

export function parseBinaryMeshPacket(buffer: ArrayBuffer): ParsedMeshPacket {
  if (buffer.byteLength < 8) {
    throw new Error('Invalid mesh packet: too short')
  }

  const view = new DataView(buffer)
  const jsonPaddedLen = view.getUint32(0, true)
  const dataBase = 4 + jsonPaddedLen
  if (dataBase > buffer.byteLength) {
    throw new Error('Invalid mesh packet: truncated header')
  }

  const jsonBytes = new Uint8Array(buffer, 4, jsonPaddedLen)
  const jsonStr = textDecoder.decode(jsonBytes).trim()
  const header = JSON.parse(jsonStr) as MeshBundleHeader

  const shapes: ParsedShape[] = header.shapes.map((sh) => {
    const posLen = sh.vertexCount * 3
    const uvLen = sh.vertexCount * 2
    const positions = new Float32Array(buffer, dataBase + sh.positionOffset, posLen)
    const normals = new Float32Array(buffer, dataBase + sh.normalOffset, posLen)
    const uvs = new Float32Array(buffer, dataBase + sh.uvOffset, uvLen)
    const indices = new Uint32Array(buffer, dataBase + sh.indexOffset, sh.indexCount)
    return { header: sh, positions, normals, uvs, indices }
  })

  return { header, shapes }
}
