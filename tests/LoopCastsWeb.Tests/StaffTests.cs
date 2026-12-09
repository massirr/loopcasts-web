using System.Security.Claims;
using LoopCastsWeb.Data;
using LoopCastsWeb.Services;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace LoopCastsWeb.Tests;

/// #90: staff logins with department roles (Admin › People), and which admin page each department may open.
public class StaffTests
{
    private readonly ServiceProvider _sp = TestDb.Services();
    private UserManager<IdentityUser> Users => _sp.GetRequiredService<UserManager<IdentityUser>>();
    private StaffService Staff => _sp.GetRequiredService<StaffService>();

    private static ClaimsPrincipal As(params string[] roles) =>
        new(new ClaimsIdentity(roles.Select(r => new Claim(ClaimTypes.Role, r)), "test"));

    private static ClaimsPrincipal Actor(IdentityUser user) =>
        new(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, user.Id), new Claim(ClaimTypes.Name, user.Email!)], "test"));

    private Task Seed() => AdminSeeder.SeedAsync(_sp, new ConfigurationBuilder().Build(), NullLogger.Instance);

    private async Task<IdentityUser> User(string email) => (await Users.FindByEmailAsync(email))!;

    [Fact]   // criterion 6: the one map behind every /Admin page; not listed = Admin only
    public void PageMap_EachDepartmentOnlyItsPages()
    {
        var lotte = As(StaffService.Support);
        Assert.True(StaffService.MayOpen(lotte, "/Admin/Orders"));
        Assert.True(StaffService.MayOpen(lotte, "/Admin/Invoices"));
        Assert.False(StaffService.MayOpen(lotte, "/Admin/Courses"));
        Assert.False(StaffService.MayOpen(lotte, "/Admin/People"));
        Assert.False(StaffService.MayOpen(lotte, "/Admin/Import"));
        Assert.False(StaffService.MayOpen(lotte, "/Admin/SomethingNew"));

        var pieter = As(StaffService.Content);
        Assert.True(StaffService.MayOpen(pieter, "/Admin/Course"));
        Assert.False(StaffService.MayOpen(pieter, "/Admin/Orders"));

        Assert.All(new[] { "/Admin/Orders", "/Admin/People", "/Admin/Import", "/Admin/SomethingNew" },
            page => Assert.True(StaffService.MayOpen(As(StaffService.Admin), page)));
        Assert.False(StaffService.MayOpen(As(MemberService.MemberRole), "/Admin/Orders"));   // a customer

        Assert.Equal("/Admin/Index", StaffService.Home(lotte));   // #92: every department opens on the dashboard
        Assert.Equal("/Admin/Index", StaffService.Home(pieter));
        Assert.Equal("/Admin/Index", StaffService.Home(As(StaffService.Marketing)));
        Assert.Null(StaffService.Home(As(MemberService.MemberRole)));   // a customer: no "Admin" link
    }

    [Fact]   // criteria 1 + 2: roles and the handbook team once, no passwords; a removed employee stays removed
    public async Task Seed_TeamOnce_WithoutPasswords()
    {
        await Seed();

        var people = await Staff.ListAsync();
        Assert.Equal(5, people.Count);
        Assert.All(people, p => Assert.False(p.HasPassword));
        var marieke = people.Single(p => p.User.Email == "marieke@loopcasts.example");
        Assert.Equal("Marieke De Smet", marieke.Name);
        Assert.Equal([StaffService.Admin], marieke.Roles);
        Assert.Equal([StaffService.IT], people.Single(p => p.Name == "Tom Verhaeghe").Roles);

        await Users.DeleteAsync(await User("tom@loopcasts.example"));   // Tom leaves
        await Seed();                                                    // next app start

        Assert.Null(await Users.FindByEmailAsync("tom@loopcasts.example"));
        Assert.Equal(4, (await Staff.ListAsync()).Count);
    }

    [Fact]   // criterion 4: a set-password link, never a password; only known departments
    public async Task Invite_NewLogin_SetupLinkNoPassword_OnlyKnownRoles()
    {
        await Seed();   // the roles exist from the first app start
        var result = await Staff.InviteAsync(" Nina Peeters ", "nina@loopcasts.example", ["Support", "Superuser"], "test");

        Assert.Null(result.Error);
        Assert.NotNull(result.SetupCode);
        var nina = (await Staff.ListAsync()).Single(p => p.User.Email == "nina@loopcasts.example");
        Assert.Equal(("Nina Peeters", false), (nina.Name, nina.HasPassword));
        Assert.Equal([StaffService.Support], nina.Roles);
        Assert.NotNull((await Staff.InviteAsync("Nina", "nina@loopcasts.example", ["IT"], "test")).Error);   // already staff
    }

    [Theory]   // criterion 4: checked on the server
    [InlineData("Nina", "not-an-email", "Support")]
    [InlineData("", "nina@loopcasts.example", "Support")]
    [InlineData("Nina", "nina@loopcasts.example", "Superuser")]
    public async Task Invite_BadInput_Refused(string name, string email, string role)
    {
        Assert.NotNull((await Staff.InviteAsync(name, email, [role], "test")).Error);
        Assert.Null(await Users.FindByEmailAsync(email));
    }

    [Fact]   // an existing customer login becomes staff with its own password: no setup link (takeover risk)
    public async Task Invite_ExistingLogin_NoSetupLink()
    {
        await Seed();
        var member = new IdentityUser { UserName = "ann@example.com", Email = "ann@example.com" };
        await Users.CreateAsync(member, "A-strong-pass-1!");

        var result = await Staff.InviteAsync("Ann", "ann@example.com", ["Finance"], "test");

        Assert.Null(result.SetupCode);
        Assert.True(await Users.IsInRoleAsync(member, StaffService.Finance));
    }

    [Fact]   // criterion 7: you can't remove your own Admin role; the last Admin can't lose Admin
    public async Task SetRoles_CantLockYourselfOut_LastAdminStays()
    {
        await Seed();
        var marieke = await User("marieke@loopcasts.example");
        var lotte = await User("lotte@loopcasts.example");

        Assert.Equal("You can't remove your own Admin role.",
            (await Staff.SetRolesAsync(marieke.Id, [StaffService.Finance], Actor(marieke))).Error);
        Assert.Equal("LoopCasts needs at least one Admin.",
            (await Staff.SetRolesAsync(marieke.Id, [StaffService.Finance], Actor(lotte))).Error);
        Assert.True(await Users.IsInRoleAsync(marieke, StaffService.Admin));

        Assert.Null((await Staff.SetRolesAsync(lotte.Id, [StaffService.Support, StaffService.Finance], Actor(marieke))).Error);
        Assert.Equal([StaffService.Finance, StaffService.Support], (await Users.GetRolesAsync(lotte)).Order());
    }

    [Fact]   // People only manages staff: no empty department list, never a customer login (forged id)
    public async Task SetRolesAndAccess_OnlyStaff_NeverEmpty()
    {
        await Seed();
        var marieke = await User("marieke@loopcasts.example");
        var lotte = await User("lotte@loopcasts.example");
        var customer = new IdentityUser { UserName = "ann@example.com", Email = "ann@example.com" };
        await Users.CreateAsync(customer);

        Assert.NotNull((await Staff.SetRolesAsync(lotte.Id, [], Actor(marieke))).Error);
        Assert.Equal([StaffService.Support], await Users.GetRolesAsync(lotte));
        Assert.NotNull((await Staff.SetRolesAsync(customer.Id, [StaffService.Admin], Actor(marieke))).Error);
        Assert.NotNull((await Staff.SetAccessAsync(customer.Id, false, Actor(marieke))).Error);
        Assert.Empty(await Users.GetRolesAsync(customer));
        Assert.False(await Users.IsLockedOutAsync(customer));
    }

    [Fact]   // criteria 5 + 7: access off = locked out + session ends (new stamp); not for yourself; on again
    public async Task SetAccess_OffAndOn_NotYourself()
    {
        await Seed();
        var marieke = await User("marieke@loopcasts.example");
        var tom = await User("tom@loopcasts.example");
        var stamp = tom.SecurityStamp;

        Assert.NotNull((await Staff.SetAccessAsync(marieke.Id, false, Actor(marieke))).Error);
        Assert.Null((await Staff.SetAccessAsync(tom.Id, false, Actor(marieke))).Error);
        Assert.True(await Users.IsLockedOutAsync(tom));
        Assert.NotEqual(stamp, tom.SecurityStamp);
        Assert.True((await Staff.ListAsync()).Single(p => p.User.Id == tom.Id).AccessOff);

        Assert.Null((await Staff.SetAccessAsync(tom.Id, true, Actor(marieke))).Error);
        Assert.False(await Users.IsLockedOutAsync(tom));
        Assert.Equal([StaffService.IT], await Users.GetRolesAsync(tom));   // departments kept
    }

    [Fact]   // a new setup link only for a staff login that has no password yet
    public async Task SetupLink_OnlyWithoutPassword()
    {
        await Seed();
        var lotte = await User("lotte@loopcasts.example");

        Assert.NotNull((await Staff.SetupCodeAsync(lotte.Id, As())).SetupCode);
        await Users.AddPasswordAsync(lotte, "A-strong-pass-1!");
        Assert.NotNull((await Staff.SetupCodeAsync(lotte.Id, As())).Error);
    }

    // #141: a SeedAdmins login of a handbook person (same mailbox name at a loopcasts domain) IS that person.
    private static IConfiguration SeedAdmins(params string[] emails) => new ConfigurationBuilder().AddInMemoryCollection(
        emails.SelectMany((e, i) => new[] { new KeyValuePair<string, string?>($"SeedAdmins:{i}:Email", e),
            new KeyValuePair<string, string?>($"SeedAdmins:{i}:Password", "A-strong-pass-1!") })).Build();

    private Task Seed(IConfiguration config) => AdminSeeder.SeedAsync(_sp, config, NullLogger.Instance);

    [Fact]   // #141 criteria 1 + 3: one login per handbook person, only Marieke is Admin
    public async Task Seed_HandbookPeopleInSeedAdmins_OneLoginEachInOwnDepartment()
    {
        await Seed(SeedAdmins("marieke@loopcasts.test", "lotte@loopcasts.test"));

        var people = await Staff.ListAsync();
        Assert.Equal(5, people.Count);
        Assert.Single(people, p => p.Name == "Marieke De Smet");
        var lotte = Assert.Single(people, p => p.Name == "Lotte Janssens");
        Assert.Equal("lotte@loopcasts.test", lotte.User.Email);   // the login that has a password survives
        Assert.Equal([StaffService.Support], lotte.Roles);
        var admin = Assert.Single(people, p => p.Roles.Contains(StaffService.Admin));
        Assert.Equal("marieke@loopcasts.test", admin.User.Email);
        Assert.Null(await Users.FindByEmailAsync("lotte@loopcasts.example"));
    }

    [Fact]   // #141 criterion 2: an existing duplicate (the old seeding) is merged without losing its history
    public async Task Seed_ExistingDuplicate_MergedWithHistory()
    {
        await Seed();   // handbook team, as on live since #90
        var old = await User("lotte@loopcasts.example");
        var dup = new IdentityUser { UserName = "lotte@loopcasts.test", Email = "lotte@loopcasts.test", EmailConfirmed = true };
        await Users.CreateAsync(dup, "A-strong-pass-1!");
        await Users.AddToRoleAsync(dup, StaffService.Admin);   // what AdminSeeder did before #141
        await MemberService.SetClaimAsync(Users, old, StaffService.LastLoginClaim, "2026-12-08T10:00:00.0000000Z");
        await MemberService.SetClaimAsync(Users, dup, StaffService.LastLoginClaim, "2026-12-01T10:00:00.0000000Z");
        var db = _sp.GetRequiredService<AppDbContext>();
        db.Proposals.Add(new() { Type = "ticket.reply", Target = "1", DecidedBy = old.Email, Department = StaffService.Support });
        db.StaffChanges.Add(new() { Kind = "onboard", UserId = old.Id, Email = old.Email!, By = old.Email! });
        db.SentNewsletters.Add(new() { Subject = "s", SentBy = old.Email! });
        await db.SaveChangesAsync();
        var entries = db.AuditEntries.Count();

        await Seed(SeedAdmins("lotte@loopcasts.test"));
        db.ChangeTracker.Clear();   // ExecuteUpdate bypasses the tracked rows of this shared test context

        Assert.Null(await Users.FindByEmailAsync("lotte@loopcasts.example"));
        Assert.Equal([StaffService.Support], (await Users.GetRolesAsync(dup)).Order());
        Assert.Equal("Lotte Janssens", await CustomerData.NameAsync(db, "lotte@loopcasts.test"));
        Assert.StartsWith("2026-12-08", (await Users.GetClaimsAsync(dup)).Single(c => c.Type == StaffService.LastLoginClaim).Value);
        Assert.Equal("lotte@loopcasts.test", db.Proposals.Single().DecidedBy);
        var change = db.StaffChanges.Single();
        Assert.Equal((dup.Id, "lotte@loopcasts.test", "lotte@loopcasts.test"), (change.UserId, change.Email, change.By));
        Assert.Equal("lotte@loopcasts.test", db.SentNewsletters.Single().SentBy);
        Assert.Equal(entries + 1, db.AuditEntries.Count());   // nothing removed, one staff.merged added
        Assert.Contains("lotte@loopcasts.example", db.AuditEntries.Single(a => a.Action == "staff.merged").Target);
    }

    [Fact]   // #141 criterion 4: seeding again creates and merges nothing
    public async Task Seed_Twice_ChangesNothing()
    {
        var config = SeedAdmins("marieke@loopcasts.test", "lotte@loopcasts.test");
        await Seed(config);
        var db = _sp.GetRequiredService<AppDbContext>();
        var (users, entries) = (db.Users.Count(), db.AuditEntries.Count());

        await Seed(config);

        Assert.Equal((users, entries), (db.Users.Count(), db.AuditEntries.Count()));
    }

    [Fact]   // #141 criterion 3: a seeded login that is no handbook person stays Admin (the live admin never locked out)
    public async Task Seed_OtherSeedAdmin_StaysAdmin()
    {
        await Seed(SeedAdmins("owner@example.com", "boss@loopcasts.test", "lotte@gmail.example"));

        Assert.True(await Users.IsInRoleAsync(await User("owner@example.com"), StaffService.Admin));
        Assert.True(await Users.IsInRoleAsync(await User("boss@loopcasts.test"), StaffService.Admin));
        Assert.True(await Users.IsInRoleAsync(await User("lotte@gmail.example"), StaffService.Admin));   // not a loopcasts domain
        Assert.NotNull(await Users.FindByEmailAsync("lotte@loopcasts.example"));
    }

    [Fact]   // #141: a later change by an Admin sticks (only creation and the merge set the handbook department)
    public async Task Seed_DepartmentChangedLater_Kept()
    {
        var config = SeedAdmins("marieke@loopcasts.test", "lotte@loopcasts.test");
        await Seed(config);
        var lotte = await User("lotte@loopcasts.test");
        await Users.AddToRoleAsync(lotte, StaffService.Finance);

        await Seed(config);

        Assert.Equal([StaffService.Finance, StaffService.Support], (await Users.GetRolesAsync(lotte)).Order());
    }

    private async Task<IdentityUser> SeededTwin(string email, params string[] roles)
    {
        var user = new IdentityUser { UserName = email, Email = email, EmailConfirmed = true };
        await Users.CreateAsync(user, "A-strong-pass-1!");
        await Users.AddToRolesAsync(user, roles);
        return user;
    }

    private async Task SwitchOff(IdentityUser user)
    {
        await Users.SetLockoutEnabledAsync(user, true);
        await Users.SetLockoutEndDateAsync(user, DateTimeOffset.MaxValue);
    }

    [Fact]   // #141 review: an offboarded handbook login switches its seeded twin off too (a leaver doesn't come back)
    public async Task Seed_OffboardedTwin_SeededLoginSwitchedOff()
    {
        await Seed();
        var old = await User("tom@loopcasts.example");
        await Users.RemoveFromRoleAsync(old, StaffService.IT);
        await SwitchOff(old);
        var tom = await SeededTwin("tom@loopcasts.test", StaffService.Admin);

        await Seed(SeedAdmins("tom@loopcasts.test"));

        Assert.DoesNotContain(await Users.GetRolesAsync(tom), StaffService.Roles.Contains);
        Assert.True(await Users.IsLockedOutAsync(tom));
    }

    [Fact]   // #141 review: the configured admin login is never locked out, even when its handbook twin was switched off
    public async Task Seed_HandbookAdminTwinSwitchedOff_SeededAdminStaysOn()
    {
        await Seed();
        await SwitchOff(await User("marieke@loopcasts.example"));
        var marieke = await SeededTwin("marieke@loopcasts.admin", StaffService.Admin);

        await Seed(SeedAdmins("marieke@loopcasts.admin"));

        Assert.False(await Users.IsLockedOutAsync(marieke));
        Assert.True(await Users.IsInRoleAsync(marieke, StaffService.Admin));
        Assert.Null(await Users.FindByEmailAsync("marieke@loopcasts.example"));
    }

    [Fact]   // #141 review: a seeded login keeps Admin when it is the only active Admin left
    public async Task Seed_OnlyActiveAdmin_KeepsAdmin()
    {
        await Seed();
        await SwitchOff(await User("marieke@loopcasts.example"));
        var lotte = await SeededTwin("lotte@loopcasts.test", StaffService.Admin);

        await Seed(SeedAdmins("lotte@loopcasts.test"));

        Assert.Equal([StaffService.Admin, StaffService.Support], (await Users.GetRolesAsync(lotte)).Order());
    }
}
