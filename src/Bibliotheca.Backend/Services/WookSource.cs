using System.Text.RegularExpressions;

namespace Bibliotheca.Backend.Services;

internal static partial class WookSource
{
    internal static bool Matches(string? value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var address) && address.Scheme == Uri.UriSchemeHttps &&
        address.IsDefaultPort && address.UserInfo.Length == 0 && address.Host is "www.wook.pt" or "wook.pt";

    [GeneratedRegex(@"(?:^|[;]|\r?\n)\s*(?:Ilustra(?:ç(?:ão|ões)|dora?s?|dores)|Illustrat(?:ion|ors?))\s*:",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    internal static partial Regex IllustrationCredit();
}
