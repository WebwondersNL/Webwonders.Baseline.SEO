using System.Text.RegularExpressions;

namespace Webwonders.Baseline.SEO.Configuration;

/// <summary>
/// IndexNow settings, bound from <c>Webwonders:SEO:IndexNow</c>. Off by default.
/// URLs are only sent when the environment is Production.
/// </summary>
public partial class IndexNowSettings
{
    public const string ConfigurationName = "Webwonders:SEO:IndexNow";

    public bool Enabled { get; set; }

    /// <summary>8 to 128 characters, a-z, A-Z, 0-9 and dash. Served as /{Key}.txt on every host.</summary>
    public string? Key { get; set; }

    public string Endpoint { get; set; } = "https://api.indexnow.org/indexnow";

    /// <summary>Hosts never sent, matched on the end of the host name (e.g. "staging.example.com").</summary>
    public string[] ExcludedHosts { get; set; } = [];

    /// <summary>Document type aliases left out, together with everything below them.</summary>
    public string[] ExcludedDocumentTypes { get; set; } = [];

    /// <summary>Boolean properties that hide a page and everything below it when true.</summary>
    public string[] HidePropertyAliases { get; set; } = ["hideFromSearchEngines"];

    /// <summary>A published URL sent within this many minutes is not sent again. Removed URLs always go out. 0 turns this off.</summary>
    public int ResubmitWindowMinutes { get; set; } = 10;

    public bool IsKeyValid() => Key is not null && KeyPattern().IsMatch(Key);

    public bool IsActive() => Enabled && IsKeyValid();

    [GeneratedRegex("^[a-zA-Z0-9-]{8,128}$")]
    private static partial Regex KeyPattern();
}
