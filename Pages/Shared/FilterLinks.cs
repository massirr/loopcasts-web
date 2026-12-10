namespace LoopCastsWeb.Pages;

/// #92 (#165: also public): what _FilterLinks.cshtml draws: one GET parameter and its choices (Value null = "all", left out of the URL).
public record FilterLinks(string Label, string Param, params (string? Value, string Text)[] Options);
