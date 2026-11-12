import type { MediaPathContext } from '../models/media-path-context';
import { mediaScopeRoute } from '../services/media-overview-api';
import type { MediaRequester } from '../models/media-requester';
import type { MediaRequesterReport } from '../models/media-requester-report';
import type { WorkspaceHost } from '../models/workspace-host';
import { api } from '../services/api-client';
import { PagedListing } from './paged-listing';

/** Independent of the watch period, provider requests, cleanup state and the parent dialog's loading. */
export class MediaRequestersController extends PagedListing<MediaRequester> {
  report?: MediaRequesterReport;

  constructor(host: WorkspaceHost, titleKey: string, scope?: MediaPathContext) {
    super(
      host,
      async (query, signal) => {
        const report = await api<MediaRequesterReport>(
          `${scope ? mediaScopeRoute(scope) : `/library/${encodeURIComponent(titleKey)}`}/requesters?${query}`,
          'GET',
          undefined,
          signal,
        );
        return { ...report.requests, report };
      },
      (page) => {
        this.report = (page as typeof page & { report: MediaRequesterReport }).report;
      },
    );
    this.state.pageSize = 12;
  }
}
