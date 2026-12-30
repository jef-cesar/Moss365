using System.Globalization;
using System.Net;
using System.Text.Json;
using Moss365.Core.Localization;
using Moss365.Core.Migration;
using Moss365.Core.Setup;

namespace Moss365.Connections.Google;

/// <summary>
/// How much Gmail and Drive every user has (G5, part "Google usage"): one day of the usage reports of the Reports API,
/// only two numbers per user. Google makes the report of a day some days later.
/// </summary>
public sealed partial class GoogleConnection
{
    /// <summary>The first and the last day back that are asked: the newest report that is there counts.</summary>
    private const int UsageFrom = 2;
    private const int UsageUntil = 8;

    /// <summary>The days of Google are those of Pacific time; a day too early does no harm.</summary>
    private static DateOnly UsageDay(int back) => DateOnly.FromDateTime(DateTime.UtcNow.AddHours(-8)).AddDays(-back);

    private static string UsageUrl(DateOnly day)
        => $"{Reports}/usage/users/all/dates/{day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}?parameters=accounts:gmail_used_quota_in_mb,accounts:drive_used_quota_in_mb";

    public async Task<MigrationSizes?> ReadUserSizesAsync(CancellationToken cancel)
    {
        if (!PartOn(GoogleParts.Usage))
        {
            return null;
        }

        for (var back = UsageFrom; back <= UsageUntil; back++)
        {
            var day = UsageDay(back);
            List<JsonElement> reports;
            try
            {
                reports = await AllAsync(UsageUrl(day) + "&maxResults=1000", "usageReports", cancel);
            }
            catch (GoogleError ex) when (ex.Status == HttpStatusCode.BadRequest && back < UsageUntil)
            {
                continue; // the report of this day is not there yet
            }

            var sizes = new List<MigrationSize>();
            foreach (var r in reports)
            {
                var address = S(r.TryGetProperty("entity", out var e) ? e : default, "userEmail");
                if (address.Length > 0)
                {
                    sizes.Add(new MigrationSize(address, Megabytes(r, "accounts:gmail_used_quota_in_mb"), Megabytes(r, "accounts:drive_used_quota_in_mb")));
                }
            }

            if (sizes.Count > 0)
            {
                return new MigrationSizes(sizes, day);
            }
        }

        return new MigrationSizes(Array.Empty<MigrationSize>(), null, Texts.T["migration.sizes.no-report"]);
    }

    private static long? Megabytes(JsonElement report, string name)
    {
        foreach (var p in Items(report, "parameters").Where(p => S(p, "name") == name))
        {
            // A number of 64 bits comes as text in the JSON of Google
            if (p.TryGetProperty("intValue", out var v) && (v.ValueKind == JsonValueKind.Number ? v.TryGetInt64(out var n) : long.TryParse(v.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out n)))
            {
                return n;
            }
        }

        return null;
    }
}
