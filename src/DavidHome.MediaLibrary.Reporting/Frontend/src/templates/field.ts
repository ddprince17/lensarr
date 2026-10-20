import { html, nothing } from 'lit';
export function field(
  label: string,
  value: string | number | null | undefined,
  update: (value: string) => void,
  type = 'text',
  help = '',
  required = false,
  placeholder = '',
  readOnly = false,
) {
  const id = 'field-' + label.toLowerCase().replace(/[^a-z0-9]+/g, '-');
  return html`<div class="field">
    <label for=${id}>${label}</label
    ><input
      id=${id}
      type=${type}
      .value=${String(value ?? '')}
      ?required=${required}
      ?readonly=${readOnly}
      placeholder=${placeholder || nothing}
      @input=${(e: Event) => update((e.target as HTMLInputElement).value)}
    />${help ? html`<div class="field-help">${help}</div>` : nothing}
  </div>`;
}
