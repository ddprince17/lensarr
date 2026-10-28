import { FeatureController } from './feature-controller';
import type { ManualAiState } from '../models/manual-ai-state';
import type { ManualAiExport } from '../models/manual-ai-export';
import type { WorkspaceHost } from '../models/workspace-host';
import { api } from '../services/api-client';

/** Owns bounded copy/paste exchanges; only a complete validated set reaches the existing editor. */
export class ManualAiController<T> extends FeatureController<ManualAiState> {
  private request?: AbortController;
  private revision = 0;
  private results = new Map<number, T>();

  constructor(
    workspace: WorkspaceHost,
    private readonly endpoint: string,
    private readonly complete: (drafts: T[], prompt: string) => void,
    private readonly invalidate: () => void,
    private readonly stopConnected: () => void = invalidate,
  ) {
    super(workspace, {
      method: 'manual',
      prompt: '',
      exported: null,
      responses: [],
      part: 0,
      validatedParts: [],
      busy: false,
      error: '',
      copyStatus: '',
      copyFallback: false,
    });
  }

  override hostDisconnected(): void {
    this.suspend();
  }

  reset(prompt = ''): void {
    this.cancel();
    this.invalidate();
    this.results.clear();
    Object.assign(this.state, {
      prompt,
      exported: null,
      responses: [],
      part: 0,
      validatedParts: [],
      error: '',
      copyStatus: '',
      copyFallback: false,
    });
  }

  setMethod(method: ManualAiState['method']): void {
    this.suspend();
    this.state.method = method;
  }

  async prepare(): Promise<void> {
    this.reset(this.state.prompt);
    if (this.state.prompt.trim().length < 3 || this.state.prompt.length > 2000) {
      this.state.error = 'Enter a prompt between 3 and 2,000 characters.';
      return;
    }
    const revision = this.revision;
    const request = (this.request = new AbortController());
    this.state.busy = true;
    try {
      const exported = await api<ManualAiExport>(
        `${this.endpoint}/ai-prompts`,
        'POST',
        { prompt: this.state.prompt },
        request.signal,
      );
      if (revision !== this.revision) return;
      this.state.exported = exported;
      this.state.responses = exported.prompts.map(() => '');
    } catch (error) {
      if (revision === this.revision && !request.signal.aborted)
        this.state.error =
          error instanceof Error ? error.message : 'Prompts could not be prepared. Try again.';
    } finally {
      if (revision === this.revision) this.state.busy = false;
    }
  }

  selectPart(part: number): void {
    if (!this.state.exported || part < 0 || part >= this.state.exported.prompts.length) return;
    this.cancel();
    this.state.part = part;
    this.state.error = '';
    this.state.copyStatus = '';
    this.state.copyFallback = false;
  }

  changeResponse(response: string): void {
    this.cancel();
    this.invalidate();
    this.results.delete(this.state.part);
    this.state.responses = this.state.responses.map((value, index) =>
      index === this.state.part ? response : value,
    );
    this.state.validatedParts = [...this.results.keys()];
    this.state.error = '';
  }

  async importResponse(): Promise<void> {
    const exported = this.state.exported;
    const part = this.state.part;
    const response = this.state.responses[part] ?? '';
    if (!exported || !response.trim()) return;
    this.cancel();
    this.invalidate();
    const revision = this.revision;
    const request = (this.request = new AbortController());
    this.state.busy = true;
    this.state.error = '';
    try {
      const draft = await api<T>(
        `${this.endpoint}/ai-import`,
        'POST',
        { prompt: this.state.prompt, requestId: exported.requestId, part: part + 1, response },
        request.signal,
      );
      if (revision !== this.revision) return;
      this.results.set(part, draft);
      this.state.validatedParts = [...this.results.keys()].sort((a, b) => a - b);
      if (this.results.size === exported.prompts.length)
        this.complete(
          exported.prompts.map((_, index) => this.results.get(index)!),
          this.state.prompt,
        );
    } catch (error) {
      if (revision === this.revision && !request.signal.aborted)
        this.state.error =
          error instanceof Error ? error.message : 'The reply could not be validated. Try again.';
    } finally {
      if (revision === this.revision) this.state.busy = false;
    }
  }

  async copyPrompt(): Promise<void> {
    const prompt = this.state.exported?.prompts[this.state.part];
    if (!prompt) return;
    const revision = this.revision;
    const part = this.state.part;
    try {
      await navigator.clipboard.writeText(prompt);
      if (revision === this.revision && part === this.state.part) {
        this.state.copyStatus = 'Prompt copied. Paste it into your preferred AI chat.';
        this.state.copyFallback = false;
      }
    } catch {
      if (revision === this.revision && part === this.state.part) {
        this.state.copyStatus =
          'Clipboard access is unavailable. Select and copy the prompt below.';
        this.state.copyFallback = true;
      }
    }
  }

  cancel(): void {
    this.request?.abort();
    ++this.revision;
    this.state.busy = false;
  }

  suspend(): void {
    this.cancel();
    this.stopConnected();
  }
}
