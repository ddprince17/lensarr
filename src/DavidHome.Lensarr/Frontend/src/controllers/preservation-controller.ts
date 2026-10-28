import type { PreservationState } from '../models/preservation-state';
import type { ProtectionForm } from '../models/protection-form';
import type { WorkspaceHost } from '../models/workspace-host';
import type { CursorPage } from '../models/cursor-page';
import { PagedListing } from './paged-listing';
import { FeatureController } from './feature-controller';
import { PreservationTitlesController } from './preservation-titles-controller';
import { ManualAiController } from './manual-ai-controller';
import type { RuleDraft } from '../models/rule-draft';

import type { Media } from '../models/media';
import type { Protection } from '../models/protection';
import { protectionItemKeys } from '../models/protection';
import { emptyRule } from '../models/rule';
import type { RuleCondition } from '../models/rule-condition';
import type { RuleOption } from '../models/rule-option';
import {
  condition,
  conditionGroup,
  editableRule,
  ruleDepth,
  ruleNodeCount,
  updateCondition,
} from '../utils/rule-expression';
import type { Vocabulary } from '../models/vocabulary';
import { api } from '../services/api-client';
import { uid } from '../utils/uid';
export class PreservationController extends FeatureController<PreservationState> {
  readonly listing: PagedListing<Protection>;
  readonly titles: PreservationTitlesController;
  readonly manual: ManualAiController<RuleDraft>;
  private ruleRequest?: AbortController;
  private ruleRevision = 0;
  constructor(workspace: WorkspaceHost) {
    super(workspace, {
      exceptions: [],
      vocabulary: { genres: [], tags: [], collections: [], ratings: [], libraryIds: [] },
      rule: emptyRule(),
      ruleMatches: [],
      rulePreviewed: false,
      ruleExplanation: '',
      ruleUnresolved: [],
      rulePrompt: '',
      ruleAcceptedPrompt: null,
      ruleAiLoading: false,
      ruleAiError: '',
      formProtection: { id: '', name: '', expiresAt: '', mode: 'item' },
    });
    this.listing = new PagedListing(
      workspace,
      (query, signal) =>
        api<CursorPage<Protection>>(`/exceptions?${query}`, 'GET', undefined, signal),
      (page) => {
        this.state.exceptions = page.items;
      },
    );
    this.titles = new PreservationTitlesController(workspace);
    this.manual = new ManualAiController(
      workspace,
      '/exceptions',
      (drafts, prompt) => this.applyRuleDraft(drafts[0], prompt),
      () => this.cancelRuleSuggestions(),
    );
  }
  override hostDisconnected() {
    this.cancelPending();
    this.listing.cancel();
  }
  async load() {
    const [, vocabulary] = await Promise.all([
      this.listing.load(),
      api<Vocabulary>('/exceptions/vocabulary'),
    ]);
    this.state.vocabulary = vocabulary;
  }
  public async preserveItem(m: Media) {
    this.cancelPending();
    this.manual.reset();
    this.state.ruleAcceptedPrompt = null;
    this.state.formProtection = {
      id: uid(),
      name: `Preserve ${m.title}`,
      expiresAt: '',
      mode: 'item',
    };
    this.titles.reset([
      { key: m.key, title: m.title, kind: m.kind, year: m.year, available: true },
    ]);
    this.state.rule = emptyRule();
    this.state.ruleMatches = [];
    this.state.rulePreviewed = false;
    this.state.rulePrompt = '';
    this.state.ruleExplanation = '';
    this.state.ruleUnresolved = [];
    this.state.vocabulary = await api('/exceptions/vocabulary');
    await this.workspace.openModal('protection');
  }
  public async newProtection() {
    this.cancelPending();
    this.manual.reset();
    this.state.ruleAcceptedPrompt = null;
    this.state.formProtection = { id: uid(), name: '', expiresAt: '', mode: 'rule' };
    this.titles.reset();
    this.state.rule = emptyRule();
    this.state.ruleMatches = [];
    this.state.rulePreviewed = false;
    this.state.ruleExplanation = '';
    this.state.ruleUnresolved = [];
    this.state.rulePrompt = '';
    this.state.vocabulary = await api('/exceptions/vocabulary');
    await this.workspace.openModal('protection');
  }
  public async editProtection(p: Protection) {
    this.cancelPending();
    this.manual.reset(p.prompt || '');
    this.state.ruleAcceptedPrompt = p.prompt;
    const keys = protectionItemKeys(p);
    this.titles.reset(
      keys.map((key) => ({
        key,
        title: 'Loading title…',
        kind: null,
        year: null,
        available: false,
      })),
      keys.length ? p.prompt : null,
    );
    this.state.formProtection = {
      id: p.id,
      name: p.name,
      expiresAt: p.expiresAt?.slice(0, 10) || '',
      mode: keys.length ? 'item' : p.prompt ? 'ai' : 'rule',
    };
    this.state.rule = p.rule ? editableRule(p.rule) : emptyRule();
    this.state.ruleMatches = [];
    this.state.rulePreviewed = false;
    this.state.rulePrompt = p.prompt || '';
    this.state.ruleExplanation = '';
    this.state.ruleUnresolved = [];
    this.state.vocabulary = await api('/exceptions/vocabulary');
    await this.workspace.openModal('protection');
    if (keys.length) void this.titles.resolveSelection(keys);
  }

  async removeProtection(p: Protection): Promise<void> {
    await api(`/exceptions/${p.id}`, 'DELETE');
    this.workspace.modal = null;
    await this.workspace.loadPage();
  }

  async suggestRule(): Promise<void> {
    this.manual.cancel();
    this.cancelRuleSuggestions();
    const revision = this.ruleRevision;
    const request = (this.ruleRequest = new AbortController());
    const prompt = this.state.rulePrompt;
    this.state.ruleAiLoading = true;
    this.state.ruleAiError = '';
    try {
      const draft = await api<RuleDraft>(
        '/exceptions/ai-draft',
        'POST',
        { prompt },
        request.signal,
      );
      if (revision === this.ruleRevision) this.applyRuleDraft(draft, prompt);
    } catch (error) {
      if (revision === this.ruleRevision && !request.signal.aborted)
        this.state.ruleAiError =
          error instanceof Error
            ? error.message
            : 'AI rule suggestions could not be loaded. Try again.';
    } finally {
      if (revision === this.ruleRevision) this.state.ruleAiLoading = false;
    }
  }

  changeRulePrompt(prompt: string): void {
    this.state.rulePrompt = prompt;
    this.state.ruleAiError = '';
    this.manual.reset(prompt);
  }

  cancelRuleSuggestions(): void {
    this.ruleRequest?.abort();
    ++this.ruleRevision;
    this.state.ruleAiLoading = false;
  }

  cancelPending(): void {
    this.cancelRuleSuggestions();
    this.manual.cancel();
    this.titles.cancelPending();
  }

  private applyRuleDraft(draft: RuleDraft, prompt: string): void {
    this.state.rule = editableRule(draft.rule);
    this.state.ruleMatches = draft.matches;
    this.state.rulePreviewed = true;
    this.state.ruleExplanation = draft.explanation;
    this.state.ruleUnresolved = draft.unresolvedTerms;
    this.state.ruleAcceptedPrompt = prompt;
  }
  async previewRule(): Promise<void> {
    const rule = this.state.rule;
    const matches = await api<PreservationState['ruleMatches']>('/exceptions/preview', 'POST', {
      rule,
    });
    if (this.state.rule !== rule) return;
    this.state.ruleMatches = matches;
    this.state.rulePreviewed = true;
  }

  changeCondition(path: number[], change: (node: RuleCondition) => RuleCondition): void {
    this.cancelRuleSuggestions();
    this.manual.cancel();
    const rule = editableRule(this.state.rule);
    const expression = updateCondition(rule.expression!, path, change);
    if (ruleDepth(expression) > 6 || ruleNodeCount(expression) > 100)
      throw new Error('Use at most 100 conditions and 6 levels of grouping.');
    this.state.rule = { ...rule, expression };
    this.state.ruleMatches = [];
    this.state.rulePreviewed = false;
  }

  addCondition(path: number[], option: RuleOption): void {
    this.changeCondition(path, (node) => ({
      ...node,
      conditions: [...node.conditions, condition(option.field, option.value)],
    }));
  }

  addConditionGroup(path: number[]): void {
    this.changeCondition(path, (node) => ({
      ...node,
      conditions: [...node.conditions, conditionGroup('any')],
    }));
  }

  removeCondition(path: number[]): void {
    const index = path.at(-1);
    this.changeCondition(path.slice(0, -1), (node) => ({
      ...node,
      conditions: node.conditions.filter((_, position) => position !== index),
    }));
  }

  groupConditions(path: number[], selected: number[], match: 'all' | 'any'): void {
    const indices = new Set(selected);
    if (indices.size < 2) return;
    this.changeCondition(path, (node) => {
      if ([...indices].some((index) => !node.conditions[index]))
        throw new RangeError('Select current conditions to group.');
      const first = Math.min(...indices);
      const grouped = conditionGroup(
        match,
        node.conditions.filter((_, index) => indices.has(index)),
      );
      return {
        ...node,
        conditions: node.conditions.flatMap((child, index) =>
          index === first ? [grouped] : indices.has(index) ? [] : [child],
        ),
      };
    });
  }

  ungroupConditions(path: number[]): void {
    const index = path.at(-1);
    this.changeCondition(path.slice(0, -1), (node) => ({
      ...node,
      conditions: node.conditions.flatMap((child, position) =>
        position === index ? child.conditions : [child],
      ),
    }));
  }
  async saveProtection(p: ProtectionForm): Promise<void> {
    this.cancelPending();
    await api(`/exceptions/${p.id}`, 'PUT', {
      name: p.name,
      itemKey: null,
      itemKeys: p.mode === 'item' ? this.titles.state.selected.map((title) => title.key) : [],
      rule: p.mode === 'item' ? null : this.state.rule,
      expiresAt: p.expiresAt ? new Date(p.expiresAt + 'T23:59:59Z').toISOString() : null,
      prompt:
        p.mode === 'item'
          ? this.titles.state.acceptedPrompt
          : p.mode === 'ai'
            ? this.state.ruleAcceptedPrompt
            : null,
    });
    this.workspace.modal = null;
    await this.workspace.loadPage();
  }
}
