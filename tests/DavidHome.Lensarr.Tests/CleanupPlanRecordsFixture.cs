using DavidHome.Lensarr.Models;
using DavidHome.Lensarr.Core;

namespace DavidHome.Lensarr.Tests;

internal static class CleanupPlanRecordsFixture
{
    internal static CleanupBatch Batch(string id = "frozen", BatchStatus status = BatchStatus.Draft)
    {
        return new CleanupBatch
        {
            Id = id,
            Name = "Frozen plan " + id,
            Revision = 3,
            CreatedAt = DateTimeOffset.UtcNow.AddYears(-2),
            CreatedBy = "Former administrator",
            Status = status,
            Targets = Enumerable.Range(0, 441).Select(index => new CleanupTarget
            {
                ItemKey = id + "-" + index.ToString("D3"),
                Title = (id == "other" ? "Other title " : "Frozen title ") + index.ToString("D3") + (index == 440 ? " — Été" : ""),
                Reason = "Original captured reason " + index,
                Fingerprint = "frozen-proof-" + index,
                EstimatedBytes = (index < 41 ? index == 40 ? 18 : 22 : 1) * 1000,
                SourceItemIds = [Identity.For(id, index.ToString())],
                EpisodeSourceItemIds = index < 41 ? Enumerable.Range(1, index == 40 ? 18 : 22).Select(number => Identity.For(id, index.ToString(), number.ToString())).ToArray() : [],
                AssetKeys = Enumerable.Range(1, index < 41 ? index == 40 ? 18 : 22 : 1).Select(number => "asset:" + Identity.For(id, index.ToString(), number.ToString())).ToArray(),
                Status = index == 440 ? TargetStatus.Uncertain : TargetStatus.Pending,
                EpisodeLabels = index < 41 ? Enumerable.Range(1, index == 40 ? 18 : 22).Select(number => "Season 1 Episode " + number).ToArray() : [],
                Actions = index == 440 ? [new CleanupAction
                {
                    Kind = "unmonitor",
                    ConnectionName = "Retired source",
                    Status = "uncertain",
                    AttemptedAt = DateTimeOffset.UtcNow.AddYears(-1),
                    Result = "Independently verify this original outcome"
                }] : []
            }).ToList()
        };
    }
}
