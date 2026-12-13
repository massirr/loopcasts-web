using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using LoopCastsWeb.Api;
using LoopCastsWeb.Data;
using LoopCastsWeb.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace LoopCastsWeb.Tests;

/// #198 (ADR 0011): MCP keys made and revoked on Admin › Connections. The real app (AppHost): the page, then /mcp.
public class ConnectionsTests
{
    private const string SettingKey = "content-setting-key-not-real";

    [Fact]   // criteria 1, 2, 3, 5: made on the page, shown once, only the SHA-256 stored, both headers, revoked = 401 at once
    public async Task Page_MakesAKey_ShownOnce_BothHeaders_RevokedAtOnce()
    {
        using var app = new AppHost();
        app.Settings["Mcp:Clients:content:Key"] = SettingKey;
        var admin = app.Browser();
        await AppHost.LogInAsync(admin, "marieke@example.com", await app.UserAsync("marieke@example.com", StaffService.Admin));

        var page = await admin.GetStringAsync("/Admin/Connections");
        Assert.Contains("Azure setting", page);   // the settings key: shown read-only
        var made = await admin.PostAsync("/Admin/Connections?handler=Make", Form(page, ["KeyName", "Marieke's Claude Desktop"], ["Scope", "content"]));
        Assert.Equal(HttpStatusCode.OK, made.StatusCode);   // no redirect: the key is in this response only
        Assert.True(made.Headers.CacheControl?.NoStore);
        var html = await made.Content.ReadAsStringAsync();
        var key = Regex.Match(html, "id=\"new-key\" readonly value=\"(lcmcp_[0-9a-f]{64})\"").Groups[1].Value;
        Assert.NotEmpty(key);
        Assert.Contains($"--header \"Authorization: Bearer {key}\"", html);   // the Claude Code command
        Assert.Contains($"value=\"Bearer {key}\"", html);                    // n8n Header Auth
        Assert.Contains("http://localhost/mcp", html);                       // the URL of this site
        page = await admin.GetStringAsync("/Admin/Connections");
        Assert.DoesNotContain(key, page);   // shown once
        Assert.Contains("Marieke&#x27;s Claude Desktop", page);

        using (var scope = app.Services.CreateScope())   // the database holds no key value, the audit log neither
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var row = db.McpKeys.AsNoTracking().Single();
            Assert.Equal(McpScopes.Fingerprint(key), row.Fingerprint);
            Assert.DoesNotContain(key, $"{row.Name} {row.Scope} {row.Fingerprint} {row.MadeBy}");
            Assert.DoesNotContain(db.AuditEntries.AsNoTracking().ToList(), a => $"{a.Actor} {a.Target} {a.Result}".Contains(key));
            Assert.Contains(db.AuditEntries.AsNoTracking(), a => a.Action == "mcp.key-made" && a.Result == "Marieke's Claude Desktop");
        }

        var mcp = app.CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await Call(mcp, McpTools.KeyHeader, key, "tools/list")).StatusCode);
        var bearer = await Call(mcp, "Authorization", $"Bearer {key}", "tools/list");
        Assert.Equal(HttpStatusCode.OK, bearer.StatusCode);
        Assert.Contains("add_course", await bearer.Content.ReadAsStringAsync());
        Assert.DoesNotContain("mark_order_paid", await (await Call(mcp, "Authorization", $"Bearer {key}", "tools/list")).Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.OK, (await Call(mcp, "Authorization", $"Bearer {SettingKey}", "tools/list")).StatusCode);   // settings keys too
        Assert.Equal(HttpStatusCode.Unauthorized, (await Call(mcp, "Authorization", "Bearer lcmcp_wrong", "tools/list")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Call(mcp, "Authorization", key, "tools/list")).StatusCode);   // no "Bearer "

        // the audit log names the key; the list shows when it was used
        Assert.Equal(HttpStatusCode.OK, (await Call(mcp, "Authorization", $"Bearer {key}", "tools/call", "{\"name\":\"list_courses\",\"arguments\":{}}")).StatusCode);
        using (var scope = app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var call = db.AuditEntries.AsNoTracking().Single(a => a.Action == "mcp.call");
            Assert.Equal(("mcp: content", "list_courses"), (call.Actor, call.Target));
            Assert.EndsWith("(key \"Marieke's Claude Desktop\")", call.Result);
            Assert.NotNull(db.McpKeys.AsNoTracking().Single().LastUsedAt);
        }

        page = await admin.GetStringAsync("/Admin/Connections");
        var revoke = WebUtility.HtmlDecode(Regex.Match(page, "action=\"([^\"]*handler=Revoke[^\"]*)\"").Groups[1].Value);
        Assert.Equal(HttpStatusCode.Redirect, (await admin.PostAsync(revoke, Form(page))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Call(mcp, "Authorization", $"Bearer {key}", "tools/list")).StatusCode);   // at once
        Assert.Equal(HttpStatusCode.Unauthorized, (await Call(mcp, McpTools.KeyHeader, key, "tools/list")).StatusCode);
        page = await admin.GetStringAsync("/Admin/Connections");
        Assert.Contains("Revoked: &quot;Marieke&#x27;s Claude Desktop&quot; gets no answer from now on.", page);
        Assert.Contains("Revoked " + DateTime.UtcNow.ToString("dd/MM/yyyy"), page);
    }

    [Fact]   // criterion 5: only an Admin opens the page or makes a key; a bad name or an unknown scope makes nothing
    public async Task OnlyAnAdmin_MakesKeys_AndOnlyForAnExistingScope()
    {
        using var app = new AppHost();
        var lotte = app.Browser();
        await AppHost.LogInAsync(lotte, "lotte@example.com", await app.UserAsync("lotte@example.com", StaffService.Support));
        var get = await lotte.GetAsync("/Admin/Connections");
        Assert.True(get.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.Redirect, get.StatusCode.ToString());
        if (get.StatusCode == HttpStatusCode.Redirect) Assert.Contains("AccessDenied", get.Headers.Location!.ToString());
        var office = await lotte.GetStringAsync("/Admin/Index");   // a page she may open, for the form token
        var post = await lotte.PostAsync("/Admin/Connections?handler=Make", Form(office, ["KeyName", "Mine"], ["Scope", "agent-finance"]));
        Assert.True(post.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.Redirect, post.StatusCode.ToString());
        Assert.DoesNotContain("/Admin/Connections", office);   // not in her navigation either

        var admin = app.Browser();
        await AppHost.LogInAsync(admin, "marieke@example.com", await app.UserAsync("marieke@example.com", StaffService.Admin));
        var page = await admin.GetStringAsync("/Admin/Connections");
        Assert.Contains("/Admin/Connections", await admin.GetStringAsync("/Admin/Index"));
        var bad = await (await admin.PostAsync("/Admin/Connections?handler=Make", Form(page, ["KeyName", "x"], ["Scope", "everything"]))).Content.ReadAsStringAsync();
        Assert.Contains("Pick one of the scopes in the list.", bad);
        var noName = await (await admin.PostAsync("/Admin/Connections?handler=Make", Form(page, ["KeyName", "  "], ["Scope", "content"]))).Content.ReadAsStringAsync();
        Assert.Contains("Give the key a name", noName);
        Assert.DoesNotContain("lcmcp_", bad + noName);

        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.Empty(db.McpKeys);
        await McpScopes.MakeKeyAsync(db, "n8n\r\n(key \"fake\")\t", "content", "marieke@example.com");   // review #198: one line in the audit log
        Assert.Equal("n8n(key \"fake\")", db.McpKeys.Single().Name);
    }

    [Fact]   // criterion 4: an agent's pause counts for a key made on the page too (the same scope, the same brake)
    public async Task PageKey_OfAPausedAgent_IsRefused()
    {
        using var app = new AppHost();
        string key;
        using (var scope = app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            key = (await McpScopes.MakeKeyAsync(db, "Support test", "agent-support", "marieke@example.com")).Key!;
            await Cases.SetPausedAsync(db, "agent-support", true, "marieke@example.com");
        }
        var mcp = app.CreateClient();
        var result = await (await Call(mcp, "Authorization", $"Bearer {key}", "tools/call", "{\"name\":\"my_work\",\"arguments\":{}}")).Content.ReadAsStringAsync();
        Assert.Contains("Paused: Marieke paused this agent.", result);
        var inbox = new HttpRequestMessage(HttpMethod.Get, "/api/agents/inbox");
        inbox.Headers.TryAddWithoutValidation("Authorization", $"Bearer {key}");
        Assert.Contains("\"paused\":true", await (await mcp.SendAsync(inbox)).Content.ReadAsStringAsync());   // the inbox takes Bearer too
    }

    private static Task<HttpResponseMessage> Call(HttpClient client, string header, string value, string method, string args = "{}")
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/mcp")
        {
            Content = new StringContent($"{{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"{method}\",\"params\":{args}}}", Encoding.UTF8, "application/json"),
        };
        request.Headers.TryAddWithoutValidation("Accept", "application/json, text/event-stream");
        request.Headers.TryAddWithoutValidation(header, value);
        return client.SendAsync(request);
    }

    private static FormUrlEncodedContent Form(string html, params string[][] fields) => new(
        fields.Select(f => new KeyValuePair<string, string>(f[0], f[1])).Append(new("__RequestVerificationToken",
            Regex.Match(html, "name=\"__RequestVerificationToken\" type=\"hidden\" value=\"([^\"]+)\"").Groups[1].Value)));
}
