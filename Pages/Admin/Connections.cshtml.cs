using LoopCastsWeb.Api;
using LoopCastsWeb.Data;
using LoopCastsWeb.Models;
using LoopCastsWeb.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace LoopCastsWeb.Pages.Admin;

// /Admin/Connections (#198, ADR 0011): Marieke makes and revokes the MCP keys of Claude Desktop, Claude Code and n8n.
// Admin only (not in StaffService.PageDepartments). The key is shown once; the database keeps only its SHA-256.
public class ConnectionsModel(AppDbContext db, IConfiguration config) : PageModel
{
    [BindProperty] public string? KeyName { get; set; }
    [BindProperty] public string? Scope { get; set; }
    public string? NewKey { get; private set; }
    public string? NewKeyName { get; private set; }
    public string? NewKeyScope { get; private set; }
    public List<McpKey> Keys { get; private set; } = [];
    public List<(string Scope, bool Refused)> SettingKeys { get; private set; } = [];
    [TempData] public string? Message { get; set; }
    public string? Error { get; set; }
    public string McpUrl => $"{Request.Scheme}://{Request.Host}/mcp";

    public Task OnGetAsync() => LoadAsync();

    public async Task<IActionResult> OnPostMakeAsync()
    {
        (NewKey, Error) = await McpScopes.MakeKeyAsync(db, KeyName, Scope, Audit.Who(User));
        if (NewKey is not null)
        {
            (NewKeyName, NewKeyScope, KeyName, Scope) = (KeyName!.Trim(), Scope, null, null);
            // no redirect: the key lives only in this one response (not in TempData, not in the database), never cached
            Response.Headers.CacheControl = "no-store";
        }
        await LoadAsync();
        return Page();
    }

    public async Task<IActionResult> OnPostRevokeAsync(int id)
    {
        Message = await McpScopes.RevokeKeyAsync(db, id, Audit.Who(User));
        return RedirectToPage();
    }

    private async Task LoadAsync()
    {
        Keys = await db.McpKeys.AsNoTracking().OrderBy(k => k.RevokedAt != null).ThenByDescending(k => k.Id).ToListAsync();
        // the keys in the Azure settings (the agents on the VM use them): shown, never changed here
        var refused = await db.RevokedMcpKeys.AsNoTracking().Select(k => k.Fingerprint).ToListAsync();
        SettingKeys = McpScopes.Tools.Keys.Where(s => McpScopes.ConfiguredKeys(s, config).Any())
            .Select(s => (s, McpScopes.ConfiguredKeys(s, config).All(k => refused.Contains(McpScopes.Fingerprint(k))))).ToList();
    }
}
