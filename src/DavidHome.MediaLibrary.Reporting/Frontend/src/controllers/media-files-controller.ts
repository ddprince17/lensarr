import type { MediaFile } from '../models/media-file';
import type { CursorPage } from '../models/cursor-page';
import type { WorkspaceHost } from '../models/workspace-host';
import { api } from '../services/api-client';
import { PagedListing } from './paged-listing';

/** Loads file inventory only when an administrator expands a catalog source. */
export class MediaFilesController extends PagedListing<MediaFile> {
  constructor(workspace: WorkspaceHost, titleKey: string, connectionId: string) {
    super(workspace, (query, signal) =>
      api<CursorPage<MediaFile>>(
        `/library/${encodeURIComponent(titleKey)}/sources/${encodeURIComponent(connectionId)}/files?${query}`,
        'GET',
        undefined,
        signal,
      ),
    );
  }
}
