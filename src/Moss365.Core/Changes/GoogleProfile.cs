using Moss365.Core.Google;

namespace Moss365.Core.Changes;

/// <summary>What comparing a person with a job profile needs to know of Google (U46): the groups when they were read, and
/// where the users and the groups come from.</summary>
public sealed record GoogleProfile(IReadOnlyList<GoogleMembership>? Groups, GoogleSource Source, Platform? GroupsFollow, IReadOnlyList<string> Domains);
