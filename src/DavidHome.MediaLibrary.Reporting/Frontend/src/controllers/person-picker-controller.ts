import type { Person } from '../models/person';
import type { CursorPage } from '../models/cursor-page';
import type { WorkspaceHost } from '../models/workspace-host';
import { api } from '../services/api-client';
import { PagedListing } from './paged-listing';

/** Basic identity lookup for account/profile selection, independent of watch metrics. */
export class PersonPickerController extends PagedListing<Person> {
  constructor(workspace: WorkspaceHost) {
    super(workspace, (query, signal) =>
      api<CursorPage<Person>>(`/people/choices?${query}`, 'GET', undefined, signal),
    );
  }
}
