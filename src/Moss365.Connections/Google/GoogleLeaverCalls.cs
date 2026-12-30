using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Nodes;
using Moss365.Core.Changes;
using Moss365.Core.Google;
using Moss365.Core.Localization;

namespace Moss365.Connections.Google;

/// <summary>
/// What an offboarding asks of Google (G3): the groups of a user, Drive and Calendar to a successor (Data Transfer API),
/// and the mailbox as PST: Vault makes the export in a matter of its own, Cloud Storage gives the files, and afterwards
/// the export and its matter are removed again.
/// </summary>
public sealed partial class GoogleConnection
{
    internal const string DataTransfer = "https://admin.googleapis.com/admin/datatransfer/v1";
    internal const string Vault = "https://vault.googleapis.com/v1";
    internal const string Storage = "https://storage.googleapis.com/storage/v1";

    /// <summary>The first pause before a step for a user that was only just made is tried again.</summary>
    internal TimeSpan RetryDelay { get; init; } = TimeSpan.FromSeconds(2);

    /// <summary>The users this plan made: Google may need a moment before the rest of Google knows them.</summary>
    private readonly HashSet<string> _justMade = new(StringComparer.OrdinalIgnoreCase);

    public async Task<IReadOnlyList<GoogleMembership>?> ReadGroupsOfAsync(string user, CancellationToken cancel)
    {
        var groups = (await AllAsync($"{Directory}/groups?userKey={Key(user)}&maxResults=200", "groups", cancel)).Select(ToGroup).ToList();
        var output = new List<GoogleMembership>();
        foreach (var g in groups)
        {
            try
            {
                var m = await GetAsync($"{Directory}/groups/{Key(g.Email)}/members/{Key(user)}", cancel);
                var role = S(m, "role") is { Length: > 0 } r ? r : GoogleGroupPlans.Member;
                var last = role == GoogleGroupPlans.Owner
                           && Items(await GetAsync($"{Directory}/groups/{Key(g.Email)}/members?roles=OWNER&maxResults=2", cancel), "members").Count() == 1;
                output.Add(new GoogleMembership(g, new Core.Inventory.GoogleMember(user, role, "USER"), last));
            }
            catch (GoogleError ex) when (ex.Status == HttpStatusCode.NotFound)
            {
                // Out of the group in the meantime, or a member only through another group
            }
        }

        return output.OrderBy(x => x.Group.Email, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>A step for a user that this plan just made: Google may answer "not found" for a few seconds.</summary>
    private async Task<ChangeResult> KnownAsync(Change w, string user, Func<Task<ChangeResult>> step, CancellationToken cancel)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                return await step();
            }
            catch (GoogleError ex) when (attempt < 3 && ex.Status == HttpStatusCode.NotFound && _justMade.Contains(user))
            {
                await Task.Delay(RetryDelay * Math.Pow(2, attempt), cancel);
            }
        }
    }

    /// <summary>All of Drive (shared and private files) and the coming events; Google does it in the background.</summary>
    private async Task<ChangeResult> TransferAsync(Change w, CancellationToken cancel)
    {
        var body = new JsonObject
        {
            ["oldOwnerUserId"] = w.Target,
            ["newOwnerUserId"] = w.P("naarId"),
            ["applicationDataTransfers"] = new JsonArray(
                new JsonObject
                {
                    ["applicationId"] = GoogleLeaver.Drive,
                    ["applicationTransferParams"] = new JsonArray(new JsonObject { ["key"] = "PRIVACY_LEVEL", ["value"] = new JsonArray("PRIVATE", "SHARED") }),
                },
                new JsonObject { ["applicationId"] = GoogleLeaver.Calendar }),
        };
        var made = await SendAsync(HttpMethod.Post, $"{DataTransfer}/transfers", body, cancel);
        return ChangeResult.Ok(w, S(made, "id"));
    }

    /// <summary>A matter with one export of the whole mailbox; when the export cannot start, the empty matter goes again.</summary>
    private async Task<ChangeResult> ExportAsync(Change w, CancellationToken cancel)
    {
        var name = ExportName(w.Target, DateTime.Now);
        var matter = S(await SendAsync(HttpMethod.Post, $"{Vault}/matters", new JsonObject { ["name"] = name, ["description"] = "Moss365" }, cancel), "matterId");
        try
        {
            var export = await SendAsync(HttpMethod.Post, $"{Vault}/matters/{Key(matter)}/exports", new JsonObject
            {
                ["name"] = name,
                ["query"] = new JsonObject
                {
                    ["corpus"] = "MAIL",
                    ["dataScope"] = "ALL_DATA",
                    ["method"] = "ACCOUNT",
                    ["accountInfo"] = new JsonObject { ["emails"] = new JsonArray(w.Target) },
                },
                ["exportOptions"] = new JsonObject
                {
                    ["mailOptions"] = new JsonObject { ["exportFormat"] = "PST", ["showConfidentialModeContent"] = true, ["useNewExport"] = true },
                },
            }, cancel);
            return ChangeResult.Ok(w, $"{matter}/{S(export, "id")}");
        }
        catch (GoogleError)
        {
            try
            {
                await RemoveMatterAsync(matter, cancel);
            }
            catch (GoogleError)
            {
                // The first error says what is wrong; an empty matter does no harm
            }

            throw;
        }
    }

    /// <summary>A name without the characters that keep Vault from giving the files.</summary>
    internal static string ExportName(string address, DateTime now)
        => new string($"Moss365 {address.Split('@')[0]} {now.ToString("yyyy-MM-dd HHmmss", CultureInfo.InvariantCulture)}".Where(c => char.IsLetterOrDigit(c) || c is ' ' or '-' or '.' or '_').ToArray());

    private async Task RemoveMatterAsync(string matter, CancellationToken cancel)
    {
        // Only a closed matter can be deleted
        await SendAsync(HttpMethod.Post, $"{Vault}/matters/{Key(matter)}:close", new JsonObject(), cancel);
        await SendAsync(HttpMethod.Delete, $"{Vault}/matters/{Key(matter)}", null, cancel);
    }

    private async Task<ChangeResult> RemoveExportAsync(Change w, CancellationToken cancel)
    {
        var (matter, export) = ExportId(w.Target);
        try
        {
            await SendAsync(HttpMethod.Delete, $"{Vault}/matters/{Key(matter)}/exports/{Key(export)}", null, cancel);
        }
        catch (GoogleError ex) when (ex.Status == HttpStatusCode.NotFound)
        {
            // Google removed it itself after fifteen days; the matter is still there
        }

        return await AlreadyAsync(w, async () =>
        {
            await RemoveMatterAsync(matter, cancel);
            return default;
        }, HttpStatusCode.NotFound, "google.export.already-gone", cancel);
    }

    private static (string Matter, string Export) ExportId(string id)
        => id.Split('/') is [{ Length: > 0 } matter, { Length: > 0 } export] ? (matter, export) : throw new InvalidOperationException(Texts.T["google.export.gone"]);

    public async Task<GoogleJobStatus?> ReadJobAsync(GoogleJob job, CancellationToken cancel)
    {
        try
        {
            if (job.Kind == GoogleJobKind.Transfer)
            {
                var t = await GetAsync($"{DataTransfer}/transfers/{Key(job.Id)}", cancel);
                var code = S(t, "overallTransferStatusCode");
                var failed = Items(t, "applicationDataTransfers").Where(a => string.Equals(S(a, "applicationTransferStatus"), "failed", StringComparison.OrdinalIgnoreCase))
                    .Select(a => S(a, "applicationId") switch { GoogleLeaver.Drive => "Drive", GoogleLeaver.Calendar => "Calendar", var other => other }).ToList();
                return code.ToLowerInvariant() switch
                {
                    "completed" => new GoogleJobStatus(GoogleJobState.Done),
                    "failed" => new GoogleJobStatus(GoogleJobState.Failed, string.Join(", ", failed)),
                    _ => new GoogleJobStatus(GoogleJobState.Running),
                };
            }

            var (matter, export) = ExportId(job.Id);
            var e = await GetAsync($"{Vault}/matters/{Key(matter)}/exports/{Key(export)}", cancel);
            var stats = e.TryGetProperty("stats", out var s) ? s : default;
            var counts = S(stats, "totalArtifactCount") is { Length: > 0 } total ? $"{(S(stats, "exportedArtifactCount") is { Length: > 0 } n ? n : "0")} / {total}" : string.Empty;
            var files = e.TryGetProperty("cloudStorageSink", out var sink)
                ? Items(sink, "files").Select(f => new GoogleExportFile(S(f, "bucketName"), S(f, "objectName"), long.TryParse(S(f, "size"), out var size) ? size : 0, S(f, "md5Hash"))).ToList()
                : new List<GoogleExportFile>();
            return S(e, "status") switch
            {
                "COMPLETED" => new GoogleJobStatus(GoogleJobState.Done, counts, files),
                "FAILED" => new GoogleJobStatus(GoogleJobState.Failed, counts),
                _ => new GoogleJobStatus(GoogleJobState.Running, counts),
            };
        }
        catch (GoogleError ex) when (ex.Status == HttpStatusCode.NotFound)
        {
            return new GoogleJobStatus(GoogleJobState.Gone);
        }
    }

    public async Task DownloadExportAsync(GoogleExportFile file, Stream to, CancellationToken cancel)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"{Storage}/b/{Key(file.Bucket)}/o/{Key(file.Name)}?alt=media");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await _token(cancel));
        using var answer = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancel);
        if (!answer.IsSuccessStatusCode)
        {
            throw new GoogleError(answer.StatusCode, Message(answer.StatusCode, await answer.Content.ReadAsStringAsync(cancel)));
        }

        await using var content = await answer.Content.ReadAsStreamAsync(cancel);
        await content.CopyToAsync(to, cancel);
    }
}
