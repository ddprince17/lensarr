import type { PreservationTitle } from './preservation-title';
import type { TitleSelectionDraft } from './title-selection-draft';

export interface PreservationTitlesState {
  selected: PreservationTitle[];
  selectionLoading: boolean;
  selectionError: string;
  query: string;
  choices: PreservationTitle[];
  choice: PreservationTitle | null;
  page: number;
  hasMore: boolean;
  nextCursor: string | null;
  searchLoading: boolean;
  searchError: string;
  prompt: string;
  acceptedPrompt: string | null;
  proposalPrompt: string;
  proposal: TitleSelectionDraft | null;
  proposalSelection: string[];
  aiLoading: boolean;
  aiError: string;
}
