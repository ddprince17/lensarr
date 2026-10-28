import { FeatureController } from './feature-controller';
import type { WorkspaceHost } from '../models/workspace-host';
import type { PreservationTitlesState } from '../models/preservation-titles-state';
import type { PreservationTitle } from '../models/preservation-title';
import type { PreservationTitlePage } from '../models/preservation-title-page';
import type { TitleSelectionDraft } from '../models/title-selection-draft';
import { api } from '../services/api-client';
import { ManualAiController } from './manual-ai-controller';

/** Owns cancellable catalog searches and reviewed explicit-title selections. */
export class PreservationTitlesController extends FeatureController<PreservationTitlesState> {
  private searchRequest?: AbortController;
  private selectionRequest?: AbortController;
  private aiRequest?: AbortController;
  private searchTimer?: ReturnType<typeof setTimeout>;
  private searchRevision = 0;
  private selectionRevision = 0;
  private aiRevision = 0;
  private unresolvedKeys: string[] = [];
  readonly maximumTitles = 5000;
  readonly manual: ManualAiController<TitleSelectionDraft>;

  constructor(workspace: WorkspaceHost) {
    super(workspace, {
      selected: [],
      selectionLoading: false,
      selectionError: '',
      query: '',
      choices: [],
      choice: null,
      page: 0,
      hasMore: false,
      nextCursor: null,
      searchLoading: false,
      searchError: '',
      prompt: '',
      acceptedPrompt: null,
      proposalPrompt: '',
      proposal: null,
      proposalSelection: [],
      aiLoading: false,
      aiError: '',
    });
    this.manual = new ManualAiController(
      workspace,
      '/exceptions/titles',
      (drafts, prompt) => {
        this.applyProposal(
          {
            items: [
              ...new Map(
                drafts.flatMap((draft) => draft.items).map((item) => [item.title.key, item]),
              ).values(),
            ],
            explanation: [...new Set(drafts.map((draft) => draft.explanation))].join('\n'),
            unresolvedTerms: [
              ...new Map(
                drafts
                  .flatMap((draft) => draft.unresolvedTerms)
                  .map((term) => [term.toLocaleLowerCase(), term]),
              ).values(),
            ],
            catalogCount: this.manual.state.exported?.catalogCount ?? 0,
          },
          prompt,
        );
      },
      () => {
        this.cancelSuggestions();
        this.state.proposal = null;
        this.state.proposalSelection = [];
        this.state.aiError = '';
      },
      () => this.cancelSuggestions(),
    );
  }

  override hostDisconnected(): void {
    this.cancelPending();
  }

  reset(selected: PreservationTitle[] = [], prompt: string | null = null): void {
    this.cancelPending();
    this.unresolvedKeys = [];
    this.manual.reset(prompt ?? '');
    Object.assign(this.state, {
      selected,
      selectionError: '',
      query: '',
      choices: [],
      choice: null,
      page: 0,
      hasMore: false,
      nextCursor: null,
      searchError: '',
      prompt: prompt ?? '',
      acceptedPrompt: prompt,
      proposalPrompt: '',
      proposal: null,
      proposalSelection: [],
      aiError: '',
    });
  }

  async resolveSelection(keys: string[]): Promise<void> {
    this.unresolvedKeys = keys;
    this.selectionRequest?.abort();
    const revision = ++this.selectionRevision;
    const request = (this.selectionRequest = new AbortController());
    this.state.selectionLoading = true;
    this.state.selectionError = '';
    try {
      const selected = await api<PreservationTitle[]>(
        '/exceptions/titles/resolve',
        'POST',
        { itemKeys: keys },
        request.signal,
      );
      if (revision === this.selectionRevision) {
        this.state.selected = selected;
        this.unresolvedKeys = [];
      }
    } catch (error) {
      if (revision === this.selectionRevision && !request.signal.aborted)
        this.state.selectionError =
          error instanceof Error ? error.message : 'Selected titles could not be loaded.';
    } finally {
      if (revision === this.selectionRevision) this.state.selectionLoading = false;
    }
  }

  resumeSelection(): void {
    if (this.unresolvedKeys.length && !this.state.selectionLoading)
      void this.resolveSelection(this.unresolvedKeys);
  }

  queueSearch(query: string): void {
    this.cancelSearch();
    this.state.query = query;
    this.state.choice = null;
    this.state.choices = [];
    this.state.page = 0;
    this.state.searchError = '';
    this.state.searchLoading = true;
    this.searchTimer = setTimeout(() => {
      void this.searchTitles(query);
    }, 200);
  }

  async searchTitles(query: string, append = false): Promise<void> {
    this.cancelSearch();
    const revision = this.searchRevision;
    const request = (this.searchRequest = new AbortController());
    const cursor =
      append && this.state.nextCursor ? `&cursor=${encodeURIComponent(this.state.nextCursor)}` : '';
    this.state.query = query;
    this.state.searchLoading = true;
    this.state.searchError = '';
    if (!append) {
      this.state.choices = [];
      this.state.page = 0;
    }
    try {
      const result = await api<PreservationTitlePage>(
        `/exceptions/titles?search=${encodeURIComponent(query)}&pageSize=24${cursor}`,
        'GET',
        undefined,
        request.signal,
      );
      if (revision !== this.searchRevision) return;
      this.state.choices = [
        ...new Map(
          [...(append ? this.state.choices : []), ...result.items]
            .slice(-96)
            .map((title) => [title.key, title]),
        ).values(),
      ];
      this.state.page = append ? this.state.page + 1 : 1;
      this.state.hasMore = result.hasMore;
      this.state.nextCursor = result.nextCursor;
    } catch (error) {
      if (revision === this.searchRevision && !request.signal.aborted)
        this.state.searchError =
          error instanceof Error ? error.message : 'Titles could not be loaded. Try again.';
    } finally {
      if (revision === this.searchRevision) this.state.searchLoading = false;
    }
  }

  cancelSearch(): void {
    clearTimeout(this.searchTimer);
    this.searchRequest?.abort();
    ++this.searchRevision;
    this.state.searchLoading = false;
  }

  choose(title: PreservationTitle): void {
    if (this.state.selected.some((selected) => selected.key === title.key)) return;
    this.cancelSearch();
    this.state.choice = title;
    this.state.query = title.title;
  }

  addChoice(): void {
    if (
      !this.state.choice ||
      this.state.selectionLoading ||
      this.state.selected.length >= this.maximumTitles
    )
      return;
    if (!this.state.selected.some((title) => title.key === this.state.choice!.key))
      this.state.selected = [...this.state.selected, this.state.choice];
    this.state.choice = null;
    this.state.query = '';
    void this.searchTitles('');
  }

  removeTitle(key: string): void {
    this.state.selected = this.state.selected.filter((title) => title.key !== key);
  }

  changePrompt(prompt: string): void {
    this.cancelSuggestions();
    this.state.prompt = prompt;
    this.state.proposal = null;
    this.state.proposalSelection = [];
    this.state.aiError = '';
    this.manual.reset(prompt);
  }

  async suggestTitles(): Promise<void> {
    this.manual.cancel();
    this.cancelSuggestions();
    const revision = this.aiRevision;
    const request = (this.aiRequest = new AbortController());
    const prompt = this.state.prompt;
    this.state.aiLoading = true;
    this.state.aiError = '';
    this.state.proposal = null;
    this.state.proposalSelection = [];
    try {
      const proposal = await api<TitleSelectionDraft>(
        '/exceptions/titles/ai-draft',
        'POST',
        { prompt },
        request.signal,
      );
      if (revision !== this.aiRevision) return;
      this.applyProposal(proposal, prompt);
    } catch (error) {
      if (revision === this.aiRevision && !request.signal.aborted)
        this.state.aiError =
          error instanceof Error
            ? error.message
            : 'AI title suggestions could not be loaded. Try again.';
    } finally {
      if (revision === this.aiRevision) this.state.aiLoading = false;
    }
  }

  private applyProposal(proposal: TitleSelectionDraft, prompt: string): void {
    this.state.proposal = proposal;
    this.state.proposalPrompt = prompt;
    this.state.proposalSelection = proposal.items
      .map((suggestion) => suggestion.title.key)
      .filter((key) => !this.state.selected.some((title) => title.key === key));
  }

  selectSuggestion(key: string, selected: boolean): void {
    this.state.proposalSelection = selected
      ? [...new Set([...this.state.proposalSelection, key])]
      : this.state.proposalSelection.filter((value) => value !== key);
  }

  addSuggestions(): void {
    if (this.state.selectionLoading) return;
    const selected = new Set(this.state.proposalSelection);
    const next = [
      ...new Map(
        [
          ...this.state.selected,
          ...(this.state.proposal?.items
            .filter((suggestion) => selected.has(suggestion.title.key))
            .map((suggestion) => suggestion.title) ?? []),
        ].map((title) => [title.key, title]),
      ).values(),
    ];
    if (next.length > this.maximumTitles) {
      this.state.aiError = `Choose at most ${this.maximumTitles} titles per preservation rule. Refine the prompt or deselect suggestions.`;
      return;
    }
    this.state.selected = next;
    if (selected.size > 0) this.state.acceptedPrompt = this.state.proposalPrompt;
    this.state.proposalSelection = [];
  }

  cancelSuggestions(): void {
    this.aiRequest?.abort();
    ++this.aiRevision;
    this.state.aiLoading = false;
  }

  cancelPending(): void {
    this.manual.cancel();
    this.cancelSearch();
    this.selectionRequest?.abort();
    ++this.selectionRevision;
    this.state.selectionLoading = false;
    this.cancelSuggestions();
  }
}
