using DavidHome.MediaLibrary.Reporting.Models;

namespace DavidHome.MediaLibrary.Reporting.Contracts;

/// <summary>Optional interpretation of an exclusion prompt into a reviewable metadata rule.</summary>
public interface IExceptionRuleInterpreter
{
    /// <summary>Proposes a constrained metadata exception for human review, without saving or deleting media.</summary>
    /// <param name="prompt">The administrator&apos;s exclusion request, without viewing data or credentials.</param>
    /// <param name="vocabulary">Supported metadata values from the current local library.</param>
    /// <param name="settings">Editable application analytics or provider configuration.</param>
    /// <param name="cancellationToken">Cancellation requested by the caller or host shutdown.</param>
    /// <returns>The proposed rule, explanation and any unresolved prompt terms.</returns>
    Task<RuleDraft> InterpretAsync(string prompt, RuleVocabulary vocabulary, AppSettings settings, CancellationToken cancellationToken);
}
