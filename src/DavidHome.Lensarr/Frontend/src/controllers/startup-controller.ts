import type { StartupStatus } from '../models/startup-status';
import { api } from '../services/api-client';

/** One bounded polling request at a time, independent of sign-in and feature activity. */
export class StartupController {
  state: StartupStatus | null = null;
  error = false;
  loading = false;
  private active = false;
  private identityNotified = false;
  private readyNotified = false;
  private hasOpened = false;
  private failures = 0;
  private timer?: ReturnType<typeof setTimeout>;
  private request?: AbortController;

  constructor(
    private readonly changed: () => void,
    private readonly identityAvailable: (signal: AbortSignal) => Promise<void>,
    private readonly applicationAvailable: (first: boolean, signal: AbortSignal) => Promise<void>,
  ) {}

  connect(): void {
    this.active = true;
    void this.check();
  }

  disconnect(): void {
    this.active = false;
    clearTimeout(this.timer);
    this.request?.abort();
  }

  preparing(): void {
    this.active = true;
    this.state = null;
    this.identityNotified = false;
    this.readyNotified = false;
    this.changed();
    void this.check();
  }

  async check(): Promise<void> {
    if (!this.active || this.loading) return;
    clearTimeout(this.timer);
    this.loading = true;
    this.error = false;
    const request = new AbortController();
    this.request = request;
    const timeout = setTimeout(() => request.abort(), 5000);
    try {
      const state = await api<StartupStatus>('/startup', 'GET', undefined, request.signal);
      if (!this.active || request.signal.aborted) return;
      this.state = state;
      if (state.ready && !this.readyNotified) {
        await this.applicationAvailable(!this.hasOpened, request.signal);
        this.hasOpened = true;
        this.readyNotified = true;
        this.identityNotified = true;
      } else if (state.identityReady && !this.identityNotified) {
        await this.identityAvailable(request.signal);
        this.identityNotified = true;
      }
      this.failures = 0;
    } catch {
      if (this.active) {
        this.error = true;
        ++this.failures;
      }
    } finally {
      clearTimeout(timeout);
      this.loading = false;
      this.request = undefined;
      if (this.active) {
        this.changed();
        if (
          this.failures < 5 &&
          (this.error || !this.state || ['pending', 'running'].includes(this.state.status))
        ) {
          this.timer = setTimeout(
            () => void this.check(),
            Math.min(2000 * 2 ** this.failures, 15000),
          );
        }
      }
    }
  }
}
