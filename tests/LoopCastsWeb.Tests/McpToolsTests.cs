using System.Reflection;
using LoopCastsWeb.Api;
using LoopCastsWeb.Data;
using LoopCastsWeb.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Server;

namespace LoopCastsWeb.Tests;

/// #84: MCP tools add courses and lessons with the same rules as Admin → Courses; only with the right key.
public class McpToolsTests
{
    private readonly ServiceProvider _sp = TestDb.Services();
    private AppDbContext Db => _sp.GetRequiredService<AppDbContext>();

    [Fact]   // #93: every tool belongs to at least one client scope, and every scope names only real tools
    public void Tools_AllInAScope()
    {
        var names = typeof(McpTools).GetMethods().Select(m => m.GetCustomAttribute<McpServerToolAttribute>()?.Name).OfType<string>();
        Assert.Equal(names.Order(), McpScopes.Tools.Values.SelectMany(t => t).Distinct().Order());
    }

    [Theory]
    [InlineData(null, "abc", null)]                  // no Mcp:Key configured = closed
    [InlineData("", "", null)]
    [InlineData("right-key", "", null)]
    [InlineData("right-key", "wrong", null)]
    [InlineData("right-key", "right-key", "content")]   // #84's key keeps working as the content key (#93)
    public void ScopeFor_OnlyWithAConfiguredKey(string? configured, string sent, string? expected)
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Mcp:Key"] = configured }).Build();
        Assert.Equal(expected, McpScopes.ScopeFor(sent, config));
    }

    [Fact]
    public async Task AddCourse_IsADraftWithTheLevel()
    {
        var answer = await McpTools.AddCourse(Db, " RAG with n8n ", "advanced");

        Assert.StartsWith("Added course", answer);
        var course = await Db.Courses.AsNoTracking().SingleAsync();
        Assert.Equal(("RAG with n8n", CourseLevel.Advanced, "draft"), (course.Title, course.Level, course.Status));
    }

    [Theory]
    [InlineData("rag WITH n8n", "Beginner", "already exists")]
    [InlineData("New one", "Expert", "Choose a level")]
    [InlineData("New one", "2", "Choose a level")]      // a number is not a level
    [InlineData("New one", "Beginner,Advanced", "Choose a level")]
    [InlineData("", "Beginner", "Give the course a title")]
    public async Task AddCourse_Invalid_NothingAdded(string title, string level, string expected)
    {
        await McpTools.AddCourse(Db, "RAG with n8n", "Beginner");

        var answer = await McpTools.AddCourse(Db, title, level);

        Assert.StartsWith("Not added", answer);
        Assert.Contains(expected, answer);
        Assert.Equal(1, await Db.Courses.CountAsync());
    }

    [Fact]
    public async Task AddVideo_SavedAtTheEnd_TotalsAndAdminFlag()
    {
        var course = new Course { Title = "n8n basics", Status = "live", VideoCount = 12, DurationMinutes = 80 };   // CSV totals
        Db.Courses.Add(course);
        await Db.SaveChangesAsync();

        await McpTools.AddVideo(Db, course.Id, "Intro", "05:30", "00:00 Hello\n02:10 Setup");
        var answer = await McpTools.AddVideo(Db, course.Id, "Setup", "1:00", beingGenerated: true);

        Assert.Contains("2 lessons, 7 min", answer);
        var saved = await Db.Courses.Include(c => c.Videos).AsNoTracking().SingleAsync();
        Assert.Equal((2, 7, true), (saved.VideoCount, saved.DurationMinutes, saved.EditedInAdmin));
        Assert.Equal([(1, VideoStatus.Live), (2, VideoStatus.BeingGenerated)], saved.Videos.OrderBy(v => v.Position).Select(v => (v.Position, v.Status)));
    }

    [Theory]
    [InlineData("5 min", null, null, "Enter the duration")]
    [InlineData("05:30", "06:00 Too late", null, "after the end")]
    [InlineData("05:30", null, 1, "already used")]
    [InlineData("05:30", null, 0, "position from 1 to 999")]
    [InlineData("05:30", "TOO_LONG", null, "under 4000 characters")]
    public async Task AddVideo_AdminRules_NothingAdded(string duration, string? chapters, int? position, string expected)
    {
        var course = new Course { Title = "n8n basics", Status = "live" };
        Db.Courses.Add(course);
        await Db.SaveChangesAsync();
        await McpTools.AddVideo(Db, course.Id, "First", "01:00");

        if (chapters == "TOO_LONG") chapters = string.Concat(Enumerable.Range(0, 600).Select(i => $"00:{i % 60:00} x\n"));
        var answer = await McpTools.AddVideo(Db, course.Id, "Second", duration, chapters, position);

        Assert.StartsWith("Not added", answer);
        Assert.Contains(expected, answer);
        Assert.Equal(1, await Db.Videos.CountAsync());
    }

    [Fact]
    public async Task AddVideo_UnknownCourse_Refused() =>
        Assert.Contains("no course with id 42", await McpTools.AddVideo(Db, 42, "Intro", "05:30"));
}
