using LoopCastsWeb.Api;
using LoopCastsWeb.Data;
using LoopCastsWeb.Models;
using LoopCastsWeb.Services;
using LoopCastsWeb.Services.Agents;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace LoopCastsWeb.Tests;

/// #93: each outside AI client has its own key and tools; refusals and calls are audit-logged. #159: the agent keys. Runs the real MCP server (same setup as Program.cs) with a real MCP client.
public class McpScopesTests : IAsyncLifetime
{
    // a file, one connection per DbContext as in production: an MCP change raises an app event, and the agent run it
    // starts in the background (Task.Run) must not share the test's connection (#160: that made a test flaky)
    private readonly string _db = Path.Combine(Path.GetTempPath(), $"loopcasts-mcp-{Guid.NewGuid():N}.db");
    private WebApplication _server = null!;

    public async Task InitializeAsync()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Mcp:Clients:agent_finance:Key"] = "finance-key-not-real",
            ["Mcp:Clients:content:Key"] = "content-key-not-real",
            ["Mcp:Clients:agent_support:Key"] = "support-key-not-real",   // no "-" in an Azure setting name
        });
        builder.Services.AddDbContext<AppDbContext>(o => o.UseSqlite($"Data Source={_db}"));
        builder.Services.AddScoped<Approvals>();
        builder.Services.AddScoped<Dashboard>();
        builder.Services.AddSingleton<AgentRunner>();
        builder.Services.AddLoopCastsMcp();
        _server = builder.Build();
        _server.MapLoopCastsMcp();
        using (var scope = _server.Services.CreateScope()) scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.EnsureCreated();
        await _server.StartAsync();
    }

    public async Task DisposeAsync()
    {
        await _server.StopAsync();
        await _server.DisposeAsync();
        SqliteConnection.ClearAllPools();
        foreach (var f in new[] { _db, _db + "-shm", _db + "-wal" }) File.Delete(f);
    }

    private Task<McpClient> Client(string key) => McpClient.CreateAsync(new HttpClientTransport(new HttpClientTransportOptions
    {
        Endpoint = new Uri(_server.Urls.First() + "/mcp"),
        AdditionalHeaders = new Dictionary<string, string> { [McpTools.KeyHeader] = key },
    }));

    private T Use<T>(Func<AppDbContext, T> read)
    {
        using var scope = _server.Services.CreateScope();
        return read(scope.ServiceProvider.GetRequiredService<AppDbContext>());
    }

    private static string Text(CallToolResult result) => string.Concat(result.Content.OfType<TextContentBlock>().Select(c => c.Text));

    [Fact]   // criteria 1 + 2: a client sees only its own tools; a wrong key gets nothing
    public async Task EachKey_SeesOnlyItsTools()
    {
        await using var finance = await Client("finance-key-not-real");
        Assert.Equal(McpScopes.Tools["agent-finance"].Order(), (await finance.ListToolsAsync()).Select(t => t.Name).Order());

        await using var content = await Client("content-key-not-real");
        Assert.Equal(McpScopes.Tools["content"].Order(), (await content.ListToolsAsync()).Select(t => t.Name).Order());
        // #136: add_course/add_video take the agent runner from DI: a client never sees it as an argument
        Assert.All(await content.ListToolsAsync(), t => Assert.DoesNotContain("agents", t.JsonSchema.GetRawText()));

        await Assert.ThrowsAnyAsync<Exception>(() => Client("wrong-key"));   // 401
    }

    [Fact]   // #95: a leaver knew the key: once revoked (only its fingerprint is stored) it gets 401, other clients go on
    public async Task RevokedKey_Refused_OthersKeepWorking()
    {
        Use(db =>
        {
            db.RevokedMcpKeys.Add(new RevokedMcpKey { Scope = "agent-finance", Fingerprint = McpScopes.Fingerprint("finance-key-not-real"), At = DateTime.UtcNow });
            return db.SaveChanges();
        });

        await Assert.ThrowsAnyAsync<Exception>(() => Client("finance-key-not-real"));   // 401
        await using var content = await Client("content-key-not-real");
        Assert.NotEmpty(await content.ListToolsAsync());
    }

    [Fact]   // criteria 2 + 5: another scope's tool is refused and audit-logged; nothing is added
    public async Task ToolOutsideTheScope_Forbidden_AndAudited()
    {
        await using var finance = await Client("finance-key-not-real");
        var result = await finance.CallToolAsync("add_course", new Dictionary<string, object?> { ["title"] = "Sneaky", ["level"] = "Beginner" });

        Assert.True(result.IsError);
        Assert.StartsWith("Forbidden", Text(result));
        Assert.Equal(0, Use(db => db.Courses.Count()));
        var entry = Use(db => db.AuditEntries.Single());
        Assert.Equal(("mcp: agent-finance", "mcp.refused", "add_course"), (entry.Actor, entry.Action, entry.Target));
        Assert.Contains("Sneaky", entry.Result);   // the arguments, never the key
        Assert.DoesNotContain("key-not-real", entry.Result);
    }

    [Fact]   // criterion 2: only the exact allowed name passes (an AI may guess names); the answer is never logged
    public async Task OtherNames_Refused_AnswersNotLogged()
    {
        await using var content = await Client("content-key-not-real");
        Assert.True((await content.CallToolAsync("ADD_COURSE", new Dictionary<string, object?> { ["title"] = "X", ["level"] = "Beginner" })).IsError);
        Assert.True((await content.CallToolAsync("delete_everything", new Dictionary<string, object?>())).IsError);
        Assert.Equal(0, Use(db => db.Courses.Count()));

        Use(db => { db.Cases.Add(new Case { Title = "T-1: ann@example.com can't log in", About = "ticket 1", Department = StaffService.Support,
            Stage = CaseStage.WithDepartment }); return db.SaveChanges(); });
        await using var support = await Client("support-key-not-real");
        Assert.Contains("ann@example.com", Text(await support.CallToolAsync("my_work", new Dictionary<string, object?>())));

        var audit = Use(db => db.AuditEntries.OrderBy(a => a.Id).Select(a => new { a.Action, a.Result }).ToList());
        Assert.Equal(["mcp.refused", "mcp.refused", "mcp.call"], audit.Select(a => a.Action));
        Assert.DoesNotContain(audit, a => a.Result.Contains("ann@example.com"));
    }

    [Fact]   // #159: Marieke's own assistant (the content key) publishes itself, with the site's go-live check; no case needed
    public async Task PublishTool_ContentKey_ChecksAndPublishes()
    {
        var course = Use(db => { var c = new Course { Title = "MCP basics", Status = "draft", Videos = [new() { Title = "Intro", Position = 1, DurationSeconds = 300 }] }; db.Courses.Add(c); db.SaveChanges(); return c; });

        await using var content = await Client("content-key-not-real");
        var result = Text(await content.CallToolAsync("publish_course", new Dictionary<string, object?> { ["courseId"] = course.Id }));

        Assert.Equal(CourseCatalogue.CheckGoLive(course, "live") is null ? "live" : "draft", Use(db => db.Courses.Single().Status));
        Assert.Contains(Use(db => db.AuditEntries.ToList()), a => a is { Action: "mcp.call", Target: "publish_course", Actor: "mcp: content" });
        Assert.Empty(Use(db => db.Proposals.ToList()));   // ADR 0008: no proposal for an ordinary action
        Assert.False(string.IsNullOrWhiteSpace(result));
    }

    [Fact]   // criterion 4: the read tools give the same numbers and lists as the site
    public async Task ReadTools_SameAsTheSite()
    {
        var today = Dashboard.Today(DateTime.UtcNow);
        Use(db =>
        {
            db.Invoices.Add(new Invoice { OrderId = 1, Number = "2026-0001", IssuedOn = today, BillingName = "A", BillingCountry = "BE", AmountExclVat = 100m, Total = 121m });
            db.Accounts.AddRange(new Account { Email = "ann@example.com", StartsOn = today, EndsOn = today.AddDays(10) },
                new Account { Email = "bob@example.com", StartsOn = today.AddYears(-1), EndsOn = today.AddDays(-1), IsActive = false });
            db.Courses.AddRange(new Course { Title = "Empty draft", Status = "draft" }, new Course { Title = "Old one", Status = "retired" });
            return db.SaveChanges();
        });

        await using var finance = await Client("finance-key-not-real");
        Assert.Contains(Dashboard.Euro(100m), Text(await finance.CallToolAsync("income_summary", new Dictionary<string, object?>())));


        await using var content = await Client("content-key-not-real");
        var bare = Text(await content.CallToolAsync("courses_without_lessons", new Dictionary<string, object?>()));
        Assert.Contains("Empty draft", bare);
        Assert.DoesNotContain("Old one", bare);   // retired courses don't need lessons
    }
}
