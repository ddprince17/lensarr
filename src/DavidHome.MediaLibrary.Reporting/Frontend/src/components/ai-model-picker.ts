import { html, nothing } from 'lit';
import { LightDomElement } from './light-dom-element';
import { openAiModels } from '../models/openai-models';
import { icon } from '../templates/icon';

/** One editable model ID with searchable suggestions and an explicit full-list dropdown. */
export class AiModelPicker extends LightDomElement {
  static properties = {
    value: { type: String },
    required: { type: Boolean },
    disabled: { type: Boolean },
  };
  value = '';
  required = false;
  disabled = false;
  private expanded = false;
  private showAll = true;
  private activeIndex = -1;
  private above = false;
  private popupHeight = 240;
  private readonly outside = (event: PointerEvent) => {
    if (!this.contains(event.target as Node)) this.close();
  };
  private readonly reposition = () => {
    if (this.expanded) {
      this.position();
      this.requestUpdate();
    }
  };
  private readonly scrolled = (event: Event) => {
    if (!(event.target instanceof Node && this.contains(event.target))) this.reposition();
  };

  override connectedCallback(): void {
    super.connectedCallback();
    document.addEventListener('pointerdown', this.outside);
    document.addEventListener('scroll', this.scrolled, true);
    window.addEventListener('resize', this.reposition);
    window.visualViewport?.addEventListener('resize', this.reposition);
    window.visualViewport?.addEventListener('scroll', this.reposition);
  }

  override disconnectedCallback(): void {
    document.removeEventListener('pointerdown', this.outside);
    document.removeEventListener('scroll', this.scrolled, true);
    window.removeEventListener('resize', this.reposition);
    window.visualViewport?.removeEventListener('resize', this.reposition);
    window.visualViewport?.removeEventListener('scroll', this.reposition);
    super.disconnectedCallback();
  }

  protected override willUpdate(): void {
    if (this.disabled) {
      this.expanded = false;
      this.activeIndex = -1;
    }
  }

  private get candidates() {
    const query = this.value.trim().toLocaleLowerCase();
    return openAiModels.filter(
      (model) =>
        this.showAll || !query || `${model.id} ${model.label}`.toLocaleLowerCase().includes(query),
    );
  }

  private position(): void {
    const control = this.querySelector('.model-picker-input')?.getBoundingClientRect();
    if (!control) return;
    const viewport = window.visualViewport;
    const top = viewport?.offsetTop ?? 0;
    const bottom = top + (viewport?.height ?? window.innerHeight);
    const below = Math.max(0, bottom - control.bottom - 12);
    const above = Math.max(0, control.top - top - 12);
    const desired = Math.min(240, Math.max(56, this.candidates.length * 64));
    this.above = below < desired && above > below;
    this.popupHeight = Math.max(40, Math.min(desired, this.above ? above : below));
  }

  private open(showAll: boolean): void {
    if (this.disabled) return;
    this.expanded = true;
    this.showAll = showAll;
    this.activeIndex = -1;
    this.position();
    this.requestUpdate();
  }

  private close(): void {
    if (!this.expanded) return;
    this.expanded = false;
    this.activeIndex = -1;
    this.requestUpdate();
  }

  private change(value: string): void {
    this.value = value;
    this.dispatchEvent(
      new CustomEvent<string>('model-change', {
        detail: value,
        bubbles: true,
        composed: true,
      }),
    );
  }

  private choose(value: string): void {
    if (this.disabled) return;
    this.change(value);
    this.querySelector<HTMLInputElement>('#openai-model')?.focus();
    this.close();
  }

  private keydown(event: KeyboardEvent): void {
    if (event.isComposing || this.disabled) return;
    if (event.key === 'Escape' && this.expanded) {
      event.preventDefault();
      event.stopPropagation();
      this.close();
    } else if (event.key === 'ArrowDown' || event.key === 'ArrowUp') {
      event.preventDefault();
      if (!this.expanded) this.open(true);
      const last = this.candidates.length - 1;
      this.activeIndex =
        this.activeIndex < 0
          ? event.key === 'ArrowDown'
            ? Math.min(0, last)
            : last
          : Math.max(0, Math.min(last, this.activeIndex + (event.key === 'ArrowDown' ? 1 : -1)));
      this.requestUpdate();
      void this.updateComplete.then(() =>
        this.querySelector(`#openai-model-option-${this.activeIndex}`)?.scrollIntoView({
          block: 'nearest',
        }),
      );
    } else if (event.key === 'Enter' && this.expanded) {
      event.preventDefault();
      const selected = this.candidates[this.activeIndex];
      if (selected) this.choose(selected.id);
      else this.close();
    } else if (event.key === 'Tab') this.close();
  }

  private renderChoices() {
    const candidates = this.candidates;
    return html`<ul
      id="openai-model-options"
      role="listbox"
      aria-label="OpenAI model suggestions"
      class=${`model-options${this.above ? ' model-options-above' : ''}`}
      style=${`max-height:${this.popupHeight}px`}
    >
      ${candidates.map(
        (model, index) =>
          html`<li
            id=${`openai-model-option-${index}`}
            role="option"
            data-model-id=${model.id}
            class=${`model-option${index === this.activeIndex ? ' active' : ''}`}
            aria-selected=${model.id === this.value}
            @pointerdown=${(event: PointerEvent) => event.preventDefault()}
            @click=${() => this.choose(model.id)}
          >
            <strong>${model.label}</strong>
            <div class="muted mt-1">${model.id}</div>
          </li>`,
      )}
      ${candidates.length ? nothing : html`<li class="model-option muted" role="presentation">No matching suggestions. You can keep your custom model ID.</li>`}
    </ul>`;
  }

  render() {
    const candidates = this.candidates;
    return html`<div class="field">
      <label for="openai-model">OpenAI model</label>
      <div
        class="model-picker"
        @focusout=${(event: FocusEvent) => {
          if (!this.contains(event.relatedTarget as Node | null)) this.close();
        }}
      >
        <div class="model-picker-input">
          <input
            id="openai-model"
            role="combobox"
            autocomplete="off"
            maxlength="200"
            placeholder="Search models or enter a model ID"
            aria-autocomplete="list"
            aria-controls="openai-model-options"
            aria-describedby="openai-model-help"
            aria-expanded=${this.expanded}
            aria-activedescendant=${this.expanded && candidates[this.activeIndex] ? `openai-model-option-${this.activeIndex}` : nothing}
            .value=${this.value}
            ?required=${this.required}
            ?disabled=${this.disabled}
            @focus=${() => {
              if (!this.expanded) this.open(true);
            }}
            @input=${(event: Event) => {
              this.change((event.target as HTMLInputElement).value);
              this.open(false);
            }}
            @keydown=${(event: KeyboardEvent) => this.keydown(event)}
          />
          <button
            type="button"
            class="button small"
            tabindex="-1"
            aria-label="Show OpenAI models"
            aria-controls="openai-model-options"
            aria-expanded=${this.expanded}
            ?disabled=${this.disabled}
            @pointerdown=${(event: PointerEvent) => event.preventDefault()}
            @click=${() => {
              const next = !this.expanded || !this.showAll;
              this.querySelector<HTMLInputElement>('#openai-model')?.focus();
              if (next) this.open(true);
              else this.close();
            }}
          >
            ${icon('chevron')}
          </button>
        </div>
        ${this.expanded ? this.renderChoices() : nothing}
      </div>
      <div class="field-help" id="openai-model-help">
        Browse with the arrow or type to search. You can also enter any model ID, including a
        snapshot or fine-tuned model. It must be available to your account and support Responses API
        Structured Outputs.
      </div>
    </div>`;
  }
}
customElements.define('ai-model-picker', AiModelPicker);
