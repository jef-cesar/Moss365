using System.Text.RegularExpressions;
using Xunit;

namespace Moss365.Tests;

/// <summary>
/// The style sheet of the screens. Two rules with the same name far apart once meant two different things (the cards to
/// choose from and the list a search field finds), and each screen got a bit of both.
/// </summary>
public sealed class StyleSheetTests
{
    private static string StyleSheet()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (folder is not null && !Directory.Exists(Path.Combine(folder.FullName, "src", "Moss365.UI")))
        {
            folder = folder.Parent;
        }

        Assert.NotNull(folder);
        var text = File.ReadAllText(Path.Combine(folder.FullName, "src", "Moss365.UI", "wwwroot", "beheer.css"));
        return Regex.Replace(text, @"/\*.*?\*/", string.Empty, RegexOptions.Singleline);
    }

    /// <summary>The rules outside @media and @keyframes: the selector and what it sets.</summary>
    private static IEnumerable<(string Selector, string Body)> Rules(string css)
    {
        var at = 0;
        while (css.IndexOf('{', at) is var open and >= 0)
        {
            var (depth, close) = (1, open + 1);
            for (; depth > 0; close++)
            {
                depth += css[close] switch { '{' => 1, '}' => -1, _ => 0 };
            }

            var selector = Regex.Replace(css[at..open], @"\s+", " ").Trim();
            if (!selector.StartsWith('@'))
            {
                yield return (selector, css[(open + 1)..(close - 1)]);
            }

            at = close;
        }
    }

    [Fact]
    public void NoSelectorHasTwoRules()
    {
        var rules = Rules(StyleSheet()).ToList();
        Assert.True(rules.Count > 300, $"{rules.Count} rules read");
        var twice = rules.GroupBy(r => r.Selector).Where(g => g.Count() > 1).Select(g => g.Key).ToList();
        Assert.True(twice.Count == 0, "Two rules for the same selector; put them together or give one a name of its own: " + string.Join(", ", twice));
    }

    [Fact]
    public void AGridInANarrowPlaceStaysInsideIt()
    {
        // The choice of systems also stands in a cell of the table on Tenants: the cards never ask for more than there is,
        // and the group around them is no grid of its own (that gave them one narrow column)
        var rules = Rules(StyleSheet()).ToDictionary(r => r.Selector, r => r.Body);
        Assert.Contains("minmax(min(15rem, 100%), 1fr)", rules[".kb-keuzes"], StringComparison.Ordinal);
        Assert.DoesNotContain("grid", rules[".kb-systemen"], StringComparison.Ordinal);
        Assert.DoesNotContain("grid", rules[".kb-treffers"], StringComparison.Ordinal);
    }
}
