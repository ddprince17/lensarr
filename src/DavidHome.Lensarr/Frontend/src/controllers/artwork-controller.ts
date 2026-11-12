import type { ReactiveController, ReactiveControllerHost } from 'lit';
import { artworkLoader } from '../services/artwork-loader';

/** Loads nearby artwork independently of rendering, and cancels offscreen or obsolete requests. */
export class ArtworkController implements ReactiveController {
  url = '';
  failed = false;
  private source = '';
  private sources: string[] = [];
  private signature = '';
  private sourceIndex = 0;
  private connected = true;
  private visible = false;
  private target?: Element;
  private observer?: IntersectionObserver;
  private request?: AbortController;

  constructor(
    private readonly host: HTMLElement & ReactiveControllerHost,
    private readonly getSource: () => string | readonly string[],
    private readonly selector: string,
  ) {
    host.addController(this);
  }

  hostConnected(): void {
    this.connected = true;
    this.host.requestUpdate();
  }

  hostUpdate(): void {
    const value = this.getSource();
    const sources = [
      ...new Set((typeof value === 'string' ? [value] : value).filter(Boolean)),
    ].slice(0, 6);
    const signature = JSON.stringify(sources);
    if (signature !== this.signature) {
      this.cancel();
      this.signature = signature;
      this.sources = sources;
      this.sourceIndex = 0;
      this.source = sources[0] ?? '';
      this.failed = false;
    }
  }

  hostUpdated(): void {
    if (!this.connected) return;
    // Light-DOM hosts use display: contents; observe their visible image box instead.
    const target = this.host.querySelector(this.selector);
    if (target && target !== this.target) {
      this.observer?.disconnect();
      this.target = target;
      if (typeof IntersectionObserver === 'undefined') {
        this.visible = true;
      } else {
        this.observer = new IntersectionObserver(
          (entries) => {
            this.visible = entries.some((entry) => entry.isIntersecting);
            if (this.visible) void this.load();
            else this.cancel();
          },
          { rootMargin: '200px' },
        );
        this.observer.observe(target);
      }
    }
    if (this.visible) void this.load();
  }

  hostDisconnected(): void {
    this.connected = false;
    this.observer?.disconnect();
    this.target = undefined;
    this.visible = false;
    this.cancel();
  }

  rejectImage(source: string): void {
    if (source !== this.url) return;
    this.nextSource('Artwork could not be decoded; showing initials.');
  }

  private nextSource(message: string, error?: unknown): void {
    this.cancel();
    this.source = this.sources[++this.sourceIndex] ?? '';
    this.failed = !this.source;
    if (this.failed) console.warn(message, ...(error ? [error] : []));
    this.host.requestUpdate();
  }

  private cancel(): void {
    this.request?.abort();
    this.request = undefined;
    if (this.url) {
      URL.revokeObjectURL(this.url);
      this.url = '';
      this.host.requestUpdate();
    }
  }

  private async load(): Promise<void> {
    if (!this.connected || !this.source || this.request || this.url || this.failed) return;
    const request = (this.request = new AbortController());
    try {
      const image = await artworkLoader.load(this.source, request.signal);
      if (!request.signal.aborted) {
        this.url = URL.createObjectURL(image);
        this.host.requestUpdate();
      }
    } catch (error) {
      if (!request.signal.aborted) {
        this.nextSource('Artwork could not be loaded; showing initials.', error);
      }
    } finally {
      if (this.request === request) this.request = undefined;
    }
  }
}
