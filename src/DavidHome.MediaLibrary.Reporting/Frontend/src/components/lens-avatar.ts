import { html } from 'lit';
import { LightDomElement } from './light-dom-element';

export class LensAvatar extends LightDomElement {
  static properties = {
    name: { type: String },
    src: { type: String },
    failedSource: { state: true },
  };
  name = '';
  src = '';
  private failedSource = '';

  render() {
    const source = this.src;
    return html`<span class="avatar" aria-hidden="true">
      ${
        this.src && this.failedSource !== this.src
          ? html`<img
              src=${this.src}
              alt=""
              loading="lazy"
              decoding="async"
              @error=${() => {
                this.failedSource = source;
              }}
            />`
          : this.name
              .split(' ')
              .filter(Boolean)
              .slice(0, 2)
              .map((word) => word[0])
              .join('')
      }
    </span>`;
  }
}
customElements.define('lens-avatar', LensAvatar);
