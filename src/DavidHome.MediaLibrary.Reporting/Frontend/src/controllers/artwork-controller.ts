import type { ReactiveController, ReactiveControllerHost } from 'lit';
import { artworkLoader } from '../services/artwork-loader';

/** Loads nearby artwork independently of rendering, and cancels offscreen or obsolete requests. */
export class ArtworkController implements ReactiveController {
  url = '';
  failed = false;
  private source = '';
  private visible = false;
  private target?: Element;
  private observer?: IntersectionObserver;
  private request?: AbortController;

  constructor(
    private readonly host: HTMLElement & ReactiveControllerHost,
    private readonly getSource: () => string,
    private readonly selector: string,
  ) {
    host.addController(this);
  }

  hostUpdate(): void {
    const source = this.getSource();
    if (source !== this.source) {
      this.cancel();
      this.source = source;
      this.failed = false;
    }
  }

  hostUpdated(): void {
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
    this.observer?.disconnect();
    this.target = undefined;
    this.visible = false;
    this.cancel();
  }

  rejectImage(source: string): void {
    if (source !== this.url) return;
    this.cancel();
    this.failed = true;
    console.warn('Artwork could not be decoded; showing initials.');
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
    if (!this.source || this.request || this.url || this.failed) return;
    const request = (this.request = new AbortController());
    try {
      const image = await artworkLoader.load(this.source, request.signal);
      if (!request.signal.aborted) {
        this.url = URL.createObjectURL(image);
        this.host.requestUpdate();
      }
    } catch (error) {
      if (!request.signal.aborted) {
        this.failed = true;
        console.warn('Artwork could not be loaded; showing initials.', error);
        this.host.requestUpdate();
      }
    } finally {
      if (this.request === request) this.request = undefined;
    }
  }
}
