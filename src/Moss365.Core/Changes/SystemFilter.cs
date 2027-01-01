using Moss365.Core.Localization;
using Moss365.Core.Storage;

namespace Moss365.Core.Changes;

/// <summary>
/// The filter on where something exists (U46), the same in every list: in one system, in more than one, or not in one.
/// The lists only show the tags of the systems somebody is in, so "not in Google" is found here.
/// </summary>
public static class SystemFilter
{
    public const string Several = "meer";

    private static string Key(TenantSystems system) => system switch
    {
        TenantSystems.ActiveDirectory => "ad",
        TenantSystems.Microsoft365 => "365",
        _ => "google",
    };

    public static string In(TenantSystems system) => "in-" + Key(system);

    public static string NotIn(TenantSystems system) => "niet-" + Key(system);

    /// <summary>The choices for a tenant with these systems; the first one ("") is everything.</summary>
    public static IReadOnlyList<(string Value, string Text)> Options(TenantSystems tenant)
    {
        var own = TenantSystemsInfo.Each.Where(s => tenant.HasFlag(s)).ToList();
        return new[] { (string.Empty, Texts.T["systems.filter.all"]) }
            .Concat(own.Select(s => (In(s), Texts.T.Format("systems.filter.in", Platforms.Name(s)))))
            .Append((Several, Texts.T["systems.filter.several"]))
            .Concat(own.Select(s => (NotIn(s), Texts.T.Format("systems.filter.not-in", Platforms.Name(s)))))
            .ToList();
    }

    /// <summary>Does something in these systems fit the filter? An unknown filter lets everything through.</summary>
    public static bool Fits(string? filter, TenantSystems systems)
    {
        if (filter == Several)
        {
            return TenantSystemsInfo.Each.Count(s => systems.HasFlag(s)) > 1;
        }

        foreach (var s in TenantSystemsInfo.Each)
        {
            if (filter == In(s))
            {
                return systems.HasFlag(s);
            }

            if (filter == NotIn(s))
            {
                return !systems.HasFlag(s);
            }
        }

        return true;
    }
}
