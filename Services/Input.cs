using System.Diagnostics.CodeAnalysis;
using System.Text.RegularExpressions;

namespace LoopCastsWeb.Services;

public static class Input
{
    /// [EmailAddress] only wants one @ that isn't first or last, so "B@ddsfsd" passes. A real address has a dot in the domain.
    /// #87: no , ; < > ( ) [ ] " either: "a@x.com,b@y.com" or "Name <b@y.com>" could reach a second inbox.
    public static bool IsEmail([NotNullWhen(true)] string? s) =>
        s is { Length: <= 254 } && Regex.IsMatch(s.Trim(), @"^[^@\s,;<>()\[\]""]+@[^@\s,;<>()\[\]""]+\.[^@\s.,;<>()\[\]""]{2,}$");

    /// #92: the search box of an admin list. Empty = no search; trimmed and at most 100 characters (it goes into a LIKE).
    public static string? Search(string? s) =>
        string.IsNullOrWhiteSpace(s) ? null : s.Trim() is var t && t.Length > 100 ? t[..100] : t;
}
