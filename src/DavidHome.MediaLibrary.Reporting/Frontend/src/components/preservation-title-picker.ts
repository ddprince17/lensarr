import { html, nothing } from 'lit';
import { ControllerView } from './controller-view';
import type { PreservationTitlesController } from '../controllers/preservation-titles-controller';
import type { PreservationTitle } from '../models/preservation-title';
import { icon } from '../templates/icon';

/** Searches all titles without blocking the dialog or saving a choice until Add title. */
export class PreservationTitlePicker extends ControllerView<PreservationTitlesController> {
  static properties = {
    ...ControllerView.properties,
    expanded: { state: true },
    activeIndex: { state: true },
  };
  private expanded = false;
  private activeIndex = -1;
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
    this.controller.cancelSearch();
    super.disconnectedCallback();
  }
  override firstUpdated(): void {
    void this.controller.searchTitles('');
  }

  private close(): void {
    this.expanded = false;
    this.activeIndex = -1;
    this.controller.cancelSearch();
  }
  private choose(title: PreservationTitle): void {
    this.controller.choose(title);
    this.close();
  }
  private open(all = false): void {
    this.expanded = true;
    this.activeIndex = -1;
    if (
      !all &&
      !this.controller.state.choice &&
      (this.controller.state.choices.length || this.controller.state.searchLoading) &&
      !this.controller.state.searchError
    )
      return;
    void this.controller.searchTitles(
      all || this.controller.state.choice ? '' : this.controller.state.query,
    );
  }

  private keydown(event: KeyboardEvent): void {
    if (event.isComposing) return;
    if (event.key !== 'Escape' && !(event.target instanceof HTMLInputElement)) return;
    if (event.key === 'Escape' && this.expanded) {
      event.preventDefault();
      event.stopPropagation();
      this.close();
    } else if (event.key === 'ArrowDown' || event.key === 'ArrowUp') {
      event.preventDefault();
      if (!this.expanded) this.open();
      const choices = this.controller.state.choices;
      const step = event.key === 'ArrowDown' ? 1 : -1;
      let next =
        this.activeIndex < 0 ? (step > 0 ? 0 : choices.length - 1) : this.activeIndex + step;
      while (
        next >= 0 &&
        next < choices.length &&
        this.controller.state.selected.some((title) => title.key === choices[next]!.key)
      )
        next += step;
      this.activeIndex = next >= 0 && next < choices.length ? next : this.activeIndex;
      void this.updateComplete.then(() =>
        this.querySelector(`#preservation-title-option-${this.activeIndex}`)?.scrollIntoView({
          block: 'nearest',
        }),
      );
    } else if (event.key === 'Enter') {
      event.preventDefault();
      if (this.expanded) {
        const title =
          this.controller.state.choices[
            this.activeIndex >= 0
              ? this.activeIndex
              : this.controller.state.choices.findIndex(
                  (choice) =>
                    !this.controller.state.selected.some((selected) => selected.key === choice.key),
                )
          ];
        if (title) this.choose(title);
      } else if (this.controller.state.choice) this.add();
    } else if (event.key === 'Tab') this.close();
  }

  private add(): void {
    this.controller.addChoice();
    this.expanded = false;
    this.activeIndex = -1;
    this.suppressFocusOpen = true;
    this.querySelector<HTMLInputElement>('input')?.focus();
    this.suppressFocusOpen = false;
  }

  render() {
    const state = this.controller.state;
    return html`<div
      class="rule-add-condition"
      @keydown=${this.keydown}
      @focusout=${(event: FocusEvent) => {
        if (!this.pendingOutsideClick && !this.contains(event.relatedTarget as Node)) this.close();
      }}
    >
      <label for="preservation-title-search">Add an individual title</label>
      <div class="rule-picker-line">
        <div class="rule-picker-input">
          <input
            id="preservation-title-search"
            role="combobox"
            autocomplete="off"
            maxlength="300"
            placeholder="Search all titles…"
            aria-label="Search all titles"
            aria-autocomplete="list"
            aria-expanded=${this.expanded}
            aria-controls="preservation-title-options"
            aria-activedescendant=${this.expanded && this.activeIndex >= 0 ? `preservation-title-option-${this.activeIndex}` : nothing}
            .value=${state.query}
            @focus=${() => {
              if (!this.expanded && !this.suppressFocusOpen) this.open();
            }}
            @input=${(event: Event) => {
              this.expanded = true;
              this.activeIndex = -1;
              this.controller.queueSearch((event.target as HTMLInputElement).value);
            }}
          />
          <button
            type="button"
            class="icon-button"
            aria-label="Show available titles"
            aria-controls="preservation-title-options"
            aria-expanded=${this.expanded}
            @pointerdown=${(event: PointerEvent) => event.preventDefault()}
            @click=${() => {
              const expanded = this.expanded;
              this.querySelector<HTMLInputElement>('input')?.focus();
              if (expanded && !state.query) this.close();
              else this.open(true);
            }}
          >
            ${icon('chevron')}
          </button>
        </div>
        <button
          type="button"
          class="button"
          ?disabled=${!state.choice || state.selectionLoading || state.selected.length >= this.controller.maximumTitles}
          @click=${this.add}
        >
          ${icon('plus')}Add title
        </button>
      </div>
      ${state.choice ? html`<p class="field-help">Selected: ${state.choice.title}${state.choice.year ? ` (${state.choice.year})` : ''} · ${state.choice.kind === 'series' ? 'TV series' : 'Movie'}. Choose Add title to include it.</p>` : nothing}
      ${
        this.expanded
          ? html`<div class="rule-picker-popup" aria-busy=${state.searchLoading}>
              <ul id="preservation-title-options" role="listbox" aria-label="Available titles">
                ${state.choices.map((title, index) => {
                  const added = state.selected.some((selected) => selected.key === title.key);
                  return html`<li role="presentation">
                    <button
                      type="button"
                      role="option"
                      tabindex="-1"
                      id=${`preservation-title-option-${index}`}
                      aria-selected=${this.activeIndex === index}
                      ?disabled=${added}
                      @pointerdown=${(event: PointerEvent) => event.preventDefault()}
                      @click=${() => this.choose(title)}
                    >
                      <span
                        ><strong>${title.title}</strong
                        ><small class="block muted"
                          >${title.year ?? 'Year unknown'} ·
                          ${title.kind === 'series' ? 'TV series' : 'Movie'}${added ? ' · Already added' : ''}</small
                        ></span
                      >
                    </button>
                  </li>`;
                })}
              </ul>
              ${state.searchLoading ? html`<p class="field-help flex items-center gap-2" role="status"><span class="spinner sync-spinner"></span>Searching titles…</p>` : nothing}
              ${state.searchError ? html`<div class="error" role="alert">${state.searchError}<button type="button" class="button small" @click=${() => this.controller.searchTitles(state.query)}>Retry search</button></div>` : nothing}
              ${!state.searchLoading && !state.searchError && !state.choices.length ? html`<p class="field-help">No matching titles. Try a different title or sync your library.</p>` : nothing}
              ${
                state.hasMore && !state.searchError
                  ? html`<button
                      type="button"
                      class="button small title-load-more"
                      ?disabled=${state.searchLoading}
                      @click=${() => {
                        this.querySelector<HTMLInputElement>('input')?.focus();
                        void this.controller.searchTitles(state.query, true);
                      }}
                    >
                      Load more titles
                    </button>`
                  : nothing
              }
            </div>`
          : nothing
      }
    </div>`;
  }
}
customElements.define('preservation-title-picker', PreservationTitlePicker);
