using System.Net;
using System.Net.Sockets;
using System.Security.Claims;
using System.Text;
using LoopCastsWeb.Services;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace LoopCastsWeb.Tests;

public class LoginEmailSenderTests
{
    private const string IdentityReset = "Please reset your password by <a href='https://shop.test/reset?code=abc'>clicking here</a>.";

    private static (LoginEmailSender Sender, HttpContext Http, ITempDataDictionaryFactory TempData) Sender(int port,
        bool loggedIn = false, string? host = "localhost", string? user = null)
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Smtp:Host"] = host,
            ["Smtp:Port"] = port.ToString(),
            ["Smtp:From"] = "LoopCasts <support@loopcasts.example>",
            ["Seller:SupportEmail"] = "support@loopcasts.example",
            ["Smtp:User"] = user,
        }).Build();
        var http = new DefaultHttpContext();
        if (loggedIn) http.User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Name, "ann")], "test"));
        var tempData = new TempDataDictionaryFactory(new NoTempDataStore());
        return (new LoginEmailSender(config, NullLogger<LoginEmailSender>.Instance,
            new HttpContextAccessor { HttpContext = http }, tempData), http, tempData);
    }

    [Fact]
    public async Task ForgotPassword_SentOverSmtp_InOurWords()
    {
        using var smtp = new FakeSmtp();

        await Sender(smtp.Port).Sender.SendEmailAsync("ann@example.com", "Reset your password", IdentityReset);

        var received = await smtp.Received;
        Assert.Contains("RCPT TO:<ann@example.com>", received);
        Assert.Contains("Subject: Choose a new LoopCasts password", received);
    }

    [Theory]
    [InlineData("Reset your password")]   // Identity UI 10 (the real one, seen in Mailpit)
    [InlineData("Reset Password")]        // older Identity versions
    public void IdentityEmail_InOurWords_KeepsTheLink(string identitySubject)
    {
        var (subject, html) = Sender(0).Sender.InOurWords(identitySubject, IdentityReset);

        Assert.Equal("Choose a new LoopCasts password", subject);
        Assert.Contains("https://shop.test/reset?code=abc", html);
        Assert.DoesNotContain("clicking here", html);
    }

    [Fact]
    public void UnknownEmail_Unchanged()
    {
        Assert.Equal(("Hello", "plain text"), Sender(0).Sender.InOurWords("Hello", "plain text"));
    }

    [Theory]
    [InlineData(true, true)]     // Change e-mail (logged in): tell the user
    [InlineData(false, false)]   // Forgot password (anonymous): no hint which addresses we know
    public async Task SmtpDown_NoException_FlagOnlyWhenLoggedIn(bool loggedIn, bool flagged)
    {
        var (sender, http, tempData) = Sender(UnusedPort(), loggedIn);

        await sender.SendEmailAsync("ann@example.com", "Reset your password", IdentityReset);   // must not throw

        Assert.Equal(flagged, tempData.GetTempData(http).ContainsKey(LoginEmailSender.NotSentKey));
    }

    [Fact]   // #147: locally (Mailpit: a local host, no login) a simulated customer's mail is caught like any other
    public async Task SimulatedAddress_Mailpit_Sent()
    {
        using var smtp = new FakeSmtp();

        await Sender(smtp.Port).Sender.SendEmailAsync("ann.peeters.1234@simulated.invalid", "Reset your password", IdentityReset);

        Assert.Contains("RCPT TO:<ann.peeters.1234@simulated.invalid>", await smtp.Received);
    }

    [Fact]   // #147: a mail service with a login (Mailtrap on live, 50 a month) is never even tried for a simulated address
    public async Task SimulatedAddress_LiveMailService_NeverTried()
    {
        var (sender, http, tempData) = Sender(UnusedPort(), loggedIn: true, user: "sandbox-user");

        await sender.SendEmailAsync("ann.peeters.1234@simulated.invalid", "Reset your password", IdentityReset);
        Assert.False(tempData.GetTempData(http).ContainsKey(LoginEmailSender.NotSentKey));   // not tried, so nothing failed

        await sender.SendEmailAsync("ann@example.com", "Reset your password", IdentityReset);
        Assert.True(tempData.GetTempData(http).ContainsKey(LoginEmailSender.NotSentKey));    // a real address is tried (and fails here)
    }

    [Fact]
    public async Task HostNotSet_NoException_Flagged()
    {
        var (sender, http, tempData) = Sender(25, loggedIn: true, host: null);

        await sender.SendEmailAsync("ann@example.com", "Hello", "plain text");

        Assert.True(tempData.GetTempData(http).ContainsKey(LoginEmailSender.NotSentKey));
    }

    private static IConfiguration Config(string? user, string? password = null) =>
        new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Smtp:Port"] = "2525",
            ["Smtp:User"] = user,
            ["Smtp:Password"] = password,
        }).Build();

    [Fact]   // #64: Mailtrap sandbox on the live site
    public void WithUser_LogsInOverTls()
    {
        using var smtp = LoginEmailSender.Client(Config("demo-user", "demo-pass"), "sandbox.smtp.mailtrap.io");

        Assert.True(smtp.EnableSsl);   // STARTTLS: the password never goes over the wire in plain text
        var login = Assert.IsType<NetworkCredential>(smtp.Credentials);
        Assert.Equal("demo-user", login.UserName);
        Assert.Equal("demo-pass", login.Password);
        Assert.Equal(2525, smtp.Port);
    }

    [Theory]   // #64: Mailpit locally needs neither
    [InlineData(null)]
    [InlineData("")]
    public void WithoutUser_NoLoginNoTls(string? user)
    {
        using var smtp = LoginEmailSender.Client(Config(user), "localhost");

        Assert.False(smtp.EnableSsl);
        Assert.Null(smtp.Credentials);
    }

    private static int UnusedPort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();   // nobody listens there now → "connection refused", like Mailpit stopped
        return port;
    }

    // #142: a login that never chose a password (invited staff, a customer who paid) gets "Set your password",
    // never "a new password"; a login with a password gets the usual mail. The page answers the same for both.
    [Theory]
    [InlineData(false, "Subject: Set your LoopCasts password")]
    [InlineData(true, "Subject: Choose a new LoopCasts password")]
    public async Task ResetLink_WordedByWhetherThereIsAPassword(bool hasPassword, string expected)
    {
        using var smtp = new FakeSmtp();
        var services = TestDb.Services();
        var users = services.GetRequiredService<UserManager<IdentityUser>>();
        var user = new IdentityUser { UserName = "new@example.com", Email = "new@example.com", EmailConfirmed = true };
        await (hasPassword ? users.CreateAsync(user, "A-strong-pass-1!") : users.CreateAsync(user));
        var (sender, http, _) = Sender(smtp.Port);
        http.RequestServices = services;

        await sender.SendEmailAsync("new@example.com", "Reset your password", IdentityReset);

        Assert.Contains(expected, await smtp.Received);
    }

    [Fact]   // #142 review: the account lookup failing never stops the mail; the usual words go out
    public async Task ResetLink_LookupFails_UsualMailStillSent()
    {
        using var smtp = new FakeSmtp();
        var services = TestDb.Services();
        Microsoft.EntityFrameworkCore.RelationalDatabaseFacadeExtensions.CloseConnection(services.GetRequiredService<LoopCastsWeb.Data.AppDbContext>().Database);   // in-memory db gone
        var (sender, http, _) = Sender(smtp.Port);
        http.RequestServices = services;

        await sender.SendEmailAsync("new@example.com", "Reset your password", IdentityReset);

        Assert.Contains("Subject: Choose a new LoopCasts password", await smtp.Received);
    }

    [Fact]   // #142: the first-password mail keeps the link and never says "forgot" or "new password"
    public void FirstPassword_InOurWords_NoForgotWording()
    {
        var (subject, html) = Sender(0).Sender.InOurWords("Reset your password", IdentityReset, firstPassword: true);

        Assert.Equal("Set your LoopCasts password", subject);
        Assert.Contains("https://shop.test/reset?code=abc", html);
        Assert.DoesNotContain("forgot", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("new password", html, StringComparison.OrdinalIgnoreCase);
    }

    private class NoTempDataStore : ITempDataProvider
    {
        public IDictionary<string, object> LoadTempData(HttpContext context) => new Dictionary<string, object>();
        public void SaveTempData(HttpContext context, IDictionary<string, object> values) { }
    }

    /// Just enough of SMTP on localhost for SmtpClient: answers every command with OK and keeps what it got.
    private sealed class FakeSmtp : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        public int Port { get; }
        public Task<string> Received { get; }

        public FakeSmtp()
        {
            _listener.Start();
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            Received = ServeOneMail();
        }

        private async Task<string> ServeOneMail()
        {
            using var client = await _listener.AcceptTcpClientAsync();
            using var stream = client.GetStream();
            using var reader = new StreamReader(stream, Encoding.ASCII);
            using var writer = new StreamWriter(stream, Encoding.ASCII) { AutoFlush = true, NewLine = "\r\n" };
            var got = new StringBuilder();
            await writer.WriteLineAsync("220 fake smtp");
            while (await reader.ReadLineAsync() is { } line)
            {
                got.AppendLine(line);
                if (line == "DATA")
                {
                    await writer.WriteLineAsync("354 go on");
                    while (await reader.ReadLineAsync() is { } data && data != ".") got.AppendLine(data);
                }
                if (line == "QUIT") { await writer.WriteLineAsync("221 bye"); break; }
                await writer.WriteLineAsync("250 ok");
            }
            return got.ToString();
        }

        public void Dispose() => _listener.Stop();
    }
}
