using LoopCastsWeb.Data;
using LoopCastsWeb.Models;
using LoopCastsWeb.Services;
using Microsoft.Extensions.DependencyInjection;

namespace LoopCastsWeb.Tests;

/// #215 through the real app: a case's timeline and the agent page show a step's points as a list, and the words stay
/// text (an agent quoting a customer's "<script>" is shown, never run).
public class StepTextPageTests : IDisposable
{
    private readonly AppHost _app = new();
    public void Dispose() => _app.Dispose();

    [Fact]
    public async Task Timeline_And_AgentPage_ShowAList_AndEncode()
    {
        int caseId;
        using (var scope = _app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var c = new Case { Title = "T-1: A question", About = "ticket 1", Department = StaffService.Support, Stage = CaseStage.Working,
                Holder = "agent-support", CreatedAt = DateTime.UtcNow, Since = DateTime.UtcNow };
            c.Events.Add(new CaseEvent { At = DateTime.UtcNow, Actor = "agent-support", Kind = "noted",
                Text = "New → Support: Two things. (1) The <script>alert(1)</script> invoice (2) The login. Ticket T-1, from the form." });
            db.Cases.Add(c);
            await db.SaveChangesAsync();
            caseId = c.Id;
            db.Proposals.Add(new Proposal { Type = "case.promise", Target = c.Id.ToString(), Payload = "A free week", Department = StaffService.Admin,
                Reason = "Why: (1) the <b>late</b> invoice (2) a second login problem", ProposedBy = "mcp: agent-support",
                CreatedAt = DateTime.UtcNow, Status = ProposalStatus.Pending, CaseId = c.Id });
            await db.SaveChangesAsync();
        }
        var client = _app.Browser();
        await AppHost.LogInAsync(client, "boss@example.com", await _app.UserAsync("boss@example.com", StaffService.Admin));

        foreach (var url in new[] { $"/Admin/Case/{caseId}", "/Admin/Agent/agent-support" })
        {
            var html = await client.GetStringAsync(url);
            Assert.Contains("class=\"step-move\">New &#x2192; Support</p>", html);
            var list = System.Text.RegularExpressions.Regex.Replace(html, @">\s+<", "><");   // Razor's whitespace between tags
            Assert.Contains("<ol><li>The &lt;script&gt;alert(1)&lt;/script&gt; invoice</li><li>The login.</li></ol>", list);
            Assert.Contains("Ticket T-1, from the form.</p>", html);
            Assert.DoesNotContain("<script>alert(1)", html);
        }
        // the request card (Approvals and the case page): its reason too
        foreach (var url in new[] { "/Admin/Approvals", $"/Admin/Case/{caseId}" })
        {
            var html = System.Text.RegularExpressions.Regex.Replace(await client.GetStringAsync(url), @">\s+<", "><");
            Assert.Contains("<ol><li>the &lt;b&gt;late&lt;/b&gt; invoice</li><li>a second login problem</li></ol>", html);
        }
    }
}
