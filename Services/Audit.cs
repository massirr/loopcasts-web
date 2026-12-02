using System.Security.Claims;
using System.Text.RegularExpressions;
using LoopCastsWeb.Data;
using LoopCastsWeb.Models;

namespace LoopCastsWeb.Services;

/// <summary>
/// #91: the audit log. Add() puts the entry in the SAME save as the action itself (one SaveChanges: both or
/// neither). WriteAsync() saves at once, for actions Identity's UserManager already saved on its own: best effort,
/// if that second save fails the People change stands without an entry. Refused People actions are not logged.
/// Entries are append-only (AppDbContext refuses changes and deletes through EF; raw SQL could still, see there).
/// So a customer's e-mail never goes in (#94: an erased customer must not stay in the log): Result holds free text
/// from outside (MCP arguments, a proposal's reason, a reject note), and every e-mail address in it is masked.
/// Actor and Target are staff logins or ids, written by our own code.
/// </summary>
public static partial class Audit
{
    public static void Add(AppDbContext db, string actor, string action, string target, string result = "ok") =>
        db.AuditEntries.Add(new AuditEntry { At = DateTime.UtcNow, Actor = actor, Action = action, Target = target,
            Result = Email().Replace(result, "(e-mail)") });

    public static async Task WriteAsync(AppDbContext db, string actor, string action, string target, string result = "ok")
    {
        Add(db, actor, action, target, result);
        await db.SaveChangesAsync();
    }

    /// The staff login as it appears in the log (the e-mail).
    public static string Who(ClaimsPrincipal user) => user.Identity?.Name ?? "unknown";

    [GeneratedRegex(@"[^\s""'<>(),;:@]+@[^\s""'<>(),;:@]+\.[^\s""'<>(),;:@]+")]
    private static partial Regex Email();
}
