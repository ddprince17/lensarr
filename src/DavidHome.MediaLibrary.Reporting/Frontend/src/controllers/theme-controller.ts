import type { ReactiveController, ReactiveControllerHost } from 'lit';
import type { ThemePreference } from '../models/theme-preference';

/** Keeps the browser's theme preference separate from the system's current color scheme. */
export class ThemeController implements ReactiveController {
  private readonly storageKey = 'lens-theme';
  private storage: Storage | null = null;
  private current: ThemePreference = 'system';

  constructor(private readonly host: ReactiveControllerHost) {
    host.addController(this);
  }

  get preference(): ThemePreference {
    return this.current;
  }

  hostConnected(): void {
    try {
      this.storage = window.localStorage;
      this.current = this.parse(this.storage.getItem(this.storageKey));
    } catch (error) {
      if (!(error instanceof DOMException && error.name === 'SecurityError')) throw error;
      this.storage = null;
      this.current = 'system';
    }
    this.apply();
    window.addEventListener('storage', this.storageChanged);
  }

  hostDisconnected(): void {
    window.removeEventListener('storage', this.storageChanged);
  }

  setPreference(preference: ThemePreference): void {
    this.current = preference;
    this.apply();
    try {
      this.storage?.setItem(this.storageKey, preference);
    } catch (error) {
      if (!(
        error instanceof DOMException &&
        (error.name === 'SecurityError' || error.name === 'QuotaExceededError')
      ))
        throw error;
    }
  }

  private readonly storageChanged = (event: StorageEvent): void => {
    if (
      event.storageArea === this.storage &&
      (event.key === this.storageKey || event.key === null)
    ) {
      this.current = this.parse(event.newValue);
      this.apply();
    }
  };

  private parse(value: string | null): ThemePreference {
    return value === 'light' || value === 'dark' ? value : 'system';
  }

  private apply(): void {
    document.documentElement.dataset.theme = this.current;
    this.host.requestUpdate();
  }
}
