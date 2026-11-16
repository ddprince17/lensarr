using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Core;

/// <summary>Current classified people plus provider-account proof; historical markers alone cannot authorize exclusions.</summary>
internal sealed record NoticeRecipientEvidence(Dictionary<string, Person> People, IReadOnlySet<string> ProvenSystemPeople);
