using System.Text;
using System.Text.Json;
using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Models;
using Microsoft.Data.Sqlite;

namespace DavidHome.Lensarr.Storage.Sqlite;

internal static class PublicNoticeStorage
{
    internal const string Schema = """
        CREATE TABLE IF NOT EXISTS public_notice_grants(
            id TEXT PRIMARY KEY,batch TEXT NOT NULL,person TEXT NOT NULL,revision INTEGER NOT NULL,
            notices_at TEXT NOT NULL,days INTEGER NOT NULL,preferences TEXT NOT NULL,
            revoked INTEGER NOT NULL DEFAULT 0,deadline TEXT,wait_started TEXT);
        CREATE INDEX IF NOT EXISTS public_notice_grant_batch ON public_notice_grants(batch) WHERE revoked=0;
        CREATE INDEX IF NOT EXISTS public_notice_grant_history ON public_notice_grants(batch);
        CREATE INDEX IF NOT EXISTS public_notice_grant_person ON public_notice_grants(person) WHERE revoked=0;
        CREATE TABLE IF NOT EXISTS public_notice_items(id TEXT PRIMARY KEY,grant_key TEXT NOT NULL,position INTEGER NOT NULL);
        CREATE INDEX IF NOT EXISTS public_notice_item_seek ON public_notice_items(grant_key,position,id);
        CREATE VIRTUAL TABLE IF NOT EXISTS public_notice_search USING fts5(grant_key,search,
            tokenize='unicode61 remove_diacritics 2',prefix='2 3 4');
        """;

    internal static async Task ApplyAsync(SqliteConnection connection, SqliteTransaction transaction, StoredChange change, CancellationToken ct)
    {
        if (change.Type == nameof(PublicNoticeItem))
        {
            await ReportingDb.ExecuteAsync(connection, transaction, """
                DELETE FROM public_notice_search WHERE rowid=(SELECT rowid FROM public_notice_items WHERE id=$id);
                DELETE FROM public_notice_items WHERE id=$id;
                """, ct, ("$id", change.Id)).ConfigureAwait(false);
            if (change.Json is not null)
            {
                var item = JsonSerializer.Deserialize<PublicNoticeItem>(change.Json, ModelJson.Options)!;
                var search = string.Join(' ', new[] { item.Item.Title, item.Item.Reason, item.Item.RequestContext ?? "" }
                    .Concat(item.Item.EpisodeLabels)).Normalize(NormalizationForm.FormKC);
                await ReportingDb.ExecuteAsync(connection, transaction, """
                    INSERT INTO public_notice_items(id,grant_key,position) VALUES($id,$grant,$position);
                    INSERT INTO public_notice_search(rowid,grant_key,search)
                        SELECT rowid,grant_key,$search FROM public_notice_items WHERE id=$id;
                    """, ct, ("$id", change.Id), ("$grant", item.GrantId), ("$position", item.Position), ("$search", search)).ConfigureAwait(false);
            }
        }
        else if (change.Type == nameof(PublicNoticeGrant))
        {
            if (change.Json is null)
            {
                await ReportingDb.ExecuteAsync(connection, transaction,
                    "UPDATE public_notice_grants SET revoked=1 WHERE id=$id", ct, ("$id", change.Id)).ConfigureAwait(false);
            }
            else
            {
                // Never reset a durable revocation, even if an old grant document is restored.
                await ReportingDb.ExecuteAsync(connection, transaction, """
                    INSERT OR IGNORE INTO public_notice_grants(id,batch,person,revision,notices_at,days,preferences)
                    VALUES($id,json_extract($json,'$.batchId'),json_extract($json,'$.personId'),json_extract($json,'$.revision'),
                        json_extract($json,'$.noticesStartedAt'),json_extract($json,'$.noticeDays'),json_extract($json,'$.preferenceFingerprint'));
                    """, ct, ("$id", change.Id), ("$json", change.Json)).ConfigureAwait(false);
            }
        }
        else if (change.Type == nameof(ReportDelivery) && change.Json is not null &&
            JsonSerializer.Deserialize<ReportDelivery>(change.Json, ModelJson.Options) is { Status: DeliveryStatus.Excluded, PublicNoticeGrantId: { } excludedGrant })
        {
            await ReportingDb.ExecuteAsync(connection, transaction,
                "UPDATE public_notice_grants SET revoked=1 WHERE id=$grant", ct, ("$grant", excludedGrant)).ConfigureAwait(false);
        }
        else if (change.Type == nameof(CleanupBatch))
        {
            if (change.Json is null)
            {
                await ReportingDb.ExecuteAsync(connection, transaction,
                    "UPDATE public_notice_grants SET revoked=1 WHERE batch=$id AND revoked=0", ct, ("$id", change.Id)).ConfigureAwait(false);
            }
            else
            {
                await ReportingDb.ExecuteAsync(connection, transaction, """
                    UPDATE public_notice_grants SET revoked=CASE WHEN
                        revision IS NOT json_extract($json,'$.revision') OR
                        json_extract($json,'$.status') NOT IN ('notices','waiting') OR
                        json_extract($json,'$.cancellationRequestedAt') IS NOT NULL OR
                        notices_at IS NOT json_extract($json,'$.noticesStartedAt') OR
                        days IS NOT json_extract($json,'$.noticeDays') OR
                        (deadline IS NOT NULL AND deadline IS NOT json_extract($json,'$.deleteAfter')) OR
                        (wait_started IS NOT NULL AND wait_started IS NOT json_extract($json,'$.noticesCompletedAt')) OR
                        NOT EXISTS(SELECT 1 FROM json_each($json,'$.noticeRecipientIds') WHERE value=public_notice_grants.person)
                        THEN 1 ELSE revoked END,
                        deadline=coalesce(deadline,json_extract($json,'$.deleteAfter')),
                        wait_started=coalesce(wait_started,json_extract($json,'$.noticesCompletedAt'))
                    WHERE batch=$id AND revoked=0;
                    """, ct, ("$id", change.Id), ("$json", change.Json)).ConfigureAwait(false);
            }
        }
        else if (change.Type == nameof(CleanupCancellation) && change.Json is not null)
        {
            await ReportingDb.ExecuteAsync(connection, transaction,
                "UPDATE public_notice_grants SET revoked=1 WHERE batch=$id AND revoked=0 AND revision=json_extract($json,'$.revision')",
                ct, ("$id", change.Id), ("$json", change.Json)).ConfigureAwait(false);
        }
        else if (change.Type == nameof(Person))
        {
            var preferences = change.Json is null ? "" : NoticeTokens.Preferences(JsonSerializer.Deserialize<Person>(change.Json, ModelJson.Options)!);
            var currentCaptures = await ReportingDb.ReadAsync<ReportDelivery>(connection, transaction, """
                SELECT json FROM documents WHERE type='ReportDelivery' AND json_extract(json,'$.currentNoticeScopeCapture.personId')=$id
                    AND ($person IS NULL OR json_extract(json,'$.currentNoticeScopeCapture.privacyEpoch') IS NOT json_extract($person,'$.libraryAccessInvalidatedAt') OR
                        json_extract(json,'$.currentNoticeScopeCapture.identityEpoch') IS NOT json_extract($person,'$.systemIdentityInvalidatedAt'))
                """, ct, ("$id", change.Id), ("$person", change.Json)).ConfigureAwait(false);
            foreach (var delivery in currentCaptures)
            {
                var capture = delivery.CurrentNoticeScopeCapture!;
                var revocation = new CurrentNoticeScopeCaptureRevocation
                {
                    Id = CurrentNoticeScopeCaptureBinding.RevocationId(capture),
                    BatchId = capture.BatchId,
                    Revision = capture.Revision,
                    PersonId = capture.PersonId,
                    At = DateTimeOffset.UtcNow
                };
                await ReportingDb.ExecuteAsync(connection, transaction, """
                    INSERT INTO documents(type,id,json,updated_at) VALUES('CurrentNoticeScopeCaptureRevocation',$id,$json,$at)
                    ON CONFLICT(type,id) DO NOTHING
                    """, ct, ("$id", revocation.Id), ("$json", ModelJson.Change(revocation).Json), ("$at", revocation.At.ToString("O"))).ConfigureAwait(false);
            }
            await ReportingDb.ExecuteAsync(connection, transaction,
                "UPDATE public_notice_grants SET revoked=1 WHERE person=$id AND revoked=0 AND preferences<>$preferences",
                ct, ("$id", change.Id), ("$preferences", preferences)).ConfigureAwait(false);
            var person = change.Json is null ? null : JsonSerializer.Deserialize<Person>(change.Json, ModelJson.Options);
            var acknowledgements = await ReportingDb.ReadAsync<NoticeRecipientAcknowledgement>(connection, transaction,
                """
                SELECT a.json FROM documents a WHERE a.type='NoticeRecipientAcknowledgement' AND json_extract(a.json,'$.personId')=$id
                    AND NOT EXISTS(SELECT 1 FROM documents r WHERE r.type='NoticeRecipientAcknowledgementRevocation' AND r.id=a.id)
                    AND ($person IS NULL OR json_extract(a.json,'$.preferenceFingerprint')<>$preferences OR
                        json_extract(a.json,'$.privacyEpoch') IS NOT json_extract($person,'$.libraryAccessInvalidatedAt') OR
                        json_extract(a.json,'$.identityEpoch') IS NOT json_extract($person,'$.systemIdentityInvalidatedAt'))
                """, ct, ("$id", change.Id), ("$person", change.Json), ("$preferences", preferences)).ConfigureAwait(false);
            foreach (var acknowledgement in acknowledgements)
            {
                if (person is null || acknowledgement.PrivacyEpoch != person.LibraryAccessInvalidatedAt ||
                    acknowledgement.IdentityEpoch != person.SystemIdentityInvalidatedAt ||
                    !NoticeTokens.Equal(acknowledgement.PreferenceFingerprint, preferences))
                {
                    var revoked = new NoticeRecipientAcknowledgementRevocation { Id = acknowledgement.Id, At = DateTimeOffset.UtcNow };
                    await ReportingDb.ExecuteAsync(connection, transaction,
                        "INSERT INTO documents(type,id,json,updated_at) VALUES('NoticeRecipientAcknowledgementRevocation',$id,$json,$at) ON CONFLICT(type,id) DO NOTHING", ct,
                        ("$id", revoked.Id), ("$json", ModelJson.Change(revoked).Json), ("$at", revoked.At.ToString("O"))).ConfigureAwait(false);
                }
            }
        }
    }
}
