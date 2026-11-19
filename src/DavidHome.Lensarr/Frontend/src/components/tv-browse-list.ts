import '../tv-browser.css';
import './lens-poster';
import './listing-pagination';
import './cleanup-plan-owners';
import { html, nothing, type PropertyValues } from 'lit';
import { live } from 'lit/directives/live.js';
import { repeat } from 'lit/directives/repeat.js';
import { LightDomElement } from './light-dom-element';
import { TvBrowseController } from '../controllers/tv-browse-controller';
import type { CleanupController } from '../controllers/cleanup-controller';
import type { WorkspaceHost } from '../models/workspace-host';
import type { MediaDiscoveryHit } from '../models/media-discovery-hit';
import type { MediaDiscoveryTreeNode } from '../models/media-discovery-tree-node';
import type { CleanupPlanOwner } from '../models/cleanup-plan-owner';
import { mediaPrimaryTitle } from '../utils/media-primary-title';
import { mediaDiscoveryTree } from '../utils/media-discovery-tree';
import { mediaArtworkSources } from '../utils/media-artwork';
import { date, number, size } from '../utils/formatting';
import { episodeLabel } from '../utils/episode-label';

/** One compact row layout for catalog roots, matched paths and bounded child/flat pages. */
export class TvBrowseList extends LightDomElement {
  static properties = {
    workspace: { attribute: false },
    controller: { attribute: false },
    cleanup: { attribute: false },
    grouped: { type: Boolean },
    nested: { type: Boolean },
    revision: { type: Number },
    onDetails: { attribute: false },
  };
  workspace!: WorkspaceHost;
  controller!: TvBrowseController;
  cleanup?: CleanupController;
  grouped = false;
  nested = false;
  revision = 0;
  onDetails?: (row: MediaDiscoveryHit) => void;
  private readonly childPages = new Map<string, TvBrowseController>();
  private readonly collapsedPaths = new Set<string>();
  private renderRevision = 0;
  private queryIdentity = '';
  protected override updated(_changed: PropertyValues) {
    const identity = JSON.stringify([
      this.controller?.state.revision,
      this.controller?.state.view,
      this.controller?.state.search,
      this.controller?.listing.state.page,
      this.cleanup?.state.policy,
      this.cleanup?.state.showBlocked,
      this.workspace?.days,
    ]);
    if (identity !== this.queryIdentity) {
      this.queryIdentity = identity;
      if (this.childPages.size || this.collapsedPaths.size) {
        for (const page of this.childPages.values()) page.cancel();
        this.childPages.clear();
        this.collapsedPaths.clear();
        this.requestUpdate();
      }
    }
    const keys = new Set(this.controller?.listing.state.items.map((row) => row.key));
    for (const [key, page] of this.childPages)
      if (!keys.has(key) || !this.grouped) {
        page.cancel();
        this.childPages.delete(key);
      }
    this.dispatchEvent(
      new CustomEvent('tv-visible-rows', {
        detail: this.visibleKeys(),
        bubbles: true,
        composed: true,
      }),
    );
  }
  override disconnectedCallback() {
    this.controller?.cancel();
    for (const page of this.childPages.values()) page.cancel();
    this.childPages.clear();
    super.disconnectedCallback();
  }
  visibleKeys(): string[] {
    return [
      ...new Set(
        [...this.querySelectorAll<HTMLElement>('[data-scope]')]
          .filter((row) => row.getClientRects().length > 0)
          .map((row) => row.dataset.scope!),
      ),
    ];
  }
  private toggle(row: MediaDiscoveryHit) {
    const current = this.childPages.get(row.key);
    if (current) {
      current.cancel();
      this.childPages.delete(row.key);
    } else {
      const host = {
        addController() {},
        requestUpdate: () => this.requestUpdate(),
      } as unknown as WorkspaceHost;
      const page = new TvBrowseController(
        host,
        () => ({
          titleKey: row.rootKey,
          season: row.kind === 'season' ? row.seasonNumber : undefined,
          policy: this.cleanup?.state.policy,
          showBlocked: this.cleanup?.state.showBlocked,
          days: this.cleanup ? undefined : this.workspace.days,
        }),
        12,
        (result) => {
          this.cleanup?.observeDiscovery(result.items);
        },
      );
      page.state.view = row.kind === 'series' ? 'seasons' : 'episodes';
      this.childPages.set(row.key, page);
      void page.load();
    }
    this.requestUpdate();
  }
  private choose(row: MediaDiscoveryHit, selected: boolean) {
    this.cleanup?.checkTvSelection(row, selected, this.controller.state.revision);
    this.requestUpdate();
  }
  private unavailable(row: MediaDiscoveryHit) {
    if (row.canReviewReason === 'numbering-unavailable') return 'Numbering unavailable';
    if (row.canReviewReason === 'scope-not-ready')
      return (
        row.preparedSelection?.reasons[0] ||
        'This scope is not ready for cleanup. Reload this page.'
      );
    if (row.canReviewReason === 'selection-limit')
      return row.episodeCount > 200
        ? 'Over 200 episodes; choose individual episodes'
        : 'Over 200 source copies; choose individual episodes';
    return '';
  }
  private contextRow(node: MediaDiscoveryTreeNode, depth: number) {
    const context = node.context,
      closed = this.collapsedPaths.has(context.key);
    const row = {
      ...node.exemplar,
      ...context,
      displayTitle:
        context.kind === 'season'
          ? `${node.exemplar.root.title} — ${context.title}`
          : context.title,
      artwork: context.artwork ?? { candidates: [], hasDistinctOwn: false },
    };
    return html`<div
      class=${`tv-browser-row tv-context-row ${this.cleanup ? 'tv-selectable' : ''}`}
      data-context=${context.key}
    >
      ${this.cleanup ? html`<span class="tv-selection-space" aria-hidden="true"></span>` : nothing}
      <button
        class="tv-disclosure"
        aria-label=${`${closed ? 'Expand' : 'Collapse'} matching path in ${context.title}`}
        aria-expanded=${!closed}
        aria-controls=${`matches-${context.key}`}
        @click=${() => {
          if (!this.collapsedPaths.delete(context.key)) this.collapsedPaths.add(context.key);
          this.requestUpdate();
        }}
      >
        <span aria-hidden="true">${closed ? '+' : '−'}</span>
      </button>
      <span class="tv-art-slot"
        ><lens-poster
          title=${row.displayTitle}
          .sources=${mediaArtworkSources(row.artwork, context.kind === 'season' ? context.key : undefined)}
          placeholder=${context.kind === 'season' ? 'none' : 'initials'}
          compact
        ></lens-poster
      ></span>
      <div class="tv-row-name" style=${`--tv-depth:${depth}`}>
        <button class="tv-title-button" @click=${() => this.onDetails?.(row)}>
          ${context.title}
        </button>
      </div>
    </div>`;
  }
  private tree(nodes: MediaDiscoveryTreeNode[], depth = 0): unknown {
    return nodes.map(
      (node) =>
        html`${node.hit ? this.row(node.hit, depth, node.children.length ? node : undefined) : this.contextRow(node, depth)}
        ${node.children.length ? html`<div id=${`matches-${node.context.key}`} ?hidden=${this.collapsedPaths.has(node.context.key)}>${this.tree(node.children, depth + 1)}</div>` : nothing}`,
    );
  }
  private row(row: MediaDiscoveryHit, depth: number, pathNode?: MediaDiscoveryTreeNode) {
    const state = this.controller.listing.state,
      child = this.childPages.get(row.key),
      selected = !!this.cleanup?.tvSelected(
        row.key,
        row.rootKey,
        row.preparedSelection?.episodeKeys,
      );
    const count =
      this.cleanup?.selectedEpisodes(
        row.rootKey,
        row.kind === 'season' ? row.seasonNumber : undefined,
      ) ?? 0;
    const checking = !!this.cleanup?.checkingSelection(row.key),
      policyBlocked = this.cleanup?.policyBlocked(row) ?? false;
    const ownership =
      row.activePlan !== undefined ? row.activePlan : row.preparedSelection?.activePlan;
    const reasons = this.cleanup?.selectionIssues.get(row.key) ?? [];
    const policyReasons = row.eligibility
      ? [...row.eligibility.ancestorReasons, ...row.eligibility.ownReasons]
      : [];
    const ancestor = row.eligibility?.ancestorReasons[0];
    const inheritedReason =
      this.nested && row.eligibility?.ancestorPolicyEligible === false && ancestor;
    const parentPolicy =
      ancestor?.kind === 'series' ? 'series' : ancestor?.kind === 'season' ? 'season' : 'parent';
    const episodeNoun = row.episodeCount === 1 ? 'episode' : 'episodes';
    const descriptionId = `scope-${row.key}`,
      parent = row.kind === 'series' || row.kind === 'season';
    const closedPath = this.collapsedPaths.has(row.key),
      expanded = pathNode ? !closedPath : !!child;
    const sources = mediaArtworkSources(
      row.artwork,
      this.grouped && row.kind === 'season' ? row.key : undefined,
    );
    return html`<div class="tv-row-group" data-scope=${row.key}>
      <div class=${`tv-browser-row ${this.cleanup ? 'tv-selectable' : ''}`}>
        ${
          this.cleanup
            ? html`<input
                type="checkbox"
                aria-label=${row.kind === 'series' ? `Select whole series ${row.title}` : row.kind === 'season' ? `Select entire ${row.title} of ${row.root.title}` : `Select ${row.displayTitle}`}
                aria-describedby=${`${descriptionId}${inheritedReason ? ` scope-${ancestor.scopeKey}` : ''}${ownership ? ` scope-ownership-${row.key}` : ''}`}
                .checked=${live(selected)}
                .indeterminate=${live(parent && !selected && count > 0)}
                ?disabled=${this.workspace.busy || state.loading || (!selected && (policyBlocked || !!ownership || !this.cleanup.preparedSelection(row, this.controller.state.revision) || this.cleanup.state.selected.size >= 200 || (row.kind === 'episode' && this.cleanup.partialEpisodeCount >= 200)))}
                aria-disabled=${checking}
                @click=${(event: Event) => {
                  if (checking) event.preventDefault();
                }}
                @change=${(e: Event) => void this.choose(row, (e.target as HTMLInputElement).checked)}
              />`
            : nothing
        }
        ${this.grouped && parent ? html`<button class="tv-disclosure" aria-label=${`${expanded ? 'Collapse' : 'Expand'} ${row.kind === 'series' ? 'seasons in ' : ''}${row.title}`} aria-expanded=${expanded} aria-controls=${`${pathNode ? 'matches' : 'children'}-${row.key}`} @click=${() => (pathNode ? (this.collapsedPaths.delete(row.key) || this.collapsedPaths.add(row.key), this.requestUpdate()) : this.toggle(row))}><span aria-hidden="true">${expanded ? '−' : '+'}</span></button>` : html`<span class="tv-disclosure-space" aria-hidden="true"></span>`}
        <span class="tv-art-slot"
          ><lens-poster
            title=${row.displayTitle}
            .sources=${sources}
            placeholder=${this.grouped && row.kind === 'season' ? 'none' : 'initials'}
            compact
            ?landscape=${row.kind === 'episode'}
          ></lens-poster
        ></span>
        <div class="tv-row-name" style=${`--tv-depth:${depth}`}>
          <button
            class="tv-title-button"
            aria-label=${`View details for ${row.displayTitle}`}
            @click=${() => this.onDetails?.(row)}
          >
            ${mediaPrimaryTitle(row, this.grouped)}
          </button>
          ${!this.grouped && row.kind === 'episode' && (row.seasonNumber == null || row.episodeNumber == null) ? html`<span class="tv-row-context">${episodeLabel(row.seasonNumber, row.episodeNumber)}</span>` : nothing}
          <span id=${descriptionId} class="tv-row-context"
            >${this.cleanup && parent ? (row.kind === 'series' ? (selected ? 'Whole series selected' : `Select whole series${count ? ` / ${number(count)} ${count === 1 ? 'episode' : 'episodes'} selected` : ''}`) : `${selected ? 'Entire season selected' : 'Select entire season'} / ${count && !selected ? `${number(count)} of ` : ''}${number(row.episodeCount)} ${episodeNoun}${count && !selected ? ' selected' : ''}`) : row.kind === 'season' ? `${number(row.episodeCount)} ${episodeNoun}` : nothing}
            ${policyBlocked ? html`<span class="tv-short-reason">Read-only: ${row.eligibility.blockingReasons?.[0] || (inheritedReason ? `${parentPolicy} policy` : `${row.eligibility.ancestorPolicyEligible === false ? `${parentPolicy} excluded by cleanup policy` : 'excluded by cleanup policy'}${policyReasons[0] ? ` / ${policyReasons[0].message}` : ''}`)}</span>` : this.cleanup ? html`<span class="tv-short-reason">${this.unavailable(row)}</span>` : nothing}
          </span>
          ${
            ownership
              ? html`<div id=${`scope-ownership-${row.key}`} class="tv-row-ownership">
                  ${
                    !ownership.indexReady
                      ? html`<span class="tv-short-reason" role="status"
                          >Checking active plan ownership. Selection is temporarily disabled.</span
                        >`
                      : ownership.ownerCount < 1
                        ? html`<span class="tv-short-reason" role="status"
                            >Active plan ownership is not ready to display. Refresh this list.</span
                          >`
                        : html`<span class="tv-short-reason"
                              >Already in
                              ${ownership.ownerCount === 1 ? '1 active plan' : `${number(ownership.ownerCount)} active plans`}.</span
                            >
                            ${
                              ownership.owningPlanId && ownership.owningPlanName
                                ? html`<a
                                    class="tv-owner-link"
                                    href="#cleanup"
                                    @click=${() => this.cleanup?.openActivePlan({ name: ownership.owningPlanName! })}
                                    >Open plan: ${ownership.owningPlanName}</a
                                  >`
                                : nothing
                            }
                            ${
                              ownership.ownerCount > 1
                                ? html`<cleanup-plan-owners
                                    .itemKey=${row.key}
                                    .ownerCount=${ownership.ownerCount}
                                    .libraryIds=${this.cleanup?.state.policy.libraryIds ?? []}
                                    .onOpenPlan=${(owner: CleanupPlanOwner) => this.cleanup?.openActivePlan(owner)}
                                  ></cleanup-plan-owners>`
                                : nothing
                            }`
                  }
                </div>`
              : nothing
          }
          ${checking ? html`<span role="status" class="tv-selection-state">Checking ${row.kind}…</span>` : nothing}
          ${
            reasons.length
              ? html`<details class="tv-row-reason">
                  <summary>${reasons[0]}</summary>
                  ${reasons.slice(1).map((reason) => html`<p>${reason}</p>`)}
                </details>`
              : nothing
          }
        </div>
        <div class="tv-row-facts">
          <span
            >${row.item.lastPlayedAt ? `Last activity: ${date(row.item.lastPlayedAt)}` : 'No recorded activity'}</span
          ><span
            >${number(row.item.recordedPlays)} recorded
            ${row.item.recordedPlays === 1 ? 'play' : 'plays'}</span
          ><span>${size(row.item.estimatedBytes)}</span>
        </div>
      </div>
      ${child ? html`<div class="tv-child-rows" id=${`children-${row.key}`}><tv-browse-list .workspace=${this.workspace} .controller=${child} .cleanup=${this.cleanup} .grouped=${true} .nested=${true} .onDetails=${this.onDetails} .revision=${this.renderRevision}></tv-browse-list></div>` : nothing}
    </div>`;
  }
  render() {
    if (!this.controller) return nothing;
    const state = this.controller.listing.state,
      revision = ++this.renderRevision;
    const matched = this.grouped && !!this.controller.state.search.trim();
    const bulkKind =
      state.items.length && state.items.every((row) => row.kind === 'episode')
        ? 'episodes'
        : state.items.length &&
            state.items.every((row) => row.kind === 'movie' || row.kind === 'series')
          ? 'whole titles'
          : '';
    const bulkRows = state.items.filter(
      (row) =>
        !!this.cleanup?.tvSelected(row.key, row.rootKey, row.preparedSelection?.episodeKeys) ||
        !!this.cleanup?.preparedSelection(row, this.controller.state.revision),
    );
    const bulkSelected = bulkRows.filter((row) =>
      this.cleanup?.tvSelected(row.key, row.rootKey, row.preparedSelection?.episodeKeys),
    ).length;
    return html`<div class="tv-row-list" aria-busy=${state.loading}>
      ${
        this.cleanup && bulkKind
          ? html`<label class="tv-bulk-row"
              ><input
                type="checkbox"
                aria-label=${`Select ${bulkKind} on this page`}
                aria-disabled=${this.cleanup.hasSelectionChecks}
                @click=${(event: Event) => {
                  if (this.cleanup?.hasSelectionChecks) event.preventDefault();
                }}
                ?disabled=${state.loading || this.workspace.busy || !bulkRows.length}
                .checked=${live(bulkRows.length > 0 && bulkSelected === bulkRows.length)}
                .indeterminate=${live(bulkSelected > 0 && bulkSelected < bulkRows.length)}
                @change=${(e: Event) => void this.cleanup?.checkPageSelections(bulkRows, this.controller.state.revision, (e.target as HTMLInputElement).checked)}
              /><span>Select ${bulkKind} on this page</span></label
            >`
          : nothing
      }
      ${state.loading ? html`<p class="tv-loading" role="status">Loading ${this.controller.state.view === 'grouped' ? 'matching titles' : this.controller.state.view}…</p>` : nothing}
      ${
        matched
          ? this.tree(mediaDiscoveryTree(state.items))
          : repeat(
              state.items,
              (row) => row.key,
              (row) => this.row(row, this.nested ? (row.kind === 'episode' ? 2 : 1) : 0),
            )
      }
      ${!state.loading && !state.error && !state.items.length ? html`<p class="tv-empty">${this.controller.state.search ? 'No matching titles for these filters.' : 'No imported titles are available for these filters.'}</p>` : nothing}
      <listing-pagination
        .listing=${this.controller.listing}
        label=${this.controller.state.view === 'seasons' ? 'Seasons' : this.controller.state.view === 'episodes' ? 'Episodes' : 'Titles'}
        singularLabel=${this.controller.state.view === 'seasons' ? 'Season' : this.controller.state.view === 'episodes' ? 'Episode' : 'Title'}
        .revision=${revision}
        .retryable=${!this.controller.state.changed}
        reloadLabel="Reload list"
      ></listing-pagination>
    </div>`;
  }
}
customElements.define('tv-browse-list', TvBrowseList);
