import { html, nothing, type PropertyValues } from 'lit';
import type { CleanupPlanOwner } from '../models/cleanup-plan-owner';
import { readCleanupPlanOwners } from '../services/cleanup-plan-ownership';
import type { CursorPage } from '../models/cursor-page';
import { LightDomElement } from './light-dom-element';

/** Loads only the administrator-requested bounded owner pages for one exact scope. */
export class CleanupPlanOwners extends LightDomElement {
  static properties = {
    itemKey: {},
    ownerCount: { type: Number },
    libraryIds: { attribute: false },
    onOpenPlan: { attribute: false },
  };

  itemKey = '';
  ownerCount = 0;
  libraryIds: string[] = [];
  onOpenPlan?: (owner: CleanupPlanOwner) => void;

  private page: CursorPage<CleanupPlanOwner> | null = null;
  private pageIndex = 0;
  private readonly cursors: (string | null)[] = [null];
  private request?: AbortController;
  private requestEpoch = 0;
  private loading = false;
  private error = '';
  private identity = '';

  protected override updated(_changed: PropertyValues) {
    const identity = JSON.stringify([this.itemKey, this.libraryIds]);
    if (identity !== this.identity) {
      this.identity = identity;
      this.reset();
      if (this.querySelector('details')?.open) {
        void this.load(0);
      }
    }
  }

  override disconnectedCallback() {
    this.cancel();
    super.disconnectedCallback();
  }

  private reset() {
    this.cancel();
    this.page = null;
    this.pageIndex = 0;
    this.cursors.splice(0, this.cursors.length, null);
    this.error = '';
    this.requestUpdate();
  }

  private cancel() {
    ++this.requestEpoch;
    this.request?.abort();
    this.request = undefined;
    this.loading = false;
  }

  private async onToggle(event: Event) {
    const details = event.currentTarget as HTMLDetailsElement;
    if (details.open && !this.page && !this.loading) {
      await this.load(0);
    }
  }

  private async load(targetPage: number) {
    this.cancel();
    const request = (this.request = new AbortController());
    const epoch = this.requestEpoch;
    const cursor = this.cursors[targetPage];
    this.loading = true;
    this.error = '';
    this.requestUpdate();
    try {
      const page = await readCleanupPlanOwners(
        this.itemKey,
        this.libraryIds,
        cursor,
        request.signal,
      );
      if (epoch !== this.requestEpoch || request.signal.aborted) {
        return;
      }
      this.page = page;
      this.pageIndex = targetPage;
      if (page.nextCursor) {
        this.cursors[targetPage + 1] = page.nextCursor;
      }
    } catch (error) {
      if (epoch === this.requestEpoch && !request.signal.aborted) {
        this.error =
          error instanceof Error ? error.message : 'The active plans could not be loaded.';
      }
    } finally {
      if (epoch === this.requestEpoch) {
        this.loading = false;
        this.request = undefined;
        this.requestUpdate();
      }
    }
  }

  private async navigate(delta: number) {
    const target = this.pageIndex + delta;
    if (this.loading || target < 0) {
      return;
    }
    if (delta > 0 && !this.page?.nextCursor) {
      return;
    }
    if (delta > 0) {
      this.cursors[target] = this.page!.nextCursor;
    }
    await this.load(target);
  }

  render() {
    const first = this.pageIndex * 25 + 1;
    const last = Math.min(this.ownerCount, first + (this.page?.items.length ?? 0) - 1);
    const pages = Math.max(1, Math.ceil(this.ownerCount / 25));
    return html`<details
      class="cleanup-owner-list"
      @toggle=${(event: Event) => void this.onToggle(event)}
    >
      <summary>View all ${this.ownerCount} active plans</summary>
      <div class="cleanup-owner-list-body" aria-busy=${this.loading}>
        ${this.loading ? html`<p class="field-help" role="status">Loading active plans…</p>` : nothing}
        ${this.error ? html`<p class="field-help" role="alert">${this.error} <button class="button small" ?disabled=${this.loading} @click=${() => void this.load(this.pageIndex)}>Retry</button></p>` : nothing}
        ${
          this.page
            ? html`<ul>
                  ${this.page.items.map((owner) => html`<li><a href="#cleanup" @click=${() => this.onOpenPlan?.(owner)}>${owner.name}</a></li>`)}
                </ul>
                <div class="cleanup-owner-pagination">
                  <span class="field-help" role="status"
                    >${first}–${last} of ${this.ownerCount} active plans · page
                    ${this.pageIndex + 1} of ${pages}</span
                  >
                  <div>
                    <button
                      class="button small"
                      ?disabled=${this.loading || this.pageIndex === 0}
                      @click=${() => void this.navigate(-1)}
                    >
                      Previous
                    </button>
                    <button
                      class="button small"
                      ?disabled=${this.loading || !this.page.hasMore}
                      @click=${() => void this.navigate(1)}
                    >
                      Next
                    </button>
                  </div>
                </div>`
            : nothing
        }
      </div>
    </details>`;
  }
}

customElements.define('cleanup-plan-owners', CleanupPlanOwners);
