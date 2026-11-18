namespace DavidHome.Lensarr.Models;

/// <summary>Current canonical recipient and alias facts, without unrelated profiles or provider credentials.</summary>
/// <param name="People">The requested canonical identity and retained aliases.</param>
/// <param name="Accounts">Only contributing accounts and known-system classification evidence.</param>
/// <param name="Connections">Only provider classification metadata.</param>
public sealed record NoticeRecipientFacts(Person[] People, ExternalUser[] Accounts, Connection[] Connections);
