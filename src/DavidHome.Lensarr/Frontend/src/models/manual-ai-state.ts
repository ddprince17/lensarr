import type { ManualAiExport } from './manual-ai-export';

export interface ManualAiState {
  method: 'manual' | 'openai';
  prompt: string;
  exported: ManualAiExport | null;
  responses: string[];
  part: number;
  validatedParts: number[];
  busy: boolean;
  error: string;
  copyStatus: string;
  copyFallback: boolean;
}
