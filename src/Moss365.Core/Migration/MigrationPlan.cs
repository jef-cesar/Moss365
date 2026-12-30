using Moss365.Core.Inventory;

namespace Moss365.Core.Migration;

/// <summary>Where a tenant moves to (G5). Moss365 follows the move; the tools of Microsoft and Google copy the data.</summary>
public enum MigrationDirection
{
    ToMicrosoft365,
    ToGoogle,
}

/// <summary>The steps of one person, in order.</summary>
public enum MigrationStep
{
    /// <summary>An active account on the platform the person moves to (seen).</summary>
    Account,

    /// <summary>A licence there (seen where Moss365 reads them, else by hand).</summary>
    Licence,

    /// <summary>Mail, calendar and contacts copied by the tool (by hand, the sizes help).</summary>
    Mail,

    /// <summary>The mail lives on the new platform (seen: the mail location of the person).</summary>
    MailLocation,

    /// <summary>Files copied by the tool (by hand; nothing to do when the source is empty).</summary>
    Files,

    /// <summary>The person works on the new platform and has said so (by hand).</summary>
    Checked,
}

/// <summary>Who ticked a step, and when.</summary>
public sealed record MigrationTick(string By, DateTimeOffset At);

/// <summary>A group of persons that moves on the same day.</summary>
public sealed record MigrationWave(string Id, string Name, DateOnly? Date);

/// <summary>What is kept of one person: the wave, the steps ticked by hand, or that the person does not move.</summary>
public sealed record MigrationPerson
{
    public string Wave { get; init; } = string.Empty;
    public IReadOnlyDictionary<MigrationStep, MigrationTick> Ticks { get; init; } = new Dictionary<MigrationStep, MigrationTick>();

    /// <summary>Stays where it is (a service account, a leaver): not counted.</summary>
    public bool Stays { get; init; }
}

/// <summary>The migration of a tenant (document <c>migratie</c>): only the choices and what was ticked by hand; the rest is
/// seen in what Moss365 reads.</summary>
public sealed record MigrationPlan
{
    public const string Document = "migratie";

    public MigrationDirection Direction { get; init; }
    public DateTimeOffset StartedAt { get; init; }
    public DateTimeOffset? EndedAt { get; init; }
    public IReadOnlyList<MigrationWave> Waves { get; init; } = Array.Empty<MigrationWave>();

    /// <summary>Per person (the key of the person).</summary>
    public IReadOnlyDictionary<string, MigrationPerson> Persons { get; init; } = new Dictionary<string, MigrationPerson>(StringComparer.OrdinalIgnoreCase);

    /// <summary>The steps of the tenant ticked by hand (the keys of <see cref="MigrationSteps.Tenant"/>).</summary>
    public IReadOnlyDictionary<string, MigrationTick> Tenant { get; init; } = new Dictionary<string, MigrationTick>(StringComparer.Ordinal);

    /// <summary>
    /// What is kept of a person, also from before the account on the new platform was there: with that account the person
    /// gets another key, and the wave and the ticks must not be lost at the first step.
    /// </summary>
    public MigrationPerson Of(Person person)
    {
        var kept = person.Keys.Select(k => Persons.GetValueOrDefault(k)).Where(p => p is not null).Select(p => p!).ToList();
        return kept.Count <= 1 ? kept.FirstOrDefault() ?? new MigrationPerson() : new MigrationPerson
        {
            Wave = kept.Select(p => p.Wave).FirstOrDefault(w => w.Length > 0) ?? string.Empty,
            Ticks = kept.SelectMany(p => p.Ticks).DistinctBy(t => t.Key).ToDictionary(t => t.Key, t => t.Value),
            Stays = kept[0].Stays,
        };
    }

    /// <summary>The same plan with what is kept of one person changed; a person without anything is not kept.</summary>
    public MigrationPlan With(Person person, Func<MigrationPerson, MigrationPerson> change)
    {
        var persons = new Dictionary<string, MigrationPerson>(Persons, StringComparer.OrdinalIgnoreCase);
        var next = change(Of(person));
        foreach (var key in person.Keys)
        {
            persons.Remove(key);
        }

        if (next.Wave.Length > 0 || next.Ticks.Count > 0 || next.Stays)
        {
            persons[person.Key] = next;
        }

        return this with { Persons = persons };
    }

    /// <summary>The same plan without a wave; its persons stay in the migration.</summary>
    public MigrationPlan WithoutWave(string id) => this with
    {
        Waves = Waves.Where(w => w.Id != id).ToList(),
        Persons = Persons.Select(p => p.Value.Wave == id ? KeyValuePair.Create(p.Key, p.Value with { Wave = string.Empty }) : p)
            .Where(p => p.Value.Wave.Length > 0 || p.Value.Ticks.Count > 0 || p.Value.Stays).ToDictionary(p => p.Key, p => p.Value, StringComparer.OrdinalIgnoreCase),
    };
}

/// <summary>How big the mailbox and the files of an address are on one platform, in megabytes; null when the report does
/// not tell.</summary>
public sealed record MigrationSize(string Address, long? MailMb, long? FilesMb);

/// <summary>The sizes one platform gave, of which day, and what to know about them.</summary>
public sealed record MigrationSizes(IReadOnlyList<MigrationSize> Sizes, DateOnly? Date, string? Note = null);

/// <summary>The last sizes of both platforms (document <c>migratie-groottes</c>).</summary>
public sealed record MigrationSizeReading(DateTimeOffset At, MigrationSizes? Microsoft, MigrationSizes? Google)
{
    public const string Document = "migratie-groottes";
}
