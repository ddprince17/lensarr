import { html, nothing } from 'lit';
import type { SyncProgress } from '../models/sync-progress';
import { number } from '../utils/formatting';
import { syncDuration, syncPhaseLabel } from '../utils/sync-progress';

export const syncProgress = (progress: SyncProgress) =>
  html`<span>
    <strong>${syncPhaseLabel(progress.phase)}</strong> ·
    ${syncDuration(progress.elapsedMilliseconds)} elapsed · Last progress
    ${syncDuration(progress.lastProgressAgoMilliseconds)} ago
    ${progress.phase.startsWith('reading') && progress.pagesRead > 0 ? html`<br />${number(progress.catalogRowsRead)} catalog entries · ${number(progress.counterRowsRead)} user-data entries · ${number(progress.pagesRead)} pages processed` : nothing}
    ${progress.phase === 'artwork' && progress.imagesTotal != null ? html`<br />${number(progress.imagesProcessed)} / ${number(progress.imagesTotal)} images checked` : nothing}
    ${!progress.phase.startsWith('reading') && progress.phase !== 'artwork' && progress.mediaPrepared != null ? html`<br />${number(progress.mediaPrepared)} media records · ${number(progress.countersPrepared ?? 0)} counters prepared` : nothing}
    ${progress.recordsTotal != null ? html`<br />${number(progress.recordsProcessed)} / ${number(progress.recordsTotal)} records processed in pending save` : nothing}
  </span>`;
