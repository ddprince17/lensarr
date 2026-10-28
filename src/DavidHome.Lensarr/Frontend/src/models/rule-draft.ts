import type { Rule } from './rule';
import type { RuleMatch } from './rule-match';

export interface RuleDraft {
  rule: Rule;
  explanation: string;
  unresolvedTerms: string[];
  matches: RuleMatch[];
}
