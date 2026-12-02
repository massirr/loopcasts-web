using System.Security.Claims;
using LoopCastsWeb.Data;
using LoopCastsWeb.Models;

namespace LoopCastsWeb.Services;

/// <summary>
/// #91: the audit log. Add() puts the entry in the SAME save as the action itself (one SaveChanges: both or
/// neither). WriteAsync() saves at once, for actions Identity's UserManager already saved on its own: best effort,
/// if that second save fails the People change stands without an entry. Refused People actions are not logged.
/// Entries are append-only (AppDbContext refuses changes and deletes through EF; raw SQL could still, see there).
/// </summary>
public static class Audit
{
    public static void Add(AppDbContext db, string actor, string action, string target, string result = "ok") =>
        db.AuditEntries.Add(new AuditEntry { At = DateTime.UtcNow, Actor = actor, Action = action, Target = target, Result = result });

    public static async Task WriteAsync(AppDbContext db, string actor, string action, string target, string result = "ok")
    {
        Add(db, actor, action, target, result);
        await db.SaveChangesAsync();
    }

    /// The staff login as it appears in the log (the e-mail).
    public static string Who(ClaimsPrincipal user) => user.Identity?.Name ?? "unknown";
}
