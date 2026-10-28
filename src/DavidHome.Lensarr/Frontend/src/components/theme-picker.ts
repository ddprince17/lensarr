import { html } from 'lit';
import type { ThemePreference } from '../models/theme-preference';
import { WorkspaceView } from './workspace-view';

/** A keyboard-accessible theme preference shared by authentication and workspace views. */
export class ThemePicker extends WorkspaceView {
  render() {
    return html`<label class="theme-picker">
      <span>Theme</span>
      <select
        aria-label="Theme"
        .value=${this.workspace.theme.preference}
        @change=${(event: Event) =>
          this.workspace.theme.setPreference(
            (event.target as HTMLSelectElement).value as ThemePreference,
          )}
      >
        <option value="system">System</option>
        <option value="light">Light</option>
        <option value="dark">Dark</option>
      </select>
    </label>`;
  }
}
customElements.define('theme-picker', ThemePicker);
