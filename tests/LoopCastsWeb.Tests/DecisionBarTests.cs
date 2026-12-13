using System.Net;
using System.Text.RegularExpressions;
using LoopCastsWeb.Data;
using LoopCastsWeb.Models;
using LoopCastsWeb.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace LoopCastsWeb.Tests;

/// #189 (findings 1 + 13): one decision bar on every Approvals card and on a case that waits for Marieke. Deciding on
/// the case page runs the same Approvals checks; the case goes back to its department.
public class DecisionBarTests : IDisposable
{
    private readonly AppHost _app = new();
    public void Dispose() => _app.Dispose();

    private async Task<HttpClient> AsAsync(string email, string role)
    {
        var client = _app.Browser();
        await AppHost.LogInAsync(client, email, await _app.UserAsync(email, role));
        return client;
    }

    private async Task<T> UseAsync<T>(Func<AppDbContext, Task<T>> work)
    {
        using var scope = _app.Services.CreateScope();
        return await work(scope.ServiceProvider.GetRequiredService<AppDbContext>());
    }

    /// A Support case that asked Marieke for a promise: the case waits for her, the request is pending.
    private async Task<(int Case, int Request)> WaitingCaseAsync()
    {
        using var scope = _app.Services.CreateScope();
        var ticket = await scope.ServiceProvider.GetRequiredService<Tickets>().OpenAsync("Ann", "ann@example.com", "Late", "Where is my invoice?", Ticket.Form);
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var c = db.Cases.Single(x => x.About == $"ticket {ticket.Id}");
        await Cases.HandOffAsync(db, Cases.Agent(Cases.Orchestrator)!, c.Id, "Support", "An invoice question.");
        Assert.Null((await Cases.TakeAsync(db, Cases.Agent("agent-support")!, c.Id)).Problem);
        var outcome = await scope.ServiceProvider.GetRequiredService<Approvals>()
            .ProposeAsync("case.promise", c.Id.ToString(), "We resend the invoice today.", "She asks twice.", "mcp: agent-support", c.Id);
        Assert.Null(outcome.Error);
        Cases.Waiting(db, c, "mcp: agent-support", "asked", "May I promise the invoice today?");
        await db.SaveChangesAsync();
        return (c.Id, db.Proposals.Single(p => p.CaseId == c.Id).Id);
    }

    /// The action of the page's form for this handler, as rendered (the tag helper writes action after the other attributes).
    private static string ActionOf(string html, string handler) =>
        WebUtility.HtmlDecode(Regex.Match(html, $"<form [^>]*action=\"([^\"]*handler={handler}[^\"]*)\"").Groups[1].Value);

    /// Posts a form exactly as the page renders it (its action and its antiforgery token).
    private static async Task<HttpResponseMessage> SubmitAsync(HttpClient client, string page, string handler, Dictionary<string, string> form)
    {
        var html = await client.GetStringAsync(page);
        var action = ActionOf(html, handler);
        Assert.NotEmpty(action);
        form["__RequestVerificationToken"] = Regex.Match(html, "name=\"__RequestVerificationToken\" type=\"hidden\" value=\"([^\"]+)\"").Groups[1].Value;
        return await client.PostAsync(action, new FormUrlEncodedContent(form));
    }

    [Fact]   // criteria 1 + 2: the same card and bar on Approvals and on the case page
    public async Task Bar_OnApprovalsCard_AndOnWaitingCase()
    {
        var (c, request) = await WaitingCaseAsync();
        var admin = await AsAsync("boss@example.com", StaffService.Admin);

        foreach (var page in new[] { "/Admin/Approvals", $"/Admin/Case/{c}" })
        {
            var html = await admin.GetStringAsync(page);
            Assert.Contains("class=\"card-foot decision-bar\"", html);
            Assert.Contains($"request={request}", ActionOf(html, "Approve"));
            Assert.Contains($"request={request}", ActionOf(html, "Reject"));
            Assert.Contains("Why? The agent reads your note.", html);
        }
    }

    [Fact]   // criterion 3: Approve on the case page → the same checks, back on the case, the case goes back to Support
    public async Task ApproveOnCase_DecidesAndMovesTheCaseOn()
    {
        var (c, request) = await WaitingCaseAsync();
        var admin = await AsAsync("boss@example.com", StaffService.Admin);

        var post = await SubmitAsync(admin, $"/Admin/Case/{c}", "Approve", []);

        Assert.Equal(HttpStatusCode.Redirect, post.StatusCode);
        Assert.Equal($"/Admin/Case/{c}", post.Headers.Location!.OriginalString);
        Assert.Equal(ProposalStatus.Approved, await UseAsync(db => db.Proposals.Where(p => p.Id == request).Select(p => p.Status).SingleAsync()));
        var back = await UseAsync(db => db.Cases.Where(x => x.Id == c).Select(x => new { x.Stage, x.Department }).SingleAsync());
        Assert.NotEqual(CaseStage.WaitingForMarieke, back.Stage);   // back with Support, which reads her decision
        Assert.Equal("Support", back.Department);
        var after = await admin.GetStringAsync($"/Admin/Case/{c}");
        Assert.Contains("flash-ok", after);
        Assert.DoesNotContain("decision-bar", after);   // nothing left to decide
    }

    [Fact]   // criterion 3: Reject needs a note, on the case page as on Approvals
    public async Task RejectOnCase_NeedsANote()
    {
        var (c, request) = await WaitingCaseAsync();
        var admin = await AsAsync("boss@example.com", StaffService.Admin);

        await SubmitAsync(admin, $"/Admin/Case/{c}", "Reject", new() { ["note"] = " " });
        Assert.Equal(ProposalStatus.Pending, await UseAsync(db => db.Proposals.Where(p => p.Id == request).Select(p => p.Status).SingleAsync()));
        Assert.Contains("flash-error", await admin.GetStringAsync($"/Admin/Case/{c}"));

        await SubmitAsync(admin, $"/Admin/Case/{c}", "Reject", new() { ["note"] = "No promises on invoices." });
        Assert.Equal(ProposalStatus.Rejected, await UseAsync(db => db.Proposals.Where(p => p.Id == request).Select(p => p.Status).SingleAsync()));
    }

    [Fact]   // criterion 3: the case page decides only its own requests (another case's request: refused, still pending)
    public async Task CasePage_RefusesAnotherCasesRequest()
    {
        var (c, _) = await WaitingCaseAsync();
        var (_, other) = await WaitingCaseAsync();
        var admin = await AsAsync("boss@example.com", StaffService.Admin);
        var html = await admin.GetStringAsync($"/Admin/Case/{c}");
        var token = Regex.Match(html, "name=\"__RequestVerificationToken\" type=\"hidden\" value=\"([^\"]+)\"").Groups[1].Value;

        var post = await admin.PostAsync($"/Admin/Case/{c}?handler=Approve&request={other}",
            new FormUrlEncodedContent(new Dictionary<string, string> { ["__RequestVerificationToken"] = token }));

        Assert.Equal($"/Admin/Case/{c}", post.Headers.Location!.OriginalString);
        Assert.Equal(ProposalStatus.Pending, await UseAsync(db => db.Proposals.Where(p => p.Id == other).Select(p => p.Status).SingleAsync()));
        Assert.Contains("not part of this case", await admin.GetStringAsync($"/Admin/Case/{c}"));
    }

    [Fact]   // criteria 1 + 3: Approvals' own bar still works (the handlers now read "request")
    public async Task ApproveOnApprovals_StillWorks()
    {
        var (_, request) = await WaitingCaseAsync();
        var admin = await AsAsync("boss@example.com", StaffService.Admin);

        var post = await SubmitAsync(admin, "/Admin/Approvals", "Approve", []);

        Assert.Equal("/Admin/Approvals", post.Headers.Location!.OriginalString);
        Assert.Equal(ProposalStatus.Approved, await UseAsync(db => db.Proposals.Where(p => p.Id == request).Select(p => p.Status).SingleAsync()));
    }

    [Fact]   // criterion 5: a department login can't decide from the case page, even with a valid token
    public async Task NotAdmin_CannotDecideOnCase()
    {
        var (c, request) = await WaitingCaseAsync();
        var staff = await AsAsync("help@example.com", StaffService.Support);
        var html = await staff.GetStringAsync("/Admin/Tickets");   // a page Support may open: a real token
        var token = Regex.Match(html, "name=\"__RequestVerificationToken\" type=\"hidden\" value=\"([^\"]+)\"").Groups[1].Value;
        Assert.NotEmpty(token);

        var post = await staff.PostAsync($"/Admin/Case/{c}?handler=Approve&request={request}",
            new FormUrlEncodedContent(new Dictionary<string, string> { ["__RequestVerificationToken"] = token }));

        // #199: Support may open its own department's case now, but the gate stays Marieke's: Approvals refuses
        Assert.Equal(HttpStatusCode.Redirect, post.StatusCode);
        Assert.Contains("This proposal is not in your inbox.", await staff.GetStringAsync($"/Admin/Case/{c}"));
        Assert.Equal(ProposalStatus.Pending, await UseAsync(db => db.Proposals.Where(p => p.Id == request).Select(p => p.Status).SingleAsync()));
    }
}
