using System.Runtime.CompilerServices;

namespace Moss365.Tests;

internal static class TestSettings
{
    /// <summary>
    /// How long a test waits for something that runs in the background before it fails: the one limit for all of them. It
    /// only has to be longer than a healthy task can take on the slowest build server. A test writes to its database about
    /// 200 times and waits for the disk each time: on a normal PC that takes a few milliseconds, on a busy build server of
    /// GitHub (Windows) more than 10 seconds. A test that passes never waits longer than needed.
    /// </summary>
    internal static readonly TimeSpan Patience = TimeSpan.FromSeconds(60);

    /// <summary>By default bUnit waits only 1 second for a screen that redraws after a background task.</summary>
    [ModuleInitializer]
    internal static void Configure() => Bunit.TestContextBase.DefaultWaitTimeout = Patience;
}
