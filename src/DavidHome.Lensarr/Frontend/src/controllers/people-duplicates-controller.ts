import type { CursorPage } from '../models/cursor-page';
import type { PeopleDuplicatesState } from '../models/people-duplicates-state';
import type { PersonDuplicate } from '../models/person-duplicate';
import type { WorkspaceHost } from '../models/workspace-host';
import { api } from '../services/api-client';
import { FeatureController } from './feature-controller';
import { PagedListing } from './paged-listing';

export class PeopleDuplicatesController extends FeatureController<PeopleDuplicatesState> {
  readonly listing: PagedListing<PersonDuplicate>;

  constructor(
    workspace: WorkspaceHost,
    private readonly profilesChanged: () => Promise<void>,
  ) {
    super(workspace, { open: false, checked: false, review: null, keepId: '' });
    this.listing = new PagedListing(
      workspace,
      (query, signal) =>
        api<CursorPage<PersonDuplicate>>(`/people/duplicates?${query}`, 'GET', undefined, signal),
      () => {
        this.state.checked = true;
      },
    );
    this.listing.state.pageSize = 12;
  }

  async setOpen(open: boolean): Promise<void> {
    if (open === this.state.open || (open && !this.workspace.admin)) return;
    this.state.open = open;
    if (open) await this.load();
    else this.listing.cancel();
  }

  async load(): Promise<void> {
    if (this.workspace.admin) await this.listing.load();
  }

  async review(match: PersonDuplicate): Promise<void> {
    this.state.review = match;
    this.state.keepId = match.second.id;
    await this.workspace.openModal('personDuplicate');
  }

  async combine(): Promise<void> {
    const match = this.state.review;
    if (!match) return;
    const keep = this.state.keepId;
    if (![match.first.id, match.second.id].includes(keep)) return;
    const source = keep === match.first.id ? match.second.id : match.first.id;
    await api(`/people/${encodeURIComponent(source)}/merge`, 'POST', {
      targetPersonId: keep,
      ...(match.username ? { matchingUsername: match.username } : { matchingEmail: match.email }),
    });
    this.workspace.modal = null;
    this.state.review = null;
    this.listing.reset();
    await Promise.all([this.load(), this.profilesChanged()]);
  }

  async keepSeparate(match: PersonDuplicate): Promise<void> {
    await api(`/people/duplicates/${encodeURIComponent(match.first.id)}/keep-separate`, 'POST', {
      targetPersonId: match.second.id,
      ...(match.username ? { username: match.username } : { email: match.email }),
    });
    if (this.state.review === match) {
      this.workspace.modal = null;
      this.state.review = null;
    }
    this.listing.reset();
    await this.load();
  }
}
