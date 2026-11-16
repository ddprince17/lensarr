using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Contracts;

/// <summary>Protects durable private mail and paging state with separate application purposes.</summary>
public interface INoticeProtection
{
    /// <summary>Protects mail and its bearer together for persistence.</summary>
    /// <param name="content">The prepared private mail.</param>
    /// <returns>The authenticated encrypted envelope.</returns>
    string ProtectMail(NoticeMailContent content);
    /// <summary>Reads a protected mail envelope without minting any capability.</summary>
    /// <param name="ciphertext">The durable protected mail.</param>
    /// <returns>The prepared content for SMTP submission.</returns>
    NoticeMailContent ReadMail(string ciphertext);
    /// <summary>Protects continuation state for one grant and search.</summary>
    /// <param name="cursor">The continuation state.</param>
    /// <returns>The authenticated opaque cursor.</returns>
    string ProtectCursor(PublicNoticeCursor cursor);
    /// <summary>Validates continuation state, returning null for untrusted or tampered input.</summary>
    /// <param name="ciphertext">The opaque cursor.</param>
    /// <returns>The protected state, or null when invalid.</returns>
    PublicNoticeCursor? ReadCursor(string ciphertext);
}
