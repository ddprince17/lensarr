import { html, nothing } from 'lit';
import { LightDomElement } from './light-dom-element';
import type { WorkspaceHost } from '../models/workspace-host';
import type { Person } from '../models/person';
import { PersonPickerController } from '../controllers/person-picker-controller';
import { icon } from '../templates/icon';
import './listing-pagination';

/** Basic identity lookup; opening a selector never loads every person's watch history. */
export class PersonPicker extends LightDomElement {
  static properties = {
    workspace: { attribute: false },
    label: {},
    value: {},
    selectedName: {},
    excludeId: {},
    expanded: { state: true },
    query: { state: true },
    revision: { state: true },
  };
  workspace!: WorkspaceHost;
  label = 'Person';
  value = '';
  selectedName = '';
  excludeId = '';
  onSelect: (id: string) => void = () => {};
  private expanded = false;
  private query = '';
  private revision = 0;
  private listing?: PersonPickerController;

  override firstUpdated(): void {
    const host = {
      ...this.workspace,
      addController() {},
      requestUpdate: () => {
        ++this.revision;
        this.requestUpdate();
      },
    } as unknown as WorkspaceHost;
    this.listing = new PersonPickerController(host);
  }
  override disconnectedCallback(): void {
    this.listing?.cancel();
    super.disconnectedCallback();
  }
  private open() {
    this.expanded = !this.expanded;
    if (this.expanded) void this.listing?.load(new URLSearchParams({ search: this.query }));
  }
  private choose(person: Person) {
    this.value = person.id;
    this.selectedName = person.name;
    this.query = '';
    this.expanded = false;
    this.onSelect(person.id);
  }
  render() {
    return html`<div class="field profile-picker">
      <label>${this.label}</label>
      <div class="flex gap-2">
        <input
          type="search"
          aria-label=${`Search ${this.label.toLocaleLowerCase()}`}
          placeholder=${this.selectedName || 'Search names or email…'}
          .value=${this.query}
          @input=${(event: Event) => {
            this.query = (event.target as HTMLInputElement).value;
            this.expanded = true;
            this.listing?.queue(new URLSearchParams({ search: this.query }));
          }}
          @keydown=${(event: KeyboardEvent) => {
            if (event.key === 'Escape' && this.expanded) {
              event.preventDefault();
              event.stopPropagation();
              this.expanded = false;
              this.listing?.cancel();
            }
          }}
        />
        <button
          type="button"
          class="button small"
          aria-label=${`Show ${this.label.toLocaleLowerCase()} choices`}
          aria-expanded=${this.expanded}
          @click=${() => this.open()}
        >
          ${icon('chevron')}
        </button>
        ${
          this.value
            ? html`<button
                type="button"
                class="button small"
                @click=${() => {
                  this.value = '';
                  this.selectedName = '';
                  this.onSelect('');
                }}
              >
                Clear
              </button>`
            : nothing
        }
      </div>
      ${this.value ? html`<small class="field-help">Selected: ${this.selectedName || 'Linked profile'}</small>` : nothing}
      ${this.expanded && this.listing ? html`<div class="profile-picker-results" aria-label=${`${this.label} choices`}>${this.listing.state.items.filter((person) => person.id !== this.excludeId).map((person) => html`<button type="button" class="profile-picker-choice" @click=${() => this.choose(person)}><strong>${person.name}</strong><small>${person.email || 'No email configured'}</small></button>`)}<listing-pagination label="People" .listing=${this.listing} .revision=${this.revision}></listing-pagination></div>` : nothing}
    </div>`;
  }
}
customElements.define('person-picker', PersonPicker);
