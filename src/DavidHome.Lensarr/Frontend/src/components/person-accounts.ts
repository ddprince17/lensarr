import './listing-pagination';
import { html, nothing } from 'lit';
import { ControllerView } from './controller-view';
import type { PeopleController } from '../controllers/people-controller';
import type { LinkableAccount } from '../models/linkable-account';
import { icon } from '../templates/icon';
import { titleCase } from '../utils/formatting';

export class PersonAccounts extends ControllerView<PeopleController> {
  private search = '';
  private selectedId = '';
  private expanded = false;
  private showAll = false;
  private activeIndex = 0;
  private above = false;
  private popupHeight = 260;
  private readonly outside = (event: PointerEvent) => {
    if (this.expanded && !this.contains(event.target as Node)) this.closePicker();
  };
  private readonly resize = () => {
    if (this.expanded) {
      this.positionPicker();
      this.requestUpdate();
    }
  };
  private readonly scrolled = (event: Event) => {
    if (this.expanded && event.target === this.closest('.modal')) this.resize();
  };

  override connectedCallback(): void {
    super.connectedCallback();
    document.addEventListener('pointerdown', this.outside);
    window.addEventListener('resize', this.resize);
    document.addEventListener('scroll', this.scrolled, true);
  }
  override disconnectedCallback(): void {
    document.removeEventListener('pointerdown', this.outside);
    window.removeEventListener('resize', this.resize);
    document.removeEventListener('scroll', this.scrolled, true);
    this.controller.cancelAccountDirectory();
    super.disconnectedCallback();
  }
  protected override firstUpdated(): void {
    void this.controller.loadAccountDirectory();
  }
  protected override updated(): void {
    if (!this.expanded) return;
    const previous = `${this.above}:${this.popupHeight}`;
    this.positionPicker();
    if (previous !== `${this.above}:${this.popupHeight}`) this.requestUpdate();
  }
  private get candidates(): LinkableAccount[] {
    const personId = this.controller.state.formPerson?.id;
    const query = this.search.trim().toLocaleLowerCase();
    return this.controller.state.accountDirectory.filter(
      (account) =>
        account.personId !== personId &&
        (this.showAll ||
          !query ||
          [
            account.name,
            account.email,
            account.externalId,
            account.provider,
            account.connectionName,
            account.personName,
          ].some((value) => value?.toLocaleLowerCase().includes(query))),
    );
  }
  private closePicker(): void {
    this.expanded = false;
    this.requestUpdate();
  }
  private positionPicker(): void {
    const control = this.querySelector('.account-picker-input')?.getBoundingClientRect();
    const dialog = this.closest('.modal')?.getBoundingClientRect();
    if (!control) return;
    const below = Math.max(
      0,
      Math.min(window.innerHeight, dialog?.bottom ?? window.innerHeight) - control.bottom - 12,
    );
    const above = Math.max(0, control.top - Math.max(0, dialog?.top ?? 0) - 12);
    const desired = Math.min(260, Math.max(80, this.candidates.length * 76));
    this.above = below < desired && above > below;
    this.popupHeight = Math.max(40, Math.min(desired, this.above ? above : below));
  }
  private select(account: LinkableAccount): void {
    this.selectedId = account.id;
    this.search = `${account.name} · ${titleCase(account.provider ?? 'unknown')} · ${account.externalId}`;
    this.closePicker();
    this.querySelector<HTMLInputElement>('#person-account-search')?.focus();
  }
  private keydown(event: KeyboardEvent): void {
    if (event.key === 'Escape' && this.expanded) {
      event.preventDefault();
      event.stopPropagation();
      this.closePicker();
    } else if (event.key === 'ArrowDown' || event.key === 'ArrowUp') {
      event.preventDefault();
      if (!this.expanded) {
        this.showAll = Boolean(this.selectedId);
        this.activeIndex = event.key === 'ArrowUp' ? Math.max(0, this.candidates.length - 1) : 0;
      } else {
        this.activeIndex = Math.max(
          0,
          Math.min(
            this.candidates.length - 1,
            this.activeIndex + (event.key === 'ArrowDown' ? 1 : -1),
          ),
        );
      }
      this.expanded = true;
      this.positionPicker();
      this.requestUpdate();
      void this.updateComplete.then(() =>
        this.querySelector(`#person-account-option-${this.activeIndex}`)?.scrollIntoView({
          block: 'nearest',
        }),
      );
    } else if (event.key === 'Enter' && this.expanded) {
      event.preventDefault();
      const account = this.candidates[this.activeIndex];
      if (account) this.select(account);
    } else if (event.key === 'Tab') this.closePicker();
  }

  render() {
    const state = this.controller.state;
    const person = state.formPerson!;
    const candidates = this.candidates;
    const selected = state.accountDirectory.find(
      (account) => account.id === this.selectedId && account.personId !== person.id,
    );
    const disabled =
      this.workspace.busy ||
      this.controller.accountListing.state.loading ||
      Boolean(this.controller.accountListing.state.error);
    const canUnlink = person.accounts.length > 1;
    return html`<div class="report-section">
      <h3>Linked accounts</h3>
      <p class="field-help">
        Link accounts belonging to this person. Moving the last account from another profile
        combines that profile with this one.
      </p>
      ${
        person.accounts.length
          ? person.accounts.map(
              (account) =>
                html`<div class="viewer-row linked-account" data-account-id=${account.id}>
                  <span class="tag">${titleCase(account.provider ?? 'unknown')}</span>
                  <div class="flex-1 text-xs account-identity">
                    ${account.name || `Account ${account.externalId}`}
                    <div class="muted mt-1">
                      ID ${account.externalId}${account.email ? ' · ' + account.email : ''}
                    </div>
                  </div>
                  <button
                    type="button"
                    class="button small"
                    ?disabled=${disabled || !canUnlink}
                    aria-describedby="person-account-unlink-help"
                    aria-label=${`Unlink ${account.name || account.externalId} (${titleCase(account.provider ?? 'unknown')} · ${account.externalId})`}
                    @click=${() => this.workspace.run(() => this.controller.unlinkAccount(account, person.id), 'Account unlinked. Its history is kept in a separate profile.')}
                  >
                    Unlink
                  </button>
                </div>`,
            )
          : html`<p class="field-help">No accounts are linked to this profile.</p>`
      }
      <p id="person-account-unlink-help" class="field-help">
        ${
          person.accounts.length === 1
            ? 'This profile must keep at least one linked account. Link another account before unlinking this one.'
            : 'Unlinking keeps the account and its history in a separate profile.'
        }
      </p>
      <div class="field mt-4">
        <label for="person-account-search">Find an account to link</label>
        <div class="account-link-controls">
          <div
            class="account-picker"
            @focusout=${(event: FocusEvent) => {
              if (!this.contains(event.relatedTarget as Node | null)) this.closePicker();
            }}
          >
            <div class="account-picker-input">
              <input
                id="person-account-search"
                role="combobox"
                autocomplete="off"
                aria-autocomplete="list"
                aria-expanded=${this.expanded}
                aria-controls="person-account-options"
                aria-describedby="account-link-help"
                aria-activedescendant=${this.expanded && candidates[this.activeIndex] ? `person-account-option-${this.activeIndex}` : nothing}
                aria-busy=${this.controller.accountListing.state.loading}
                ?disabled=${this.workspace.busy}
                .value=${this.search}
                placeholder="Search name, email, platform or ID"
                @input=${(event: Event) => {
                  this.search = (event.target as HTMLInputElement).value;
                  this.controller.searchAccounts(this.search);
                  this.selectedId = '';
                  this.showAll = false;
                  this.activeIndex = 0;
                  this.expanded = true;
                  this.positionPicker();
                  this.requestUpdate();
                }}
                @keydown=${(event: KeyboardEvent) => this.keydown(event)}
              />
              <button
                type="button"
                class="button small"
                tabindex="-1"
                aria-label="Show accounts to link"
                aria-controls="person-account-options"
                aria-expanded=${this.expanded}
                ?disabled=${this.workspace.busy}
                @click=${() => {
                  this.expanded = !this.expanded;
                  this.showAll = true;
                  if (this.expanded) void this.controller.loadAccountDirectory();
                  this.activeIndex = 0;
                  if (this.expanded) this.positionPicker();
                  this.requestUpdate();
                  this.querySelector<HTMLInputElement>('#person-account-search')?.focus();
                }}
              >
                ${icon('chevron')}
              </button>
            </div>
            ${
              this.expanded
                ? html`<ul
                      id="person-account-options"
                      class=${`account-options${this.above ? ' account-options-above' : ''}`}
                      style=${`max-height:${this.popupHeight}px`}
                      role="listbox"
                      aria-label="Accounts available to link"
                    >
                      ${candidates.map(
                        (account, index) =>
                          html`<li
                            id=${`person-account-option-${index}`}
                            data-account-id=${account.id}
                            role="option"
                            class=${`account-option${index === this.activeIndex ? ' active' : ''}`}
                            aria-selected=${index === this.activeIndex}
                            @pointerdown=${(event: PointerEvent) => event.preventDefault()}
                            @click=${() => this.select(account)}
                          >
                            <strong>${account.name}</strong> ·
                            ${titleCase(account.provider ?? 'unknown')}
                            <div class="muted">
                              ${account.connectionName} · ID
                              ${account.externalId}${account.email ? ' · ' + account.email : ''}
                            </div>
                            <div class="muted">
                              ${account.personName ? `Currently linked to ${account.personName}` : 'No current profile'}
                            </div>
                          </li>`,
                      )}
                      ${candidates.length === 0 ? html`<li class="account-option muted" role="presentation">${this.controller.accountListing.state.loading ? 'Searching accounts…' : 'No matching accounts. Try another name, email or ID.'}</li>` : nothing}
                    </ul>
                    <listing-pagination
                      label="Accounts"
                      .listing=${this.controller.accountListing}
                      .revision=${this.revision}
                    ></listing-pagination>`
                : nothing
            }
          </div>
          <button
            type="button"
            class="button"
            ?disabled=${disabled || !selected}
            @click=${() => {
              if (selected)
                void this.workspace.run(async () => {
                  await this.controller.linkAccount(selected, person.id);
                  this.search = '';
                  this.selectedId = '';
                  this.closePicker();
                }, 'Account linked.');
            }}
          >
            Link
          </button>
        </div>
        <div class="field-help" id="account-link-help">
          ${selected ? `Link ${selected.name} to ${person.name}${selected.personName ? `, moving it from ${selected.personName}` : ''}.` : 'Choose an account, then select Link to confirm.'}
        </div>
        ${this.controller.accountListing.state.loading ? html`<p class="field-help" role="status">Loading accounts…</p>` : nothing}
        ${this.controller.accountListing.state.error && !this.expanded ? html`<div class="notice" role="alert">${this.controller.accountListing.state.error}<button type="button" class="button small" @click=${() => this.controller.loadAccountDirectory()}>Retry account list</button></div>` : nothing}
      </div>
    </div>`;
  }
}
customElements.define('person-accounts', PersonAccounts);
