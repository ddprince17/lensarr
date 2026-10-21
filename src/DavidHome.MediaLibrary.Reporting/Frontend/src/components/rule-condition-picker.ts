import { html, nothing } from 'lit';
import { LightDomElement } from './light-dom-element';
import type { RuleOption } from '../models/rule-option';
import { searchRuleOptions } from '../utils/rule-options';
import { icon } from '../templates/icon';
import { uid } from '../utils/uid';

/** A keyboard-accessible, searchable metadata list with an explicit Add action. */
export class RuleConditionPicker extends LightDomElement {
  static properties = {
    options: { attribute: false },
    disabled: { type: Boolean },
    query: { state: true },
    showAll: { state: true },
    selected: { state: true },
    expanded: { state: true },
    activeIndex: { state: true },
  };
  options: RuleOption[] = [];
  disabled = false;
  private query = '';
  private selected: RuleOption | null = null;
  private expanded = false;
  private showAll = false;
  private activeIndex = -1;
  private readonly controlId = `rule-picker-${uid()}`;
  private pendingOutsideClick = false;
  private suppressFocusOpen = false;
  private readonly outside = (event: PointerEvent) => {
    this.pendingOutsideClick = !this.contains(event.target as Node);
  };
  private readonly outsideClick = () => {
    if (this.pendingOutsideClick) this.close();
    this.pendingOutsideClick = false;
  };

  override connectedCallback(): void {
    super.connectedCallback();
    document.addEventListener('pointerdown', this.outside);
    document.addEventListener('click', this.outsideClick);
  }
  override disconnectedCallback(): void {
    document.removeEventListener('pointerdown', this.outside);
    document.removeEventListener('click', this.outsideClick);
    super.disconnectedCallback();
  }

  private get candidates(): RuleOption[] {
    return searchRuleOptions(this.options, this.showAll ? '' : this.query);
  }
  private close(): void {
    this.expanded = false;
    this.activeIndex = -1;
  }
  private choose(option: RuleOption): void {
    this.selected = option;
    this.query = `${option.category} ${option.label}`;
    this.close();
  }
  private add(): void {
    if (!this.selected || this.disabled) return;
    this.dispatchEvent(
      new CustomEvent<RuleOption>('condition-add', {
        detail: this.selected,
        bubbles: true,
        composed: true,
      }),
    );
    this.selected = null;
    this.query = '';
    this.close();
    this.suppressFocusOpen = true;
    this.querySelector<HTMLInputElement>('input')?.focus();
    this.suppressFocusOpen = false;
  }

  private keydown(event: KeyboardEvent): void {
    if (event.isComposing || this.disabled) return;
    if (event.key === 'Escape' && this.expanded) {
      event.preventDefault();
      event.stopPropagation();
      this.close();
    } else if (event.key === 'ArrowDown' || event.key === 'ArrowUp') {
      event.preventDefault();
      if (!this.expanded) {
        this.expanded = true;
        this.showAll = !this.query;
      }
      const last = Math.min(99, this.candidates.length - 1);
      this.activeIndex =
        this.activeIndex < 0
          ? event.key === 'ArrowDown'
            ? Math.min(0, last)
            : last
          : Math.max(0, Math.min(last, this.activeIndex + (event.key === 'ArrowDown' ? 1 : -1)));
      void this.updateComplete.then(() =>
        this.querySelector(`#${this.controlId}-option-${this.activeIndex}`)?.scrollIntoView({
          block: 'nearest',
        }),
      );
    } else if (event.key === 'Enter') {
      event.preventDefault();
      const candidate = this.candidates[Math.max(0, this.activeIndex)];
      if (this.expanded && candidate) this.choose(candidate);
      else if (this.selected) this.add();
    } else if (event.key === 'Tab') this.close();
  }

  render() {
    const candidates = this.candidates;
    return html`<div
      class="rule-add-condition"
      @keydown=${this.keydown}
      @focusout=${(event: FocusEvent) => {
        if (!this.pendingOutsideClick && !this.contains(event.relatedTarget as Node)) this.close();
      }}
    >
      <label for=${this.controlId}>Add a condition</label>
      <div class="rule-picker-line">
        <div class="rule-picker-input">
          <input
            id=${this.controlId}
            role="combobox"
            autocomplete="off"
            placeholder="Search Genre Ani, Tag Kids, Library Movies…"
            aria-label="Find a metadata condition"
            aria-autocomplete="list"
            aria-expanded=${this.expanded && !this.disabled}
            aria-controls=${`${this.controlId}-choices`}
            aria-activedescendant=${this.expanded && this.activeIndex >= 0 ? `${this.controlId}-option-${this.activeIndex}` : nothing}
            .value=${this.query}
            ?disabled=${this.disabled}
            @focus=${() => {
              if (!this.disabled && !this.suppressFocusOpen) {
                this.showAll = false;
                this.expanded = true;
              }
            }}
            @input=${(event: Event) => {
              this.query = (event.target as HTMLInputElement).value;
              this.selected = null;
              this.showAll = false;
              this.expanded = true;
              this.activeIndex = -1;
            }}
          />
          <button
            type="button"
            class="icon-button"
            aria-label="Show metadata conditions"
            aria-expanded=${this.expanded && !this.disabled}
            aria-controls=${`${this.controlId}-choices`}
            ?disabled=${this.disabled}
            @pointerdown=${(event: PointerEvent) => event.preventDefault()}
            @click=${() => {
              const expand = !this.expanded || !this.showAll;
              this.suppressFocusOpen = true;
              this.querySelector<HTMLInputElement>('input')?.focus();
              this.suppressFocusOpen = false;
              this.showAll = true;
              this.expanded = expand;
              this.activeIndex = -1;
            }}
          >
            ${icon('chevron')}
          </button>
        </div>
        <button
          type="button"
          class="button"
          ?disabled=${this.disabled || !this.selected}
          @click=${this.add}
        >
          ${icon('plus')}Add condition
        </button>
      </div>
      ${
        this.expanded && !this.disabled
          ? html`<div class="rule-picker-popup">
              <ul id=${`${this.controlId}-choices`} role="listbox" aria-label="Metadata conditions">
                ${candidates.slice(0, 100).map(
                  (option, index) =>
                    html`<li role="presentation">
                      <button
                        type="button"
                        role="option"
                        tabindex="-1"
                        id=${`${this.controlId}-option-${index}`}
                        aria-selected=${this.activeIndex === index}
                        @pointerdown=${(event: PointerEvent) => event.preventDefault()}
                        @click=${() => this.choose(option)}
                      >
                        <span class="tag">${option.category}</span><span>${option.label}</span>
                      </button>
                    </li>`,
                )}
              </ul>
              ${!candidates.length ? html`<p class="field-help">No matching imported metadata. Try a shorter prefix or sync your library.</p>` : candidates.length > 100 ? html`<p class="field-help">Showing 100 of ${candidates.length} choices. Type a category or value to narrow the list.</p>` : nothing}
            </div>`
          : nothing
      }
    </div>`;
  }
}
customElements.define('rule-condition-picker', RuleConditionPicker);
