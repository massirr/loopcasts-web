namespace LoopCastsWeb.Pages;

/// #218: which footer a page gets (loopcasts-ui §4 Footer). Full = brand, links, newsletter, bar: pages where a visitor
/// browses and may want to go on. Compact = only the bar (©, company details, privacy, support): pages with one job where
/// extra links are exits or noise: checkout (Order, Pay), the lesson player, the invoice, login/account pages and admin.
public static class Footer
{
    private static readonly string[] CompactPages = ["/Order", "/Pay", "/Lesson", "/Invoice"];

    public static bool IsCompact(string? page, string? area) =>
        area == "Identity" || page is null || page.StartsWith("/Admin/", StringComparison.Ordinal) || CompactPages.Contains(page);
}
