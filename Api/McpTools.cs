using System.ComponentModel;
using System.Text.Json;
using LoopCastsWeb.Data;
using LoopCastsWeb.Models;
using LoopCastsWeb.Services;
using LoopCastsWeb.Services.Agents;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using ModelContextProtocol.Server;

namespace LoopCastsWeb.Api;

/// <summary>
/// #84: MCP server at /mcp, so staff work with the business by asking an AI assistant (Claude, n8n).
/// Same rules as the admin pages (CourseCatalogue, CustomerData, Dashboard, Approvals): no logic twice.
/// #93: which client may call which tool = McpScopes (the key in the X-LoopCasts-Mcp-Key header decides).
/// New courses are drafts; a change beyond that is a proposal that a person approves (propose_*, #91).
/// </summary>
[McpServerToolType]
public static class McpTools
{
    public const string KeyHeader = "X-LoopCasts-Mcp-Key";
    public const int MaxMembers = 50;

    [McpServerTool(Name = "list_courses", ReadOnly = true)]
    [Description("Lists every LoopCasts course (draft, live and retired) with its id, title, level, status and lessons. Use the id for add_video.")]
    public static async Task<string> ListCourses(AppDbContext db)
    {
        var courses = await db.Courses.Include(c => c.Videos).AsNoTracking().ToListAsync();
        if (courses.Count == 0) return "No courses yet.";
        return string.Join('\n', courses.OrderBy(c => c.Level).ThenBy(c => c.Title).Select(c =>
            $"id {c.Id}: {c.Title} ({c.Level}, {c.Status}), {Lessons(c.Videos.Count)}" +
            (c.Videos.Count > 0 ? $", next free position {CourseCatalogue.NextPosition(c)}" : "")));
    }

    [McpServerTool(Name = "add_course")]
    [Description("Adds a new course as a draft (not on the site until staff publish it in Admin → Courses).")]
    public static async Task<string> AddCourse(AppDbContext db,
        [Description("Course title, max 120 characters, must be new")] string title,
        [Description("Beginner, Intermediate or Advanced")] string level,
        AgentRunner? agents = null)   // #136: a DI service, so not in the tool's schema; null in a unit test
    {
        var (course, problems) = await CourseCatalogue.AddCourseAsync(db, title, ParseLevel(level), "draft");
        if (course is not null) _ = agents?.Raise(ContentAgent.CourseChanged);
        return course is null
            ? NotAdded(problems)
            : $"Added course id {course.Id}: {course.Title} ({course.Level}, draft). Add lessons with add_video; publish it in Admin → Courses.";
    }

    [McpServerTool(Name = "add_video")]
    [Description("Adds a lesson (video) to a course. Same rules as Admin → Course: duration mm:ss or h:mm:ss, chapters one 'mm:ss Title' per line in time order inside the video, position free in the course.")]
    public static async Task<string> AddVideo(AppDbContext db,
        [Description("Course id from list_courses")] int courseId,
        [Description("Lesson title, max 160 characters")] string title,
        [Description("Duration like 05:30 or 1:02:03")] string duration,
        [Description("Optional chapters, one per line: '00:00 Introduction'")] string? chapters = null,
        [Description("Optional position (1 = first); default: after the last lesson")] int? position = null,
        [Description("true when the video is still being generated; default false (live)")] bool beingGenerated = false,
        AgentRunner? agents = null)   // #136: as in add_course
    {
        var course = await db.Courses.Include(c => c.Videos).FirstOrDefaultAsync(c => c.Id == courseId);
        if (course is null) return $"Not added: there is no course with id {courseId}. Use list_courses.";

        var input = new CourseCatalogue.LessonInput(title, position ?? CourseCatalogue.NextPosition(course), duration, chapters,
            beingGenerated ? VideoStatus.BeingGenerated : VideoStatus.Live);
        var (video, problems) = await CourseCatalogue.AddLessonAsync(db, course, input);
        if (video is not null) _ = agents?.Raise(ContentAgent.CourseChanged);
        return video is null
            ? NotAdded(problems)
            : $"Added lesson {video.Position} \"{video.Title}\" ({CourseCatalogue.FormatDuration(video.DurationSeconds)}) to {course.Title}. " +
              $"The course now has {Lessons(course.Videos.Count)}, {course.DurationMinutes} min.";
    }

    [McpServerTool(Name = "courses_without_lessons", ReadOnly = true)]
    [Description("Lists live and draft courses that have no lesson yet (id, title, status). Same list as the dashboard tile.")]
    public static async Task<string> CoursesWithoutLessons(AppDbContext db)
    {
        var courses = await CourseCatalogue.WithoutLessons(db.Courses.AsNoTracking()).OrderBy(c => c.Title).ToListAsync();
        return courses.Count == 0 ? "Every live and draft course has lessons."
            : $"{courses.Count} courses without lessons:\n" + string.Join('\n', courses.Select(c => $"id {c.Id}: {c.Title} ({c.Status})"));
    }

    [McpServerTool(Name = "propose_publish_course")]
    [Description("Asks the Content department to publish a draft course. Nothing changes until someone of Content approves it in Admin › Approvals; the site then checks the course again.")]
    public static async Task<string> ProposePublishCourse(Approvals approvals, IHttpContextAccessor http,
        [Description("Course id from list_courses or courses_without_lessons")] int courseId,
        [Description("Why it is ready, shown to the approver, max 1000 characters")] string reason)
    {
        // the proposer comes from the key (McpScopes), never from the client's input
        var outcome = await approvals.ProposeAsync("course.publish", courseId.ToString(), "", reason,
            McpScopes.Actor(McpScopes.Of(http.HttpContext?.User)));
        return Proposed(outcome);
    }

    [McpServerTool(Name = "propose_disable_customer")]
    [Description("Asks Support to disable a customer's access (login and accounts; it can be switched on again). Nothing changes until someone of Support approves it in Admin › Approvals. Erasing personal data is never possible through MCP.")]
    public static async Task<string> ProposeDisableCustomer(Approvals approvals, UserManager<IdentityUser> users, IHttpContextAccessor http,
        [Description("The customer's e-mail address, e.g. from list_members")] string email,
        [Description("Why, shown to the approver, max 1000 characters")] string reason)
    {
        // the proposal names the login id, never the e-mail (the audit log is append-only, #94)
        var user = Input.IsEmail(email) ? await users.FindByEmailAsync(email.Trim()) : null;
        if (user is null) return "Not proposed: there is no customer login with this e-mail.";
        return Proposed(await approvals.ProposeAsync("customer.disable", user.Id, "", reason,
            McpScopes.Actor(McpScopes.Of(http.HttpContext?.User))));
    }

    [McpServerTool(Name = "propose_offboard_staff")]
    [Description("Asks an Admin to offboard an employee who left: their login off, departments removed, the MCP keys they knew refused, n8n user removed, with a report. Nothing changes until an Admin approves it in Admin › Approvals.")]
    public static async Task<string> ProposeOffboardStaff(Approvals approvals, UserManager<IdentityUser> users, IHttpContextAccessor http,
        [Description("The employee's work e-mail, e.g. tom@loopcasts.example")] string email,
        [Description("Why, shown to the Admin, max 1000 characters")] string reason)
    {
        var user = Input.IsEmail(email) ? await users.FindByEmailAsync(email.Trim()) : null;
        if (user is null) return "Not proposed: there is no login with this e-mail.";
        return Proposed(await approvals.ProposeAsync("staff.offboard", user.Id, "", reason,
            McpScopes.Actor(McpScopes.Of(http.HttpContext?.User))));   // the check refuses a login that isn't staff
    }

    [McpServerTool(Name = "propose_ticket_reply")]
    [Description("Asks Support to send a reply to a support ticket (#98). Nothing is sent until someone of Support approves it in Admin › Approvals; they can also change it on the ticket page first. Never promise a refund: Finance decides.")]
    public static async Task<string> ProposeTicketReply(Approvals approvals, IHttpContextAccessor http,
        [Description("The ticket's number: 12 for T-12")] int ticketId,
        [Description("The reply as the customer reads it; the e-mail starts with \"Hi {name},\" itself")] string reply,
        [Description("True when the reply asks the customer something (the ticket then waits for them)")] bool asksCustomer,
        [Description("Why, shown to the approver, max 1000 characters")] string reason)
    {
        var draft = new Tickets.Draft(reply.Trim(), asksCustomer ? TicketStatus.Waiting : TicketStatus.Answered);
        return Proposed(await approvals.ProposeAsync("ticket.reply", ticketId.ToString(), JsonSerializer.Serialize(draft), reason,
            McpScopes.Actor(McpScopes.Of(http.HttpContext?.User))));   // the site re-checks the ticket on approval
    }

    [McpServerTool(Name = "propose_newsletter")]
    [Description("Drafts this month's newsletter, the same way the Marketing agent does (#102): the courses published since the last newsletter, a lesson to try and the real prices. Nothing is sent until someone of Marketing approves it in Admin › Approvals (or edits it on Admin › Newsletter). One a month.")]
    public static async Task<string> ProposeNewsletter(AppDbContext db, Approvals approvals, N8nNotifier n8n, IHttpContextAccessor http,
        [Description("Why now, shown to the approver, max 1000 characters")] string reason)
    {
        var now = DateTime.UtcNow;
        if (await MarketingAgent.AlreadyAsync(db, Schedule.Today(now)) is { } already) return $"Not proposed: {already}";
        var (material, why) = await MarketingAgent.GatherAsync(db, now);
        if (material is null) return $"Not proposed: {why}";
        var draft = MarketingAgent.Compose(material, MarketingAgent.Opening, n8n.BaseUrl);
        return Proposed(await approvals.ProposeAsync(MarketingAgent.SendAction, material.Month, JsonSerializer.Serialize(draft), reason,
            McpScopes.Actor(McpScopes.Of(http.HttpContext?.User))));
    }

    [McpServerTool(Name = "newsletter_stats", ReadOnly = true)]
    [Description("The last 12 newsletters: date, subject, how many got it and how many unsubscribed in the week after. No addresses.")]
    public static async Task<string> NewsletterStats(AppDbContext db)
    {
        var stats = await Newsletter.StatsAsync(db);
        return stats.Count == 0 ? "No newsletter was sent yet."
            : string.Join('\n', stats.Select(s => $"{s.SentAt:dd/MM/yyyy} \"{s.Subject}\": sent to {s.Sent}, {s.Unsubscribed} unsubscribed in the week after"));
    }

    private static string Proposed(Approvals.Outcome outcome) => outcome.Error is { } error ? $"Not proposed: {error}"
        : $"{outcome.Done} Proposal {outcome.Proposal!.Id}: someone of {outcome.Proposal.Department} decides in Admin › Approvals.";

    [McpServerTool(Name = "income_summary", ReadOnly = true)]
    [Description("Income excl. VAT per month from the invoices, the last 6 months (Brussels months). Same numbers as the dashboard.")]
    public static async Task<string> IncomeSummary(Dashboard dashboard)
    {
        var months = await dashboard.IncomeAsync(DateTime.UtcNow);
        return "Income excl. VAT per month:\n" + string.Join('\n', months.Select(m => $"{m.Month}: {Dashboard.Euro(m.Value)}"));
    }

    [McpServerTool(Name = "list_members", ReadOnly = true)]
    [Description("Customer accounts for support: e-mail, start, end and whether access is on. Same filters as Admin › Invoices & accounts. At most 50, the ones ending first.")]
    public static async Task<string> ListMembers(AppDbContext db,
        [Description("Optional: active, ending (within 30 days) or ended; anything else = all")] string? filter = null,
        [Description("Optional: part of the e-mail address")] string? search = null)
    {
        var today = Dashboard.Today(DateTime.UtcNow);
        var accounts = await CustomerData.FilterAccounts(db.Accounts.AsNoTracking(), filter, Input.Search(search), today)
            .OrderBy(a => a.EndsOn == null).ThenBy(a => a.EndsOn)   // ending first; lifetime accounts last
            .Take(MaxMembers + 1).ToListAsync();
        if (accounts.Count == 0) return "No accounts match.";
        var lines = accounts.Take(MaxMembers).Select(a =>
            $"{a.Email}: {a.StartsOn:dd/MM/yyyy} to {(a.EndsOn?.ToString("dd/MM/yyyy") ?? "lifetime")}, " +
            (!a.IsActive ? "access off" : a.EndsOn < today ? "active but past its end" : "active"));
        return string.Join('\n', lines) + (accounts.Count > MaxMembers ? $"\nOnly the first {MaxMembers}; use filter or search." : "");
    }

    // "advanced" → Advanced; numbers and unknown words → null (refused by CourseCatalogue)
    private static CourseLevel? ParseLevel(string? text) =>
        Enum.GetValues<CourseLevel>().Cast<CourseLevel?>().FirstOrDefault(l => l.ToString()!.Equals(text?.Trim(), StringComparison.OrdinalIgnoreCase));

    private static string Lessons(int n) => n == 1 ? "1 lesson" : $"{n} lessons";

    private static string NotAdded(List<CourseCatalogue.Problem> problems) =>
        "Not added: " + string.Join(" ", problems.Select(p => p.Message));
}
