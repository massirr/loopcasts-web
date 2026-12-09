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

/// #93: each outside AI client has its own key and tools; refusals and calls are audit-logged; proposals carry the
/// client's scope from the key. Runs the real MCP server (same setup as Program.cs) with a real MCP client.
public class McpScopesTests : IAsyncLifetime
{
    private readonly SqliteConnection _connection = new("DataSource=:memory:");
    private WebApplication _server = null!;

    public async Task InitializeAsync()
    {
        _connection.Open();
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Mcp:Clients:finance:Key"] = "finance-key-not-real",
            ["Mcp:Clients:content:Key"] = "content-key-not-real",
            ["Mcp:Clients:customer_service:Key"] = "support-key-not-real",   // no "-" in an Azure setting name
        });
        builder.Services.AddDbContext<AppDbContext>(o => o.UseSqlite(_connection));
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
        _connection.Dispose();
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
        Assert.Equal(["income_summary", "list_courses"], (await finance.ListToolsAsync()).Select(t => t.Name).Order());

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
            db.RevokedMcpKeys.Add(new RevokedMcpKey { Scope = "finance", Fingerprint = McpScopes.Fingerprint("finance-key-not-real"), At = DateTime.UtcNow });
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
        Assert.Equal(("mcp: finance", "mcp.refused", "add_course"), (entry.Actor, entry.Action, entry.Target));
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

        Use(db => { db.Accounts.Add(new Account { Email = "ann@example.com", StartsOn = new DateOnly(2026, 1, 1) }); return db.SaveChanges(); });
        await using var support = await Client("support-key-not-real");
        Assert.Contains("ann@example.com", Text(await support.CallToolAsync("list_members", new Dictionary<string, object?>())));

        var audit = Use(db => db.AuditEntries.OrderBy(a => a.Id).Select(a => new { a.Action, a.Result }).ToList());
        Assert.Equal(["mcp.refused", "mcp.refused", "mcp.call"], audit.Select(a => a.Action));
        Assert.DoesNotContain(audit, a => a.Result.Contains("ann@example.com"));
    }

    [Fact]   // criteria 3 + 5: a proposal goes to the approvals inbox, proposed by the key's scope
    public async Task ProposeTool_MakesAProposal_ProposerFromTheKey()
    {
        var course = Use(db => { var c = new Course { Title = "MCP basics", Status = "draft", Videos = [new() { Title = "Intro", Position = 1, DurationSeconds = 300 }] }; db.Courses.Add(c); db.SaveChanges(); return c; });

        await using var content = await Client("content-key-not-real");
        var result = await content.CallToolAsync("propose_publish_course",
            new Dictionary<string, object?> { ["courseId"] = course.Id, ["reason"] = "Has 3 lessons" });

        Assert.NotEqual(true, result.IsError);
        var proposal = Use(db => db.Proposals.Single());
        Assert.Equal(("course.publish", "mcp: content", ProposalStatus.Pending), (proposal.Type, proposal.ProposedBy, proposal.Status));
        Assert.Equal("draft", Use(db => db.Courses.Single().Status));   // nothing changed until someone of Content approves
        Assert.Contains(Use(db => db.AuditEntries.ToList()), a => a is { Action: "mcp.call", Target: "propose_publish_course", Actor: "mcp: content" });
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

        await using var support = await Client("support-key-not-real");
        var ending = Text(await support.CallToolAsync("list_members", new Dictionary<string, object?> { ["filter"] = "ending" }));
        Assert.Contains("ann@example.com", ending);
        Assert.DoesNotContain("bob@example.com", ending);
        Assert.Contains("access off", Text(await support.CallToolAsync("list_members", new Dictionary<string, object?> { ["search"] = "BOB" })));
        // #94: arguments that may name a customer are not kept in the append-only log, only their names
        Assert.Contains(Use(db => db.AuditEntries.ToList()), a => a is { Target: "list_members", Result: "{search} → ok" });

        await using var content = await Client("content-key-not-real");
        var bare = Text(await content.CallToolAsync("courses_without_lessons", new Dictionary<string, object?>()));
        Assert.Contains("Empty draft", bare);
        Assert.DoesNotContain("Old one", bare);   // retired courses don't need lessons
    }
}
