using LoopCastsWeb.Api;
using LoopCastsWeb.Data;
using LoopCastsWeb.Services;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.UI.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);

// Add services to the container.
builder.Services.AddRazorPages(options =>
{
    // #90: every page in /Admin gets the roles from ONE map (StaffService.PageDepartments): Admin + its departments.
    // Not in the map = Admin only. Checked on the server for every request; hiding links is only convenience.
    options.Conventions.AddFolderApplicationModelConvention("/Admin", page => page.Filters.Add(
        new Microsoft.AspNetCore.Mvc.Authorization.AuthorizeFilter(new Microsoft.AspNetCore.Authorization.AuthorizationPolicyBuilder()
            .RequireRole(StaffService.RolesFor(page.ViewEnginePath)).Build())));
    // Only admins may open the old sign-up page (#167: our own RegisterModel sends them to People › Invite; Identity
    // UI's model had [AllowAnonymous], which beat this line). Tested through the real app: RegisterPageTests.
    options.Conventions.AuthorizeAreaPage("Identity", "/Account/Register", "AdminOnly");
});
builder.Services.AddDbContext<AppDbContext>
(
    options => options.UseSqlite(builder.Configuration.GetConnectionString("Default"))
);
// Login system: personal accounts + roles, stored in our own database (AspNet* tables)
builder.Services.AddDefaultIdentity<IdentityUser>(options => options.SignIn.RequireConfirmedAccount = false)
    .AddRoles<IdentityRole>()
    .AddEntityFrameworkStores<AppDbContext>()
    .AddSignInManager<LoopCastsSignInManager>();   // #101: 5 wrong passwords lock a login for 5 minutes (audit-logged)
builder.Services.ConfigureApplicationCookie(LoginCookie.Apply);   // #66: log out after 1 hour without activity
// #90: open sessions re-read their roles every minute, and end within a minute when an Admin switches access off
builder.Services.Configure<SecurityStampValidatorOptions>(o => o.ValidationInterval = TimeSpan.FromMinutes(1));
builder.Services.AddScoped<StaffService>();
builder.Services.AddScoped<Approvals>();   // #91: agents propose, the right department approves (ADR 0006)
builder.Services.AddScoped<Dashboard>();   // #92: the numbers on Admin › Dashboard
builder.Services.AddScoped<CustomerRemoval>();   // #94: disable / enable / erase a customer
builder.Services.AddScoped<StaffChanges>();     // #95: offboard / onboard an employee, with a report
builder.Services.AddScoped<Tickets>();          // #96: support tickets (contact form, Admin › Tickets, /My)
builder.Services.AddScoped<Office>();           // #105: the live 3D office (one JSON)
builder.Services.AddScoped<Finance>();          // #97: Stripe sync, reconciliation, income per month
builder.Services.AddScoped<Newsletter>();       // #87: subscribe, confirm, unsubscribe, send (n8n mails)
builder.Services.AddHostedService<FinanceSyncService>();
// #96: the public contact form may send 5 messages per 10 minutes per IP address; reading the page is never limited
builder.Services.AddRateLimiter(o =>
{
    o.AddPolicy(Tickets.RateLimit, Tickets.ContactLimit);
    o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    o.OnRejected = (context, token) => new ValueTask(context.HttpContext.Response.WriteAsync(
        "Too many requests from your network. Please try again in 10 minutes.", token));
});
builder.Services.AddAuthorization(options =>
    options.AddPolicy("AdminOnly", policy => policy.RequireRole(AdminSeeder.AdminRole)));

builder.Services.AddScoped<MemberService>();
builder.Services.AddScoped<PaymentService>();
builder.Services.AddScoped<TeamSeats>();   // one instance per request, like the DbContext
// Stripe REST API. The key comes from user-secrets (Stripe:SecretKey); without a key /Pay stays a mock.
builder.Services.AddHttpClient<StripeService>(client =>
{
    client.BaseAddress = new Uri("https://api.stripe.com/v1/");
    if (builder.Configuration["Stripe:SecretKey"] is { Length: > 0 } key)
        client.DefaultRequestHeaders.Authorization = new("Bearer", key);
});
// EU VIES register for VAT numbers (#33). Vies:BaseUrl = test service in Development, the real one in Production.
// Short timeout: the customer is waiting on the order form; no answer → 21% + "not verified", never 0%.
builder.Services.AddHttpClient<ViesClient>(client =>
{
    client.BaseAddress = new Uri(builder.Configuration["Vies:BaseUrl"]!);
    client.Timeout = TimeSpan.FromSeconds(5);
});
// n8n webhook for the invoice e-mail (N8n:WebhookUrl)
builder.Services.AddHttpClient<N8nNotifier>(client => client.Timeout = TimeSpan.FromSeconds(10));
// #106: the repo and board for the Coder agent (GitHub:Repo in appsettings; GitHub:Token only as a secret)
builder.Services.AddHttpClient<GitHub>(client =>
{
    client.BaseAddress = new Uri("https://api.github.com/");
    client.Timeout = TimeSpan.FromSeconds(15);
});
// Login e-mails ("Forgot password?") go straight over SMTP (Smtp:*), so they work without n8n (#27)
builder.Services.AddHttpContextAccessor();
builder.Services.AddTransient<IEmailSender, LoginEmailSender>();
builder.Services.AddHostedService<ExpireAccountsService>();   // nightly: switch off expired accounts
// #104: in-app agents (ADR 0006). The runner is ONE object (it knows which agent is running) and its own background loop.
builder.Services.AddSingleton<LoopCastsWeb.Services.Agents.AgentRunner>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<LoopCastsWeb.Services.Agents.AgentRunner>());
builder.Services.AddSingleton<Simulation>();   // #147: off until an Admin starts it
builder.Services.AddHostedService(sp => sp.GetRequiredService<Simulation>());
builder.Services.AddScoped<LoopCastsWeb.Services.Agents.McpReader>();
// Optional AI polish of agent texts (Anthropic:ApiKey in secrets; none = template text). Short timeout: agents don't wait long.
builder.Services.AddHttpClient<LoopCastsWeb.Services.Agents.TextPolish>(client => client.Timeout = TimeSpan.FromSeconds(20));
// MCP server (#84, #93): outside AI clients, each key with its own tools (Api/McpScopes.cs). Stateless HTTP.
builder.Services.AddLoopCastsMcp();

var app = builder.Build();

// On startup: apply pending migrations, then import the old course catalogue (only if the table is empty).
using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
    var logger = scope.ServiceProvider.GetRequiredService<ILogger<Program>>();
    // SQLite creates the file but not its folder. On Azure the db lives in /home/data (survives restarts and deploys).
    var dbFile = new SqliteConnectionStringBuilder(app.Configuration.GetConnectionString("Default")).DataSource;
    Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(dbFile))!);
    await db.Database.MigrateAsync();

    var csvPath = Path.Combine(app.Environment.ContentRootPath, "Data", "Seed", "course-catalogue.csv");
    await CourseCsvImporter.SeedAsync(db, csvPath, logger);
    await AdminSeeder.SeedAsync(scope.ServiceProvider, app.Configuration, logger);
    if (await StaffService.UnlockedWithoutRoleAsync(db, DateTimeOffset.UtcNow) is > 0 and var roleless)   // #167: a count only
        logger.LogWarning("{Count} login(s) can sign in without any role (the old open sign-up page made such logins)", roleless);
    await McpScopes.RecordKeysAsync(db, app.Configuration);   // #101: MCP key ages (fingerprints only)
    try { await CourseCatalogue.RetireEmptyTestCourseAsync(db); }   // #148: once on live, audited; never stops the start
    catch (Exception ex) { logger.LogWarning(ex, "Could not retire the empty test course (#148)"); }
    // #159 (ADR 0008): ADR 0006 proposals still waiting leave the inbox once (audited): the agents do that work now
    if (await scope.ServiceProvider.GetRequiredService<Approvals>().RetireAsync() is > 0 and var retired)
        logger.LogInformation("{Count} waiting proposal(s) of ADR 0006 retired: the agents do this work themselves now (#159)", retired);
    if (await Cases.OpenForOldTicketsAsync(db) is > 0 and var opened)
        logger.LogInformation("{Count} waiting ticket(s) from before the work board got a case (#159)", opened);

    // #60: outside Development no key means /Pay refuses payments (no mock). Say so once; never log the key itself.
    if (!app.Environment.IsDevelopment() && string.IsNullOrEmpty(app.Configuration["Stripe:SecretKey"]))
        logger.LogWarning("Stripe:SecretKey is not set: online payment is off, orders stay unpaid until marked paid by an admin.");
}

// Configure the HTTP request pipeline.
if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error");
    // The default HSTS value is 30 days. You may want to change this for production scenarios, see https://aka.ms/aspnetcore-hsts.
    app.UseHsts();
}

app.UseHttpsRedirection();

// #212: an empty error status on a page (a wrong link, a course that is gone) shows a LoopCasts page instead of a
// blank one; the status code stays (404 stays 404). JSON clients (/api, /mcp, /webhooks) and files keep their own answers.
app.UseWhen(context => !context.Request.Path.StartsWithSegments("/api") && !context.Request.Path.StartsWithSegments("/mcp")
        && !context.Request.Path.StartsWithSegments("/webhooks")
        && !Path.HasExtension(context.Request.Path.Value),   // a missing file (/css/x.css, /wp-login.php) stays a bare 404
    pages => pages.UseStatusCodePagesWithReExecute("/Status/{0}"));

app.UseRouting();
app.UseRateLimiter();      // after routing: the policy sits on the Contact page (#96)

app.UseAuthentication();   // who are you? (reads the login cookie)
app.UseAuthorization();    // are you allowed? (checks the AdminOnly policy)
app.Use(async (context, next) =>   // #146: a staff member's request = "seen" (Admin › Office), at most once a minute
{
    if (StaffService.IsStaff(context.User) && context.User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value is { } id)
        try { await StaffService.SeenAsync(context.RequestServices.GetRequiredService<AppDbContext>(), id, DateTime.UtcNow); }
        catch (Exception ex) { app.Logger.LogWarning(ex, "Could not store last seen"); }   // never fails the request
    await next();
});

app.MapStaticAssets();
// Stripe calls this when a checkout session changes (endpoint set once in the Stripe dashboard). We only take the
// session id from the event; StripeService asks Stripe for the real status, so a fake call can't mark anything paid.
// Not a Razor Page: Stripe can't send an antiforgery token.
app.MapPost("/webhooks/stripe", async (HttpRequest request, StripeService stripe) =>
{
    // Stripe events are a few KB; refuse big bodies instead of reading them (a fake call could send MBs)
    if (request.ContentLength > 64 * 1024) return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
    using var reader = new StreamReader(request.Body);
    await stripe.SyncAsync(StripeService.SessionIdFromEvent(await reader.ReadToEndAsync()));
    return Results.Ok();
});

// JSON endpoints for n8n (renewal reminders), protected by the N8n:Secret header
app.MapAutomationApi();
// Read-only public data (courses, plans, FAQ) for the chat assistant
app.MapPublicApi();
// MCP server: the key (X-LoopCasts-Mcp-Key or, #198, Authorization: Bearer) decides the client's scope; no or a wrong key = 401
app.MapLoopCastsMcp();

app.MapRazorPages()
   .WithStaticAssets();

app.Run();
