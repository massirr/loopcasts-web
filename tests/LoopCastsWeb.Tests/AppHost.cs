using System.Text.RegularExpressions;
using LoopCastsWeb.Data;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;

namespace LoopCastsWeb.Tests;

/// #167: the REAL app (Program.cs: pipeline, conventions, auth) in memory, on its own SQLite file, without the
/// background services. For tests that must see what a browser sees (status codes, redirects), not only a service.
public sealed class AppHost : WebApplicationFactory<Program>
{
    private readonly string _db = Path.Combine(Path.GetTempPath(), $"loopcasts-test-{Guid.NewGuid():N}.db");
    public Dictionary<string, string?> Settings { get; } = new();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");   // not Development: no user-secrets, no mock payment
        builder.UseSetting("ConnectionStrings:Default", $"Data Source={_db}");
        foreach (var (key, value) in Settings) builder.UseSetting(key, value);
        builder.ConfigureServices(s => s.RemoveAll<IHostedService>());   // agents, simulation, syncs stay off
    }

    public HttpClient Browser() => CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

    /// A login with this role (null = none), password known to the test only.
    public async Task<string> UserAsync(string email, string? role)
    {
        using var scope = Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<IdentityUser>>();
        var roles = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole>>();
        const string password = "Test-password-1";
        var user = new IdentityUser { UserName = email, Email = email, EmailConfirmed = true };
        Assert.True((await users.CreateAsync(user, password)).Succeeded);
        if (role is not null)
        {
            if (!await roles.RoleExistsAsync(role)) await roles.CreateAsync(new IdentityRole(role));
            await users.AddToRoleAsync(user, role);
        }
        return password;
    }

    /// Logs the client in through the real login form (antiforgery token included).
    public static async Task LogInAsync(HttpClient client, string email, string password)
    {
        var form = await client.GetStringAsync("/Identity/Account/Login");
        var token = Regex.Match(form, "name=\"__RequestVerificationToken\" type=\"hidden\" value=\"([^\"]+)\"").Groups[1].Value;
        var post = await client.PostAsync("/Identity/Account/Login", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["Input.Email"] = email, ["Input.Password"] = password, ["__RequestVerificationToken"] = token,
        }));
        Assert.Equal(System.Net.HttpStatusCode.Redirect, post.StatusCode);
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        foreach (var f in new[] { _db, _db + "-shm", _db + "-wal" }) File.Delete(f);
    }
}
