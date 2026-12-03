using LoopCastsWeb.Data;
using LoopCastsWeb.Services;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace LoopCastsWeb.Tests;

/// A real SQLite database that lives in memory: same SQL and UNIQUE indexes as loopcasts.db, gone after the test.
public static class TestDb
{
    public static AppDbContext Create() => Services().GetRequiredService<AppDbContext>();

    /// The app's services (Identity, PaymentService, ...) on an in-memory database, like Program.cs registers them.
    /// stripe / n8n / claude: fake HTTP endpoints (null = not configured, like a dev machine without user-secrets).
    /// config: extra settings, e.g. { ["N8n:WebhookUrl"] = "https://n8n.test/webhook/x" }.
    /// github (#106): fake GitHub API; GitHub stays off without config["GitHub:Repo"].
    public static ServiceProvider Services(HttpMessageHandler? stripe = null, HttpMessageHandler? n8n = null,
        Dictionary<string, string?>? config = null, HttpMessageHandler? claude = null, HttpMessageHandler? github = null)
    {
        var connection = new SqliteConnection("DataSource=:memory:");
        connection.Open();   // the in-memory db exists as long as this connection is open

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDataProtection();   // needed for password-reset tokens
        services.AddDbContext<AppDbContext>(o => o.UseSqlite(connection));
        services.AddIdentityCore<IdentityUser>()
            .AddRoles<IdentityRole>()
            .AddEntityFrameworkStores<AppDbContext>()
            .AddDefaultTokenProviders();
        services.AddScoped<MemberService>();
        services.AddScoped<PaymentService>();
        services.AddScoped<TeamSeats>();
        services.AddScoped<StaffService>();
        services.AddScoped<Office>();
        services.AddScoped<Approvals>();
        services.AddScoped<Dashboard>();
        services.AddScoped<CustomerRemoval>();
        services.AddScoped<StaffChanges>();
        services.AddScoped<Tickets>();
        services.AddScoped<Finance>();
        services.AddScoped<Newsletter>();   // #87
        services.AddSingleton<LoopCastsWeb.Services.Agents.AgentRunner>();   // #104 (not started: tests run agents themselves)
        services.AddScoped<LoopCastsWeb.Services.Agents.McpReader>();
        var polish = services.AddHttpClient<LoopCastsWeb.Services.Agents.TextPolish>();
        if (claude is not null) polish.ConfigurePrimaryHttpMessageHandler(() => claude);
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder().AddInMemoryCollection(config ?? []).Build());
        var n8nClient = services.AddHttpClient<N8nNotifier>();
        if (n8n is not null) n8nClient.ConfigurePrimaryHttpMessageHandler(() => n8n);
        var githubClient = services.AddHttpClient<GitHub>(c => c.BaseAddress = new Uri("https://api.github.com/"));
        if (github is not null) githubClient.ConfigurePrimaryHttpMessageHandler(() => github);
        var client = services.AddHttpClient<StripeService>(c =>
        {
            c.BaseAddress = new Uri("https://api.stripe.com/v1/");
            if (stripe is not null) c.DefaultRequestHeaders.Authorization = new("Bearer", "sk_test_fake");
        });
        if (stripe is not null) client.ConfigurePrimaryHttpMessageHandler(() => stripe);

        var provider = services.BuildServiceProvider();
        provider.GetRequiredService<AppDbContext>().Database.EnsureCreated();
        return provider;
    }
}
