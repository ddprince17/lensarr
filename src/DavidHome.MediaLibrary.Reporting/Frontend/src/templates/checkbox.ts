import { html } from 'lit';
export function checkbox(label: string, value: boolean, update: (value: boolean) => void) {
  return html`<label class="check-label"
    ><input
      type="checkbox"
      .checked=${value}
      @change=${(e: Event) => update((e.target as HTMLInputElement).checked)}
    />${label}</label
  >`;
}
