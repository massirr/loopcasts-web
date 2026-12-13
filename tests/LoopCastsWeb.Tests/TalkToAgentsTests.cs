using System.Net;
using System.Security.Claims;
using System.Text.RegularExpressions;
using LoopCastsWeb.Data;
using LoopCastsWeb.Models;
using LoopCastsWeb.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace LoopCastsWeb.Tests;

/// #197 (ADR 0010 A, findings 4-6 and 10): people talk to agents through cases. New task = a case with the person as its
/// source; a note wakes the case's agent; ask_question waits for the first answer of Marieke or the case's department.
public class TalkToAgentsTests
{
    private static ClaimsPrincipal Staff(string email, params string[] roles) =>
        new(new ClaimsIdentity([new Claim(ClaimTypes.Name, email), .. roles.Select(r => new Claim(ClaimTypes.Role, r))], "test"));

    private static readonly ClaimsPrincipal Marieke = Staff("marieke@loopcasts.example", StaffService.Admin);
    private static readonly ClaimsPrincipal Lotte = Staff("lotte@loopcasts.example", StaffService.Support);
    private static readonly ClaimsPrincipal Pieter = Staff("pieter@loopcasts.example", StaffService.Content);
    private static readonly Cases.AgentInfo Support = Cases.Agent("agent-support")!;

    private static Task<List<int>> InboxAsync(AppDbContext db, Cases.AgentInfo agent) =>
        Cases.Inbox(db, agent, DateTime.UtcNow).Select(c => c.Id).ToListAsync();

    [Fact]   // criterion 1: a task is a case for that department, the person its source; Admin or that department only
    public async Task NewTask_IsACaseForTheDepartment_WithThePersonAsSource()
    {
        var db = TestDb.Create();

        var (c, problem) = await Cases.NewTaskAsync(db, "support", "Check T-3's account\nand tell me its plan.", Marieke);

        Assert.Null(problem);
        Assert.Equal(($"task {c!.Id}", "Task: Check T-3's account", StaffService.Support, CaseStage.WithDepartment),
            (c.About, c.Title, c.Department, c.Stage));
        var created = await db.CaseEvents.SingleAsync(e => e.CaseId == c.Id);
        Assert.Equal(("marieke@loopcasts.example", "created", "Check T-3's account\nand tell me its plan."), (created.Actor, created.Kind, created.Text));
        Assert.Equal([c.Id], await InboxAsync(db, Support));   // the Support agent's minute check sees it
        Assert.Contains(await db.AuditEntries.ToListAsync(), a => a.Action == "case.task" && a.Target == c.Reference);

        Assert.Null((await Cases.NewTaskAsync(db, StaffService.Support, "Also this one.", Lotte)).Problem);   // her own department
        Assert.Contains("Only an Admin or someone of Finance", (await Cases.NewTaskAsync(db, StaffService.Finance, "Refund it.", Lotte)).Problem);
        Assert.Contains("Choose a department", (await Cases.NewTaskAsync(db, "Sales", "x", Marieke)).Problem);
        Assert.Contains("Write the task", (await Cases.NewTaskAsync(db, StaffService.Support, "  ", Marieke)).Problem);
        Assert.Equal(2, await db.Cases.CountAsync());
    }

    [Fact]   // criterion 2: a note is a step; a Working case goes back to its department, so the agent is woken again
    public async Task Note_OnAWorkingCase_WakesItsAgent()
    {
        var db = TestDb.Create();
        var (c, _) = await Cases.NewTaskAsync(db, StaffService.Support, "Look at T-3.", Marieke);
        Assert.Null((await Cases.TakeAsync(db, Support, c!.Id)).Problem);
        var wakes = new AgentWakes();
        Assert.True(wakes.ShouldWake(Support.Scope, ["seen before the note"], DateTime.UtcNow, null));
        Assert.Empty(await InboxAsync(db, Support));   // working on it, not quiet yet: nothing new for its inbox

        Assert.Null(await Cases.NoteAsync(db, c.Id, "It is about the yearly plan.", Marieke));

        var after = await db.Cases.AsNoTracking().SingleAsync(x => x.Id == c.Id);
        Assert.Equal((CaseStage.WithDepartment, (string?)null), (after.Stage, after.Holder));
        Assert.Equal([c.Id], await InboxAsync(db, Support));
        var note = await db.CaseEvents.OrderBy(e => e.Id).LastAsync(e => e.CaseId == c.Id);
        Assert.Equal(("marieke@loopcasts.example", "noted", "It is about the yearly plan."), (note.Actor, note.Kind, note.Text));
        Assert.True(wakes.ShouldWake(Support.Scope, [$"{c.Id}:{note.Id}"], DateTime.UtcNow, null));   // new work: the model starts

        Assert.Equal("You can't add a note to this case.", await Cases.NoteAsync(db, c.Id, "Hi", Pieter));   // not Content's case
        Assert.EndsWith("is done.", await Cases.CloseAsync(db, Support, c.Id, "Done."));
        Assert.Contains("is done", await Cases.NoteAsync(db, c.Id, "One more thing.", Marieke));
    }

    [Fact]   // criteria 3, 4: the agent asks; the case waits; the first answer counts and sends it back; a second is refused
    public async Task AskQuestion_WaitsForTheFirstAnswer()
    {
        var sp = TestDb.Services();
        var db = sp.GetRequiredService<AppDbContext>();
        var (c, _) = await Cases.NewTaskAsync(db, StaffService.Support, "Send the customer their invoice.", Marieke);

        Assert.StartsWith("Not asked: write the question", await Cases.AskAsync(db, Support, c!.Id, " "));
        Assert.StartsWith("Asked.", await Cases.AskAsync(db, Support, c.Id, "Which customer do you mean?"));

        var waiting = await db.Cases.AsNoTracking().SingleAsync(x => x.Id == c.Id);
        Assert.Equal(CaseStage.WaitingForMarieke, waiting.Stage);
        Assert.Equal("Which customer do you mean?", (await Cases.QuestionAsync(db, waiting))!.Text);
        Assert.Contains("waits for Marieke", Cases.Problem(waiting, Support));   // the agent leaves it until the answer
        var office = (await sp.GetRequiredService<Office>().LoadAsync(DateTime.UtcNow)).Waiting;
        Assert.Equal(("Question from Support agent (AI)", $"/Admin/Case/{c.Id}#question", $"question:{c.Id}"),
            (office.Single().What, office.Single().Link, office.Single().Key));

        var q = (await Cases.QuestionAsync(db, waiting))!.Id;
        Assert.Equal("You can't answer on this case.", await Cases.AnswerAsync(db, c.Id, q, "Ann.", Pieter));   // not his department
        Assert.Null(await Cases.AnswerAsync(db, c.Id, q, "Ann Peeters, T-3.", Lotte));   // a person of Support may answer
        Assert.Contains("doesn't wait for an answer", await Cases.AnswerAsync(db, c.Id, q, "Bob.", Marieke));   // the first one counted

        var back = await db.Cases.AsNoTracking().SingleAsync(x => x.Id == c.Id);
        Assert.Equal((CaseStage.WithDepartment, (string?)null), (back.Stage, back.Holder));
        Assert.Equal([c.Id], await InboxAsync(db, Support));
        Assert.Single(await db.CaseEvents.Where(e => e.CaseId == c.Id && e.Kind == "answered").ToListAsync());
        Assert.Contains("Ann Peeters, T-3.", await Cases.DescribeAsync(db, await Cases.ReadableAsync(db, Support, c.Id) ?? throw new()));
        Assert.Empty((await sp.GetRequiredService<Office>().LoadAsync(DateTime.UtcNow)).Waiting);
    }

    [Fact]   // criterion 3: the orchestrator only triages; a case that waits for the gate is not a question
    public async Task AskQuestion_NotForTheOrchestrator_AndAGateRequestIsNoQuestion()
    {
        var db = TestDb.Create();
        var (c, _) = await Cases.NewTaskAsync(db, StaffService.Support, "Look at T-3.", Marieke);
        Assert.Contains("only triages", await Cases.AskAsync(db, Cases.Agent(Cases.Orchestrator)!, c!.Id, "Which one?"));

        db.Proposals.Add(new Proposal { Type = "case.promise", Target = c.Id.ToString(), Payload = "A free month.", Reason = "r",
            Department = StaffService.Admin, ProposedBy = "mcp: agent-support", CreatedAt = DateTime.UtcNow, Status = ProposalStatus.Pending, CaseId = c.Id });
        await db.SaveChangesAsync();
        Assert.Contains("waits for Marieke. Ask when she has decided.", await Cases.AskAsync(db, Support, c.Id, "May I?"));   // review #197

        Assert.Null(await Cases.QuestionAsync(db, await db.Cases.AsNoTracking().SingleAsync(x => x.Id == c.Id)));
        Assert.Empty(await db.CaseEvents.Where(e => e.CaseId == c.Id && e.Kind == Cases.Question).ToListAsync());
    }

    [Fact]   // review #197: an old tab answers the question it showed, never a newer one
    public async Task Answer_ToAnOldQuestion_IsRefused()
    {
        var db = TestDb.Create();
        var (c, _) = await Cases.NewTaskAsync(db, StaffService.Support, "Look at T-3.", Marieke);
        await Cases.AskAsync(db, Support, c!.Id, "Which T-3?");
        var first = (await Cases.QuestionAsync(db, await db.Cases.AsNoTracking().SingleAsync(x => x.Id == c.Id)))!.Id;
        Assert.Null(await Cases.AnswerAsync(db, c.Id, first, "The one from Ann.", Lotte));
        await Cases.AskAsync(db, Support, c.Id, "Her yearly or monthly order?");

        Assert.Contains("Reload the case", await Cases.AnswerAsync(db, c.Id, first, "The one from Ann.", Marieke));
        Assert.Equal(CaseStage.WaitingForMarieke, (await db.Cases.AsNoTracking().SingleAsync(x => x.Id == c.Id)).Stage);
    }

    [Fact]   // review #197: a note on a New case stays New (the orchestrator wakes); on a waiting case it keeps waiting;
             // a 1000-character text with line breaks counts like the browser counts it
    public async Task Note_OnNewOrWaitingCases_KeepsTheirStage()
    {
        var db = TestDb.Create();
        var open = await Cases.OpenAsync(db, "ticket 99", "T-99: Hello", null, "New ticket.");
        await db.SaveChangesAsync();
        Assert.Null(await Cases.NoteAsync(db, open.Id, "Probably for Support.", Marieke));
        Assert.Equal(CaseStage.New, (await db.Cases.AsNoTracking().SingleAsync(x => x.Id == open.Id)).Stage);
        Assert.Equal([open.Id], await InboxAsync(db, Cases.Agent(Cases.Orchestrator)!));
        Assert.Equal("You can't add a note to this case.", await Cases.NoteAsync(db, open.Id, "Hi", Lotte));   // New = Admin only

        var (c, _) = await Cases.NewTaskAsync(db, StaffService.Support, "Look at T-3.", Marieke);
        await Cases.AskAsync(db, Support, c!.Id, "Which T-3?");
        Assert.Null(await Cases.NoteAsync(db, c.Id, string.Join("\r\n", Enumerable.Repeat(new string('x', 99), 10)), Marieke));   // 999 as the browser counts, 1008 with CRLF
        Assert.Equal(CaseStage.WaitingForMarieke, (await db.Cases.AsNoTracking().SingleAsync(x => x.Id == c.Id)).Stage);
        Assert.NotNull(await Cases.QuestionAsync(db, await db.Cases.AsNoTracking().SingleAsync(x => x.Id == c.Id)));
    }

    [Fact]   // criteria 1-4 through the pages: Office › New task, the case page's answer box and note form
    public async Task Pages_NewTask_Answer_Note()
    {
        using var app = new AppHost();
        var admin = app.Browser();
        await AppHost.LogInAsync(admin, "marieke@example.com", await app.UserAsync("marieke@example.com", StaffService.Admin));

        var office = await admin.GetStringAsync("/Admin/Office");
        var post = await admin.PostAsync("/Admin/Office?handler=Task", Form(office, ["department", "Support"], ["task", "Check the yearly plan of T-3."]));
        Assert.Equal(HttpStatusCode.Redirect, post.StatusCode);
        var url = post.Headers.Location!.ToString();
        var id = int.Parse(Regex.Match(url, @"/Admin/Case/(\d+)").Groups[1].Value);

        using (var scope = app.Services.CreateScope())
            Assert.StartsWith("Asked.", await Cases.AskAsync(scope.ServiceProvider.GetRequiredService<AppDbContext>(), Support, id, "Which T-3 do you mean?"));

        var page = await admin.GetStringAsync(url);
        Assert.Contains($"Task given: C-{id} is with Support.", page);
        Assert.Contains("id=\"question\"", page);
        Assert.Contains("Question from Support agent (AI)", page);
        Assert.Contains("Which T-3 do you mean?", page);

        var answerUrl = WebUtility.HtmlDecode(Regex.Match(page, "action=\"([^\"]*handler=Answer[^\"]*)\"").Groups[1].Value);
        Assert.Contains("question=", answerUrl);   // the form names its question (review #197)
        Assert.Equal(HttpStatusCode.Redirect, (await admin.PostAsync(answerUrl, Form(page, ["answer", "Ann Peeters."]))).StatusCode);
        page = await admin.GetStringAsync(url);
        Assert.Contains("Answered: the case is back with its agent.", page);
        Assert.DoesNotContain("id=\"question\"", page);
        Assert.Contains("Ann Peeters.", page);   // on the timeline

        await admin.PostAsync(answerUrl, Form(page, ["answer", "Bob."]));
        Assert.Contains("doesn&#x27;t wait for an answer", await admin.GetStringAsync(url));   // the first answer counted

        Assert.Equal(HttpStatusCode.Redirect, (await admin.PostAsync($"/Admin/Case/{id}?handler=Note", Form(page, ["note", "She has two accounts."]))).StatusCode);
        page = await admin.GetStringAsync(url);
        Assert.Contains("Noted: the agent sees it on its next look.", page);
        Assert.Contains("She has two accounts.", page);
    }

    private static FormUrlEncodedContent Form(string html, params string[][] fields) => new(
        fields.Select(f => new KeyValuePair<string, string>(f[0], f[1])).Append(new("__RequestVerificationToken",
            Regex.Match(html, "name=\"__RequestVerificationToken\" type=\"hidden\" value=\"([^\"]+)\"").Groups[1].Value)));
}
