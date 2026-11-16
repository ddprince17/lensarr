import { html, nothing } from 'lit';
import { live } from 'lit/directives/live.js';
import { ControllerView } from './controller-view';
import type { PeopleController } from '../controllers/people-controller';
import type { LibraryAccessSource } from '../models/library-access-source';
import type { AccessLibrary } from '../models/access-library';

/** Edits Lensarr's library visibility without changing provider permissions. */
export class LibraryAccessPicker extends ControllerView<PeopleController> {
  private editing = false;
  private expanded = false;
  private reason(value: string | null): string {
    const labels: Record<string, string> = {
      notObserved: 'Permissions have not been read yet; check connection sync details',
      notApplicable: 'Does not provide library permissions',
      incompletePolicy: 'Permission response incomplete; check connection sync details',
      accountDisabled: 'Account disabled',
      contentRestricted: 'Content restricted',
      noLibraries: 'No libraries',
      stale: 'Permission verification is out of date; check normal connection sync',
      unavailable: 'Provider unavailable',
    };
    return value ? (labels[value] ?? 'Access needs review') : '';
  }
  private providerLabel(value: string): string {
    const labels: Record<string, string> = {
      plex: 'Plex',
      jellyfin: 'Jellyfin',
      tautulli: 'Tautulli',
      seerr: 'Seerr',
      radarr: 'Radarr',
      sonarr: 'Sonarr',
    };
    return labels[value] ?? 'Other provider';
  }
  private diagnostic(source: LibraryAccessSource) {
    if (source.status !== 'unknown' && !source.diagnostic) return nothing;
    const explanations: Record<string, string> = {
      pendingInvitation:
        'The Plex server invitation is pending. Accept the invitation before verifying access.',
      missingPolicy:
        'Plex did not return this account’s policy. Review the account’s server share in Plex.',
      missingFields:
        'The permission response omitted required policy fields. Review this account’s server sharing policy in Plex; retrying alone may return the same incomplete policy.',
      invalidValue:
        'Plex returned an unsupported policy value. Review the sharing policy and server compatibility.',
      conflictingValue:
        'Plex returned conflicting policy views for this account. Review its server share and managed-profile settings before verifying access.',
      serverMismatch:
        'The permission response did not match the verified server. Review this connection’s owner-account and server binding.',
      contentRestriction:
        'This account has content restrictions that Lensarr cannot express as whole-library access. Those restrictions remain enforced.',
      unsupportedManagedPolicy:
        'This managed profile did not provide complete restriction evidence. Whole-library access cannot be assumed.',
      invalidSection:
        'A shared section lacked a valid library key or explicit access flag. Review the server share and compatibility.',
      missingSections:
        'The selected-library share returned no section evidence. Review which server libraries are shared with this account.',
      sectionsOutsideCatalog:
        'The share includes sections outside Lensarr’s supported movie/TV catalog. Review this account’s shared libraries in Plex; no access was assumed for unmatched sections.',
      missingDirectoryAccount:
        'The server share could not be bound to an account in the owner’s directory. Review the owner sign-in and this account’s share.',
      providerUnavailable:
        'The account permission refresh failed. Review the connection’s recorded sync failure before verifying access.',
    };
    const detail = source.diagnostic;
    return html`<p class="field-help">
      ${source.syncFailed ? 'The connection’s latest sync failed.' : source.syncSucceeded ? 'The connection sync succeeded; account permission verification is a separate result.' : 'No successful connection sync is recorded.'}
      ${source.lastSuccessfulSync ? ` Last successful sync: ${new Date(source.lastSuccessfulSync).toLocaleString()}.` : ''}
      ${detail ? explanations[detail.code] : 'No detailed policy reason was recorded for this observation. Review the upstream account’s sharing permissions.'}
      ${detail?.fields.length ? ` Policy fields: ${detail.fields.join(', ')}.` : ''}
      ${source.observedAt ? ` Observed ${new Date(source.observedAt).toLocaleString()}.` : ''}
    </p>`;
  }
  private toggle(library: AccessLibrary, checked: boolean): void {
    const c = this.controller;
    if (checked && (!library.selectable || c.selectedLibraryIds.size >= 2000)) return;
    c.accessDirty = true;
    c.accessMode = 'manual';
    if (checked) {
      c.selectedLibraryIds.add(library.id);
      c.selectedLibraries.set(library.id, library);
    } else {
      c.selectedLibraryIds.delete(library.id);
      c.selectedLibraries.delete(library.id);
    }
    this.workspace.requestUpdate();
  }
  render() {
    const c = this.controller;
    const access = c.access;
    const listing = c.libraryListing;
    const person = c.state.formPerson!;
    const selectedGroups = new Map<string, AccessLibrary[]>();
    for (const library of c.selectedLibraries.values()) {
      const group = selectedGroups.get(library.connectionId) ?? [];
      group.push(library);
      selectedGroups.set(library.connectionId, group);
    }
    const groups = new Map<string, AccessLibrary[]>();
    for (const library of listing.state.items) {
      const group = groups.get(library.connectionId) ?? [];
      group.push(library);
      groups.set(library.connectionId, group);
    }
    return html`<section class="library-access" aria-labelledby="library-access-title">
      <h3 id="library-access-title">Library access</h3>
      ${c.accessLoading ? html`<p role="status">Loading library access…</p>` : nothing}
      ${
        c.accessError
          ? html`<p role="alert">
                ${c.accessError} Contact details and notice inclusion can still be saved without
                changing library access.
              </p>
              <button
                type="button"
                class="button small"
                ?disabled=${c.accessLoading || c.accessDirty}
                @click=${() => void c.retryLibraryAccess()}
              >
                Retry library access
              </button>`
          : nothing
      }
      ${
        access
          ? html`
              <p>
                <strong>${c.accessMode === 'automatic' ? 'Automatic' : 'Manual'}</strong>
                ${access.reviewRequired ? ' · Review needed' : ''}
              </p>
              <p class="field-help">
                ${c.accessDirty && c.accessMode === 'automatic' ? 'Save to refresh synced access.' : access.status === 'unknown' ? 'No verified library access is available yet. Review the permission sources or choose libraries manually.' : access.status === 'denied' ? 'No libraries are currently available.' : access.sources.some((source) => source.status === 'unknown') ? 'Verified access is retained. Some media-server permissions still need verification.' : 'Library access is verified.'}
              </p>
              ${access.sources.map(
                (source) =>
                  html`<p class="field-help">
                      ${source.connectionName} (${this.providerLabel(source.provider)}) ·
                      ${source.accountName}:
                      ${source.status === 'notApplicable' ? 'Does not provide library permissions' : `${source.status}${source.reason && source.reason !== 'none' ? ` (${this.reason(source.reason)})` : ''}`}${source.verifiedAt ? ` · verified ${new Date(source.verifiedAt).toLocaleString()}` : ''}
                    </p>
                    ${this.diagnostic(source)}`,
              )}
              ${
                access.legacyAllLibraries && !c.accessDirty
                  ? html`<p>All libraries (legacy manual setting)</p>
                      <button
                        type="button"
                        class="button small"
                        ?disabled=${!access.selectionEditable}
                        @click=${() => {
                          this.editing = true;
                          this.expanded = true;
                          c.accessDirty = true;
                          c.accessMode = 'manual';
                          this.workspace.requestUpdate();
                        }}
                      >
                        Edit library selection
                      </button>
                      ${
                        !access.selectionEditable
                          ? html`<p class="field-help">
                                ${access.selectedCount} libraries are included. This selection is
                                too large to edit individually; keep it, clear it, or use synced
                                access.
                              </p>
                              <button
                                type="button"
                                class="button small"
                                @click=${() => {
                                  c.selectedLibraryIds.clear();
                                  c.selectedLibraries.clear();
                                  c.accessMode = 'manual';
                                  c.accessDirty = true;
                                  this.editing = true;
                                  this.workspace.requestUpdate();
                                }}
                              >
                                Clear selection
                              </button>`
                          : nothing
                      }`
                  : nothing
              }
              ${!access.legacyAllLibraries && c.selectedLibraryIds.size === 0 && !(c.accessDirty && c.accessMode === 'automatic') ? html`<p class="field-help">${c.accessMode === 'manual' ? 'No libraries selected.' : access.status === 'unknown' ? 'Library access is not known yet.' : 'No libraries are available from synced access.'}</p>` : nothing}
              <div class="library-access-selected">
                ${
                  !(c.accessDirty && c.accessMode === 'automatic')
                    ? [...selectedGroups.values()].map(
                        (libraries) =>
                          html`<div class="library-access-group">
                            <strong
                              >${libraries[0].connectionName}
                              (${libraries[0].provider === 'plex' ? 'Plex' : 'Jellyfin'})</strong
                            >
                            <div class="library-access-chips">
                              ${libraries.map((library) => html`<span class="tag">${library.name}${(this.editing || c.accessMode === 'manual') && !(access.legacyAllLibraries && !c.accessDirty) ? html` <button type="button" aria-label=${`Remove ${library.name} from ${library.connectionName}`} @click=${() => this.toggle(library, false)}>×</button>` : nothing}</span>`)}
                            </div>
                          </div>`,
                      )
                    : nothing
                }
              </div>
              ${
                c.accessMode === 'manual' || this.editing
                  ? html`<p class="field-help">
                        Manual selection replaces synced access. Sync will not overwrite it.
                        Selecting no libraries denies access.
                      </p>
                      <button
                        type="button"
                        class="button small"
                        @click=${() => {
                          c.accessDirty = true;
                          c.accessMode = 'automatic';
                          this.editing = false;
                          this.expanded = false;
                          this.workspace.requestUpdate();
                        }}
                      >
                        Use synced access
                      </button>`
                  : html`<button
                      type="button"
                      class="button small"
                      @click=${() => {
                        this.editing = true;
                        this.expanded = true;
                        c.accessDirty = true;
                        c.accessMode = 'manual';
                        this.workspace.requestUpdate();
                      }}
                    >
                      Edit library selection
                    </button>`
              }
              ${
                this.editing || (c.accessMode === 'manual' && !access.legacyAllLibraries)
                  ? html` ${c.selectedLibraryIds.size > c.selectedLibraries.size ? html`<p role="status">Some saved libraries are unavailable in the current catalog. They remain selected until you clear the selection.</p>` : nothing}
                      <button
                        type="button"
                        class="button small"
                        @click=${() => {
                          c.selectedLibraryIds.clear();
                          c.selectedLibraries.clear();
                          c.accessMode = 'manual';
                          c.accessDirty = true;
                          this.workspace.requestUpdate();
                        }}
                      >
                        Clear selection
                      </button>
                      <label
                        >Search libraries<input
                          type="search"
                          aria-label="Search libraries"
                          aria-expanded=${this.expanded}
                          aria-controls="library-options"
                          .value=${live(listing.searchTerm)}
                          @click=${() => {
                            this.expanded = true;
                            this.requestUpdate();
                          }}
                          @keydown=${(event: KeyboardEvent) => {
                            if (event.key === 'Escape') {
                              event.preventDefault();
                              this.expanded = false;
                              event.stopPropagation();
                              this.requestUpdate();
                            } else if (event.key === 'ArrowDown' || event.key === 'ArrowUp') {
                              event.preventDefault();
                              const direction = event.key;
                              this.expanded = true;
                              this.requestUpdate();
                              void this.updateComplete.then(() => {
                                const options = this.querySelectorAll<HTMLInputElement>(
                                  '#library-options input:not(:disabled)',
                                );
                                (direction === 'ArrowUp'
                                  ? options.item(options.length - 1)
                                  : options.item(0)
                                )?.focus();
                              });
                            }
                          }}
                          @input=${(event: Event) => {
                            this.expanded = true;
                            listing.queue(
                              new URLSearchParams({
                                personId: person.id,
                                search: (event.target as HTMLInputElement).value,
                              }),
                            );
                          }}
                      /></label>
                      ${
                        this.expanded
                          ? html`<div
                              id="library-options"
                              @keydown=${(event: KeyboardEvent) => {
                                if (event.key === 'Escape') {
                                  event.preventDefault();
                                  event.stopPropagation();
                                  this.expanded = false;
                                  this.requestUpdate();
                                  this.querySelector<HTMLInputElement>(
                                    '[aria-label="Search libraries"]',
                                  )?.focus();
                                }
                                if (
                                  (event.key === 'ArrowDown' || event.key === 'ArrowUp') &&
                                  event.target instanceof HTMLInputElement
                                ) {
                                  event.preventDefault();
                                  const options = [
                                    ...this.querySelectorAll<HTMLInputElement>(
                                      '#library-options input:not(:disabled)',
                                    ),
                                  ];
                                  const next = Math.max(
                                    0,
                                    Math.min(
                                      options.length - 1,
                                      options.indexOf(event.target) +
                                        (event.key === 'ArrowDown' ? 1 : -1),
                                    ),
                                  );
                                  options[next]?.focus();
                                }
                              }}
                            >
                              ${listing.state.loading ? html`<p role="status">Searching libraries…</p>` : nothing}
                              ${listing.state.error ? html`<div role="alert">${listing.state.error} <button type="button" class="button small" @click=${() => void listing.load()}>Retry libraries</button></div>` : nothing}
                              ${!listing.state.loading && !listing.state.items.length ? html`<p>No matching libraries.</p>` : nothing}
                              ${[...groups.values()].map(
                                (libraries) =>
                                  html`<fieldset>
                                    <legend>
                                      ${libraries[0].connectionName}
                                      (${libraries[0].provider === 'plex' ? 'Plex' : 'Jellyfin'})
                                    </legend>
                                    ${libraries.map(
                                      (library) =>
                                        html`<label class="check-label"
                                          ><input
                                            type="checkbox"
                                            .checked=${c.selectedLibraryIds.has(library.id)}
                                            ?disabled=${(!library.selectable || c.selectedLibraryIds.size >= 2000) && !c.selectedLibraryIds.has(library.id)}
                                            @keydown=${(event: KeyboardEvent) => {
                                              if (event.key === 'Enter') event.preventDefault();
                                            }}
                                            @change=${(event: Event) => this.toggle(library, (event.target as HTMLInputElement).checked)}
                                          />${library.name}${!library.selectable ? html`<span class="field-help">${this.reason(library.disabledReason)}</span>` : nothing}</label
                                        >`,
                                    )}
                                  </fieldset>`,
                              )}
                              <nav aria-label="Libraries pages">
                                <span>Page ${listing.state.page}</span>
                                <button
                                  type="button"
                                  class="button small"
                                  ?disabled=${listing.state.loading || listing.state.page <= 1}
                                  @click=${() => void listing.navigate(-1)}
                                >
                                  Previous
                                </button>
                                <button
                                  type="button"
                                  class="button small"
                                  ?disabled=${listing.state.loading || !listing.state.hasMore}
                                  @click=${() => void listing.navigate(1)}
                                >
                                  Next
                                </button>
                              </nav>
                            </div>`
                          : nothing
                      }`
                  : nothing
              }
            `
          : nothing
      }
    </section>`;
  }
}
customElements.define('library-access-picker', LibraryAccessPicker);
