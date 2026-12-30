// Queue only cache misses. A shared URL occupies one slot regardless of mesh count.
export class LoadQueue {
  private active = 0
  private waiting: Array<() => void> = []

  constructor(private limit: number) {}

  private generation = 0

  invalidate() { this.generation++ }

  run<T>(load: () => Promise<T | null>): Promise<T | null> {
    const generation = this.generation
    return new Promise((resolve, reject) => {
      const start = async () => {
        this.active++
        try { resolve(await (generation === this.generation ? load() : null)) }
        catch (err) { reject(err) }
        finally {
          this.active--
          this.waiting.shift()?.()
        }
      }
      if (this.active < this.limit) void start()
      else this.waiting.push(start)
    })
  }
}
