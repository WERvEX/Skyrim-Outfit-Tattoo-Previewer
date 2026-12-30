import { t } from '../i18n'
export const qualities = {
  low:      { get label() { return t("性能") }, diffuse: 1024, normal: 512,  shadow: 512,  pixelRatio: 1 },
  balanced: { get label() { return t("均衡") }, diffuse: 2048, normal: 1024, shadow: 1024, pixelRatio: 1.75 },
  high:     { get label() { return t("高清") }, diffuse: 4096, normal: 2048, shadow: 2048, pixelRatio: 2 },
  ultra:    { get label() { return t("极致") }, diffuse: 4096, normal: 4096, shadow: 4096, pixelRatio: 2 },
} as const

export type Quality = keyof typeof qualities
