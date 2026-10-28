/** Reserves network/server capacity for page data instead of starting every poster at once. */
export class ArtworkLoader {
  private active = 0;
  private readonly queue: {
    source: string;
    signal: AbortSignal;
    resolve: (image: Blob) => void;
    reject: (error: unknown) => void;
    cancel: () => void;
  }[] = [];

  load(source: string, signal: AbortSignal): Promise<Blob> {
    signal.throwIfAborted();
    return new Promise((resolve, reject) => {
      const job = {
        source,
        signal,
        resolve,
        reject,
        cancel: () => {
          const index = this.queue.indexOf(job);
          if (index >= 0) {
            this.queue.splice(index, 1);
            reject(signal.reason);
          }
        },
      };
      signal.addEventListener('abort', job.cancel, { once: true });
      this.queue.push(job);
      this.next();
    });
  }

  private next(): void {
    while (this.active < 2 && this.queue.length) {
      const job = this.queue.shift()!;
      job.signal.removeEventListener('abort', job.cancel);
      ++this.active;
      void this.download(job.source, job.signal)
        .then(job.resolve, job.reject)
        .finally(() => {
          --this.active;
          this.next();
        });
    }
  }

  private async download(source: string, signal: AbortSignal): Promise<Blob> {
    const response = await fetch(source, {
      credentials: 'same-origin',
      priority: 'low',
      signal,
    });
    if (!response.ok) throw new Error(`Artwork request failed (${response.status}).`);
    return response.blob();
  }
}

export const artworkLoader = new ArtworkLoader();
