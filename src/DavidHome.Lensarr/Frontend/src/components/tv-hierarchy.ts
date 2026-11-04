import './listing-pagination';
import './tv-playback-history';
import { html, nothing, type PropertyValues } from 'lit';
import { live } from 'lit/directives/live.js';
import { LightDomElement } from './light-dom-element';
import { PagedListing } from '../controllers/paged-listing';
import type { CleanupController } from '../controllers/cleanup-controller';
import type { WorkspaceHost } from '../models/workspace-host';
import type { Candidate } from '../models/candidate';
import type { Media } from '../models/media';
import type { TvNode } from '../models/tv-node';
import { tvNodes } from '../services/tv-api';
import { episodeLabel } from '../utils/episode-label';
import { date, size } from '../utils/formatting';

/** A native disclosure/checkbox hierarchy; expansion never selects an unloaded child. */
export class TvHierarchy extends LightDomElement {
  static properties = {
    workspace: { attribute: false },
    root: { attribute: false },
    cleanup: { attribute: false },
    candidate: { attribute: false },
    revision: { type: Number },
  };
  workspace!: WorkspaceHost;
  root!: Media;
  cleanup?: CleanupController;
  candidate?: Candidate;
  revision = 0;
  private signature = '';
  private seasons?: PagedListing<TvNode>;
  private episodeListings = new Map<string, PagedListing<TvNode>>();
  private open = new Set<string>();
  private historyScope?: TvNode;
  private showHistory = false;

  protected override updated(_changed: PropertyValues) {
    const signature = this.root?.key + JSON.stringify(this.cleanup?.state.policy);
    if (!this.root || signature === this.signature) return;
    this.signature = signature;
    this.seasons?.cancel();
    for (const listing of this.episodeListings.values()) listing.cancel();
    this.episodeListings.clear();
    this.open.clear();
    this.seasons = this.listing('/seasons');
    void this.load(this.seasons);
  }
  override disconnectedCallback() {
    this.seasons?.cancel();
    for (const listing of this.episodeListings.values()) listing.cancel();
    super.disconnectedCallback();
  }
  private listing(path: string) {
    return new PagedListing<TvNode>(
      this.workspace,
      (query, signal) => tvNodes(this.root.key, path, query, this.cleanup?.state.policy, signal),
      (page) => {
        for (const node of page.items)
          if (!this.cleanup?.state.selected.has(node.key))
            this.cleanup?.tvSelections.set(node.key, node);
        this.requestUpdate();
      },
    );
  }
  private async load(listing: PagedListing<TvNode>, search = listing.searchTerm) {
    const pending = listing.load(new URLSearchParams({ search }));
    this.requestUpdate();
    await pending;
    this.requestUpdate();
  }
  private toggle(node: TvNode) {
    if (this.open.delete(node.key)) {
      this.requestUpdate();
      return;
    }
    this.open.add(node.key);
    if (!this.episodeListings.has(node.key)) {
      const listing = this.listing(`/seasons/${node.seasonNumber ?? 'unknown'}/episodes`);
      this.episodeListings.set(node.key, listing);
      void this.load(listing);
    }
    this.requestUpdate();
  }
  private choose(node: TvNode, checked: boolean) {
    this.cleanup?.selectTv(node, checked);
    this.requestUpdate();
  }
  private label(node: TvNode) {
    return node.seasonNumber === null
      ? 'Season not provided'
      : node.seasonNumber === 0
        ? 'Specials'
        : `Season ${node.seasonNumber}`;
  }
  private selected(node: TvNode) {
    return !!this.cleanup?.tvSelected(node.key);
  }
  private selectedCount(node: TvNode) {
    return node.episodeKeys.filter((key) => this.cleanup?.tvSelected(key)).length;
  }
  private history(node?: TvNode) {
    this.historyScope = node;
    this.showHistory = true;
    this.requestUpdate();
  }

  async viewPerson(id: string, name: string) {
    this.historyScope = undefined;
    this.showHistory = true;
    this.requestUpdate();
    await this.updateComplete;
    this.querySelector<import('./tv-playback-history').TvPlaybackHistory>(
      'tv-playback-history',
    )?.selectPerson(id, name);
    this.querySelector('tv-playback-history')?.scrollIntoView({ block: 'nearest' });
  }

  render() {
    if (!this.seasons) return html`<p role="status">Loading seasons…</p>`;
    const whole = this.cleanup?.state.selected.has(this.root.key);
    return html`<section
      class="tv-hierarchy"
      aria-label=${`Seasons and episodes for ${this.root.title}`}
    >
      ${
        this.cleanup
          ? html`<fieldset class="tv-scope-choice">
              <legend>Cleanup scope for ${this.root.title}</legend>
              <label
                ><input
                  type="radio"
                  name=${`scope-${this.root.key}`}
                  .checked=${live(!!whole)}
                  ?disabled=${!this.candidate?.eligible}
                  @change=${() => {
                    if (this.candidate) this.cleanup!.selectCandidate(this.candidate, true);
                    this.requestUpdate();
                  }}
                />
                Whole series</label
              >
              <label
                ><input
                  type="radio"
                  name=${`scope-${this.root.key}`}
                  .checked=${live(!whole)}
                  @change=${() => {
                    if (this.candidate) this.cleanup!.selectCandidate(this.candidate, false);
                    this.requestUpdate();
                  }}
                />
                Seasons and episodes</label
              >
              <p class="cleanup-guidance">
                ${whole ? 'The whole series is selected. Changing a child clears that broad scope.' : 'Only explicit finite selections will be planned. A season requires complete verified membership; maximum 200 finite episodes.'}
              </p>
            </fieldset>`
          : html`<h3>Seasons and episodes</h3>
              <p class="cleanup-guidance">
                Episode facts use imported leaf evidence. Series totals do not establish which
                episodes a person watched.
              </p>`
      }
      <div class="tv-search">
        <label
          >Search seasons<input
            type="search"
            aria-label=${`Search seasons in ${this.root.title}`}
            @input=${(e: Event) => void this.load(this.seasons!, (e.target as HTMLInputElement).value)}
        /></label>
        <button class="button small" @click=${() => this.history()}>
          View playback records for this series
        </button>
      </div>
      ${this.seasons.state.loading ? html`<p role="status">Loading seasons…</p>` : nothing}
      ${this.seasons.state.items.map((node) => {
        const count = this.selectedCount(node),
          all = node.episodeKeys.length > 0 && count === node.episodeKeys.length;
        const listing = this.episodeListings.get(node.key);
        return html`<div class="tv-season">
          <div class="tv-node-title">
            <button
              class="button small tv-disclosure"
              aria-label=${`${this.open.has(node.key) ? 'Collapse' : 'Expand'} ${this.label(node)}`}
              aria-expanded=${this.open.has(node.key)}
              aria-controls=${`tv-${node.key}`}
              @click=${() => this.toggle(node)}
            >
              ${this.open.has(node.key) ? '▾' : '▸'}
            </button>
            ${this.cleanup ? html`<input type="checkbox" aria-label=${`Select entire ${this.label(node)} of ${this.root.title}`} .checked=${live(this.selected(node) || all)} .indeterminate=${live(count > 0 && !all && !this.selected(node))} ?disabled=${!this.selected(node) && (!node.complete || !node.eligible)} @change=${(e: Event) => this.choose(node, (e.target as HTMLInputElement).checked)} />` : nothing}
            <strong>${this.label(node)}</strong
            ><span
              >${node.episodeCount}
              ${node.episodeCount === 1 ? 'episode' : 'episodes'}${this.cleanup ? ` · ${whole ? node.episodeCount : count} selected` : ''}</span
            >
            <button
              class="button small"
              ?disabled=${!node.complete}
              @click=${() => this.history(node)}
            >
              View season activity
            </button>
          </div>
          <div class="tv-node-facts">
            ${this.cleanup?.state.selected.has(node.key) ? html`<strong>Entire season selected · frozen inventory checked at draft creation</strong>` : nothing}
            ${this.cleanup && node.reasons.length ? html`<p class="candidate-reason">${node.reasons.join(' · ')}</p>` : nothing}
            <span
              >Last recorded activity: ${date(node.item.lastPlayedAt)} ·
              ${size(node.item.estimatedBytes)}</span
            >
          </div>
          ${
            this.open.has(node.key) && listing
              ? html`<div id=${`tv-${node.key}`} class="tv-episodes">
                  <label
                    >Search episodes<input
                      type="search"
                      aria-label=${`Search episodes in ${this.label(node)}`}
                      @input=${(e: Event) => void this.load(listing, (e.target as HTMLInputElement).value)}
                  /></label>
                  ${listing.state.loading ? html`<p role="status">Loading episodes…</p>` : nothing}
                  ${listing.state.items.map(
                    (child) =>
                      html`<div class="tv-episode">
                        <div class="tv-node-title">
                          ${this.cleanup ? html`<input type="checkbox" aria-label=${`Select ${child.item.title}`} .checked=${live(this.selected(child))} ?disabled=${!this.selected(child) && (!child.complete || !child.eligible)} @change=${(e: Event) => this.choose(child, (e.target as HTMLInputElement).checked)} />` : nothing}
                          <strong>${episodeLabel(child.seasonNumber, child.episodeNumber)}</strong>
                        </div>
                        <p>${child.item.title}</p>
                        <div class="tv-node-facts">
                          Last recorded activity: ${date(child.item.lastPlayedAt)} ·
                          ${child.item.recordedPlays} recorded plays ·
                          ${size(child.item.estimatedBytes)}
                        </div>
                        ${this.cleanup ? html`<p class=${child.eligible ? 'cleanup-guidance' : 'candidate-reason'}>${child.eligible ? 'Eligible for review' : child.reasons.join(' · ')}</p>` : nothing}
                        <button class="button small" @click=${() => this.history(child)}>
                          View episode activity
                        </button>
                      </div>`,
                  )}
                  ${!listing.state.loading && !listing.state.items.length ? html`<p>No episodes match this search.</p>` : nothing}
                  <listing-pagination
                    label="Episodes"
                    singularLabel="Episode"
                    .listing=${listing}
                    .revision=${this.revision}
                  ></listing-pagination>
                </div>`
              : nothing
          }
        </div>`;
      })}
      ${!this.seasons.state.loading && !this.seasons.state.items.length ? html`<p>No catalog seasons match this search. Imported records without current catalog mapping remain in series history.</p>` : nothing}
      <listing-pagination
        label="Seasons"
        singularLabel="Season"
        .listing=${this.seasons}
        .revision=${this.revision}
      ></listing-pagination>
      ${
        this.showHistory
          ? html`<tv-playback-history
              .workspace=${this.workspace}
              .root=${this.root}
              .scope=${this.historyScope}
              .sourceLabels=${this.seasons?.state.items[0]?.sourceLabels || {}}
              .revision=${this.revision}
            ></tv-playback-history>`
          : nothing
      }
    </section>`;
  }
}
customElements.define('tv-hierarchy', TvHierarchy);
