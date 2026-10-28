import type { Protection } from './protection';
import type { ProtectionForm } from './protection-form';
import type { Rule } from './rule';
import type { RuleMatch } from './rule-match';
import type { Vocabulary } from './vocabulary';
export interface PreservationState {
  exceptions: Protection[];
  vocabulary: Vocabulary;
  rule: Rule;
  ruleMatches: RuleMatch[];
  rulePreviewed: boolean;
  ruleExplanation: string;
  ruleUnresolved: string[];
  rulePrompt: string;
  ruleAcceptedPrompt: string | null;
  ruleAiLoading: boolean;
  ruleAiError: string;
  formProtection: ProtectionForm;
}
