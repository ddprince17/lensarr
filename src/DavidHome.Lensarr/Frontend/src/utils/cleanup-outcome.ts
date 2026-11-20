import type { Batch } from '../models/batch';
import type { Target } from '../models/target';

export function cleanupOutcome(batch: Batch) {
  const targets = batch.targets;
  const deleted = (target: Target) =>
    target.status === 'deleted' ||
    !!target.deletedSourceItemIds?.length ||
    target.actions.some((action) => action.kind === 'delete' && action.status === 'succeeded');
  const changed = (target: Target) =>
    deleted(target) || target.actions.some((action) => action.status === 'succeeded');
  const uncertain = (target: Target) =>
    target.status === 'uncertain' ||
    target.actions.some((action) => action.status === 'uncertain') ||
    (!!target.attemptedAt && target.actions.length === 0 && target.status !== 'deleted');
  const total = batch.targetCount ?? targets.length;
  const deletedCount = batch.deletedTargetCount ?? targets.filter(deleted).length;
  const completedCount =
    batch.completedTargetCount ?? targets.filter((target) => target.status === 'deleted').length;
  const changedCount = batch.changedTargetCount ?? targets.filter(changed).length;
  const monitoring =
    batch.monitoringSucceededCount ??
    targets
      .flatMap((target) => target.actions)
      .filter((action) => action.kind === 'unmonitor' && action.status === 'succeeded').length;
  const skipped =
    batch.skippedTargetCount ?? targets.filter((target) => target.status === 'skipped').length;
  const failed =
    batch.failedTargetCount ?? targets.filter((target) => target.status === 'failed').length;
  const unverified = batch.uncertainTargetCount ?? targets.filter(uncertain).length;
  const incomplete = batch.changedTargetCount === undefined && total > targets.length;
  const label = incomplete
    ? 'Outcomes unavailable'
    : unverified
      ? 'Verification required'
      : changedCount === 0
        ? 'No confirmed changes'
        : completedCount < total || deletedCount < total || skipped || failed
          ? 'Partial cleanup'
          : 'Cleanup completed';
  const heading = incomplete
    ? 'Open the title records to inspect the recorded outcomes.'
    : unverified
      ? 'Cleanup finished with unverified outcomes.'
      : changedCount === 0
        ? 'Cleanup finished without confirmed media changes.'
        : completedCount < total || deletedCount < total || skipped || failed
          ? 'Cleanup finished with partial changes.'
          : 'All selected titles have confirmed file-deletion outcomes.';
  const summary = incomplete
    ? 'The plan header does not include outcome counts.'
    : `${deletedCount} ${deletedCount === 1 ? 'title' : 'titles'} with confirmed file deletion · ${monitoring} confirmed monitoring ${monitoring === 1 ? 'change' : 'changes'} · ${skipped} skipped · ${failed} failed · ${unverified} ${unverified === 1 ? 'requires' : 'require'} verification.`;
  return { label, heading, summary };
}

export function cleanupFailureDetail(target: Target): string | null {
  const failure = target.executionFailure;
  if (failure) {
    return `Failed check: ${failure.phase} · ${failure.provider} · ${failure.connectionName}${failure.httpStatus ? ` · HTTP ${failure.httpStatus}` : ''}.`;
  }
  if (
    target.result?.startsWith('The provider returned HTTP ') ||
    target.result?.startsWith('Provider operation failed.')
  ) {
    return 'The failed check and provider were not recorded. Inspect application and provider logs at the execution time before creating a fresh reviewed plan.';
  }
  return null;
}
