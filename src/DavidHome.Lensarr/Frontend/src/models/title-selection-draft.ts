import type { TitleSuggestion } from './title-suggestion';

export interface TitleSelectionDraft {
  items: TitleSuggestion[];
  explanation: string;
  unresolvedTerms: string[];
  catalogCount: number;
}
