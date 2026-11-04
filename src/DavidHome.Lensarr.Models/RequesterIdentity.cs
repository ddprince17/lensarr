namespace DavidHome.Lensarr.Models;

/// <summary>How much retained evidence supports the requester's identity.</summary>
public enum RequesterIdentity
{
    /// <summary>The account maps to an existing visible canonical People profile.</summary>
    Linked,
    /// <summary>A provider name is retained without a usable canonical People mapping.</summary>
    Unmapped,
    /// <summary>No usable requester name or mapped profile is retained.</summary>
    Unavailable
}
