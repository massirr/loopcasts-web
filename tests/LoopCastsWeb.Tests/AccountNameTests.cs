using System.Security.Claims;
using SettingsPage = LoopCastsWeb.Areas.Identity.Pages.Account.Manage.IndexModel;
using LoopCastsWeb.Data;
using LoopCastsWeb.Models;
using LoopCastsWeb.Pages;
using LoopCastsWeb.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace LoopCastsWeb.Tests;

/// #88: the account's own name (Account settings) is separate from the billing name typed on an order.
/// The fallback for logins without a name (last paid order, else the e-mail) is in CustomerDataTests.
public class AccountNameTests
{
    private readonly ServiceProvider _sp = TestDb.Services();
    private AppDbContext Db => _sp.GetRequiredService<AppDbContext>();
    private UserManager<IdentityUser> Users => _sp.GetRequiredService<UserManager<IdentityUser>>();
    private MemberService Members => _sp.GetRequiredService<MemberService>();

    private async Task<IdentityUser> Login(string email)
    {
        var user = new IdentityUser { UserName = email, Email = email };
        await Users.CreateAsync(user);
        return user;
    }

    private async Task<Order> Pay(string name, string email = "ann@example.com")
    {
        var order = new Order { Name = name, Email = email, Country = "BE", PlanCode = "yearly", Price = Plans.Find("yearly")!.Price, AccessKey = "k" };
        Db.Orders.Add(order);
        await Db.SaveChangesAsync();
        await _sp.GetRequiredService<PaymentService>().MarkPaidAsync(order.Id);
        return order;
    }

    private static PageContext Context(IdentityUser user) => new(new ActionContext(
        new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, user.Id)], "test")) },
        new RouteData(), new CompiledPageActionDescriptor()));

    [Fact]   // criteria 1 + 7: trimmed, then the header (NameAsync) shows it
    public async Task SetName_Trimmed_HeaderShowsIt()
    {
        var user = await Login("ann@example.com");

        Assert.Null(await Members.SetNameAsync(user, "  Ann Peeters  "));
        Assert.Null(await Members.SetNameAsync(user, "Ann Maes"));   // second save replaces, no 2nd claim

        Assert.Equal("Ann Maes", await CustomerData.NameAsync(Db, "ANN@example.com"));
        Assert.Single(await Users.GetClaimsAsync(user));
    }

    [Theory]   // criterion 7: checked on the server, not only by the browser's required/maxlength
    [InlineData(null)]
    [InlineData("   ")]
    [InlineData("101")]
    public async Task SetName_EmptyOrTooLong_Refused(string? name)
    {
        var user = await Login("ann@example.com");

        Assert.NotNull(await Members.SetNameAsync(user, name == "101" ? new string('a', 101) : name));
        Assert.Empty(await Users.GetClaimsAsync(user));
    }

    [Fact]   // criteria 2 + 5: the first paid order names the new login; a later billing name doesn't rename it
    public async Task FirstPaidOrder_NamesTheLogin_LaterOrderDoesNotRename()
    {
        await Pay("Ann Peeters");
        var second = await Pay("test");

        Assert.Equal("Ann Peeters", await CustomerData.NameAsync(Db, "ann@example.com"));
        Assert.Equal("test", (await Db.Invoices.SingleAsync(i => i.OrderId == second.Id)).BillingName);
    }

    [Fact]   // criteria 2 + 4: a login from before #88 (no stored name) keeps the name it showed until now
    public async Task OldLogin_NextOrderWithOtherName_KeepsShownName()
    {
        await Login("ann@example.com");
        Db.Orders.Add(new Order { Name = "Ann Peeters", Email = "ann@example.com", Country = "BE", PlanCode = "yearly", IsPaid = true, AccessKey = "k" });
        await Db.SaveChangesAsync();

        await Pay("test");

        Assert.Equal("Ann Peeters", await CustomerData.NameAsync(Db, "ann@example.com"));
    }

    [Fact]   // "Delete my account" (Identity's DeleteAsync) takes the stored name with it
    public async Task DeleteLogin_RemovesTheName()
    {
        var user = await Login("ann@example.com");
        await Members.SetNameAsync(user, "Ann Peeters");

        await Users.DeleteAsync(user);

        Assert.Empty(await Db.UserClaims.ToListAsync());
    }

    [Fact]   // criterion 6: an invoice keeps the name it was issued with
    public async Task ChangeName_InvoiceKeepsItsName()
    {
        await Pay("Ann Peeters");
        var user = (await Users.FindByEmailAsync("ann@example.com"))!;

        await Members.SetNameAsync(user, "Ann Maes");

        Assert.Equal("Ann Peeters", (await Db.Invoices.AsNoTracking().SingleAsync()).BillingName);
    }

    [Fact]   // criterion 3: checkout is pre-filled with the account name, not the last billing name
    public async Task Checkout_PrefilledWithAccountName()
    {
        await Pay("Ann Peeters");
        await Pay("For my colleague");
        var user = (await Users.FindByEmailAsync("ann@example.com"))!;
        var page = new OrderModel(Db, new ViesClient(new HttpClient(), NullLogger<ViesClient>.Instance), Users)
        {
            Order = new Order(), PageContext = Context(user),
        };

        await page.OnGetAsync("yearly", null);

        Assert.Equal("Ann Peeters", page.Order.Name);
    }

    [Fact]   // criteria 1 + 7 on the page: an empty name shows an error under the field, a good one is saved
    public async Task SettingsPage_EmptyNameError_ValidNameSaved()
    {
        var user = await Login("ann@example.com");
        SettingsPage Page(string? name) => new(Users, Members, Db) { Name = name, PageContext = Context(user) };

        var bad = Page(" ");
        Assert.IsType<PageResult>(await bad.OnPostNameAsync());
        Assert.False(bad.ModelState.IsValid);

        Assert.IsType<RedirectToPageResult>(await Page("Ann Peeters").OnPostNameAsync());
        Assert.Equal("Ann Peeters", await CustomerData.NameAsync(Db, "ann@example.com"));
    }

    [Fact]   // only the signed-in login: the page has [Authorize] and takes the user from the cookie, not the form
    public void SettingsPage_NeedsLogin() =>
        Assert.True(Attribute.IsDefined(typeof(SettingsPage), typeof(Microsoft.AspNetCore.Authorization.AuthorizeAttribute)));
}
