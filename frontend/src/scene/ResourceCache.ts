interface Entry<T> {
  promise: Promise<T | null>
  value?: T
  bytes: number
  refs: number
}

// Map iteration order is LRU order. Active owners may exceed the soft budget.
export class ResourceCache<T extends object> {
  private entries = new Map<string, Entry<T>>()
  private bytes = 0

  constructor(
    private budget: number,
    private measure: (value: T) => number,
    private dispose?: (value: T) => void,
  ) {}

  get sizeBytes() { return this.bytes }

  acquire(key: string, load: () => Promise<T | null>, owner?: Set<() => void>) {
    let entry = this.entries.get(key)
    if (entry) {
      this.entries.delete(key)
    } else {
      const created: Entry<T> = {
        refs: 0,
        bytes: 0,
        promise: load().then((value) => {
          if (this.entries.get(key) !== created) {
            if (value) this.dispose?.(value)
            return null
          }
          if (!value) {
            this.entries.delete(key)
            return null
          }
          created.value = value
          created.bytes = this.measure(value)
          this.bytes += created.bytes
          this.trim()
          return value
        }, (error) => {
          if (this.entries.get(key) === created) this.entries.delete(key)
          throw error
        }),
      }
      entry = created
    }
    this.entries.set(key, entry)
    if (owner) {
      entry.refs++
      owner.add(() => {
        entry.refs--
        this.trim()
      })
    }
    return entry.promise
  }

  trim(limit = this.budget) {
    const before = this.bytes
    if (this.bytes <= limit) return 0
    for (const [key, entry] of this.entries) {
      if (entry.refs || !entry.value) continue
      this.entries.delete(key)
      this.bytes -= entry.bytes
      this.dispose?.(entry.value)
      if (this.bytes <= limit) break
    }
    return before - this.bytes
  }

  clear() {
    for (const entry of this.entries.values()) {
      if (entry.value) this.dispose?.(entry.value)
    }
    this.entries.clear()
    this.bytes = 0
  }
}
