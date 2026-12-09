using System.Net;
using System.Security.Claims;
using LoopCastsWeb.Api;
using LoopCastsWeb.Data;
using LoopCastsWeb.Models;
using LoopCastsWeb.Services;
using LoopCastsWeb.Services.Agents;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static LoopCastsWeb.Services.Agents.CustomerServiceAgent;

namespace LoopCastsWeb.Tests;

/// #98: the rules that read a ticket (category, tone, refund). #159: the drafting agent is retired; a ticket is a case on
/// the work board now (WorkBoardTests).
public class CustomerServiceAgentTests
{
    private static readonly ClaimsPrincipal Lotte = new(new ClaimsIdentity(
        [new Claim(ClaimTypes.Name, "lotte@loopcasts.example"), new Claim(ClaimTypes.Role, StaffService.Support)], "test"));
    private static readonly ClaimsPrincipal Marieke = new(new ClaimsIdentity(
        [new Claim(ClaimTypes.Name, "marieke@loopcasts.example"), new Claim(ClaimTypes.Role, StaffService.Admin)], "test"));

    [Theory]   // criteria 1, 3, 4: category and confidence from the words; tone; refund
    [InlineData("Invoice?", "Where can I find my invoice?", "billing", Confidence.Medium, false, false)]
    [InlineData("Factuur", "Kan ik een factuur met btw krijgen?", "billing", Confidence.High, false, false)]
    [InlineData("Can't log in", "I reset my password but I still can't log in.", "access", Confidence.High, false, false)]
    [InlineData("Course question", "Which n8n course should I start with?", "content", Confidence.High, false, false)]
    [InlineData("Invoice for my course", "See subject.", "billing", Confidence.Low, false, false)]   // a tie: a person reads it
    [InlineData("Hello", "Quick question.", "other", Confidence.Low, false, false)]
    [InlineData("Refund NOW", "This is ridiculous, I want my money back!!!", "billing", Confidence.High, true, true)]
    [InlineData("WHERE IS MY INVOICE", "I PAID TWO WEEKS AGO", "billing", Confidence.High, true, false)]   // shouting
    [InlineData("Refund", "Can I get a refund for the second month, please?", "billing", Confidence.Medium, false, true)]
    public void Assess_Rules(string subject, string message, string category, Confidence confidence, bool angry, bool refund)
    {
        var a = Assess($"{subject}\n{message}");
        Assert.Equal((category, confidence, angry, refund), (a.Category, a.Confidence, a.Angry, a.Refund));
        Assert.Equal(angry || confidence == Confidence.Low, a.NeedsPerson is not null);
    }

    private static async Task<(IServiceProvider Sp, AppDbContext Db, Dictionary<string, int> T)> SeedAsync(HttpMessageHandler? claude = null)
    {
        var sp = TestDb.Services(config: claude is null ? null : new() { ["Anthropic:ApiKey"] = "test-key-not-real" }, claude: claude);
        foreach (var role in StaffService.Roles) await sp.GetRequiredService<RoleManager<IdentityRole>>().CreateAsync(new IdentityRole(role));
        await sp.GetRequiredService<StaffService>().InviteAsync("Lotte Janssens", "lotte@loopcasts.example", [StaffService.Support], "seed");

        var db = sp.GetRequiredService<AppDbContext>();
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var ann = new Order { Name = "Ann", Email = "ann@example.com", Country = "BE", PlanCode = "yearly", Price = 149m, AccessKey = "a", IsPaid = true };
        var bob = new Order { Name = "Bob", Email = "bob@example.com", Country = "BE", PlanCode = "monthly", Price = 15m, AccessKey = "b", IsPaid = true };
        db.Orders.AddRange(ann, bob);
        await db.SaveChangesAsync();
        db.Invoices.Add(new Invoice { OrderId = ann.Id, Number = "2026-0042", IssuedOn = today.AddDays(-10), BillingName = "Ann",
            BillingCountry = "BE", AmountExclVat = 149m, Total = 180.29m });
        db.Accounts.AddRange(new Account { OrderId = ann.Id, Email = "ann@example.com", StartsOn = today.AddDays(-10), EndsOn = today.AddDays(300) },
            new Account { OrderId = bob.Id, Email = "bob@example.com", StartsOn = today.AddDays(-40), EndsOn = today.AddDays(-5), IsActive = false });

        var waiting = DateTime.UtcNow.AddMinutes(-5);
        Ticket T(string email, string subject, string message, TicketStatus status = TicketStatus.New) => new()
        {
            Email = email, Name = email.Split('@')[0], Subject = subject, Source = Ticket.Form, Status = status, CreatedAt = waiting,
            WaitingSince = waiting, Messages = [new() { Author = "x", Body = message, At = waiting }],
        };
        var tickets = new Dictionary<string, Ticket>
        {
            ["billing"] = T("ann@example.com", "Invoice?", "Where is my invoice? I'd like a refund for the second month."),
            ["access"] = T("ann@example.com", "Can't log in", "I can't log in any more, the password reset didn't help."),
            ["ended"] = T("bob@example.com", "Access", "My lessons don't open, is my account locked?"),
            ["angry"] = T("cara@example.com", "This is ridiculous!!", "Money back now."),
            ["unclear"] = T("dan@example.com", "Hello", "Quick question."),
            ["noplan"] = T("eve@example.com", "Login", "I cannot log in."),
            ["answered"] = T("ann@example.com", "Invoice", "Where is my invoice?", TicketStatus.Answered),
            ["access+refund"] = T("fay@example.com", "Can't log in", "The password reset fails and I can't log in. Otherwise I want a refund.", TicketStatus.Closed),
        };
        db.Tickets.AddRange(tickets.Values);
        await db.SaveChangesAsync();
        return (sp, db, tickets.ToDictionary(t => t.Key, t => t.Value.Id));
    }

    [Fact]   // criterion 3: refund questions show for Finance on the dashboard (open tickets only)
    public async Task Dashboard_FlagsRefundsForFinance()
    {
        var (sp, _, t) = await SeedAsync();
        var view = await sp.GetRequiredService<Dashboard>().LoadAsync(Marieke, DateTime.UtcNow);

        var refunds = view.Attention.Where(a => a.Text.StartsWith("Refund asked")).Select(a => a.Fragment).Order();
        Assert.Equal(new[] { $"ticket-{t["billing"]}", $"ticket-{t["angry"]}" }.Order(), refunds);
        Assert.DoesNotContain((await sp.GetRequiredService<Dashboard>().LoadAsync(Lotte, DateTime.UtcNow)).Attention,
            a => a.Text.StartsWith("Refund asked"));   // Support answers; Finance decides
    }
}
