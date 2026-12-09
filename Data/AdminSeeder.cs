using LoopCastsWeb.Services;
using Microsoft.AspNetCore.Identity;

namespace LoopCastsWeb.Data;

/// <summary>
/// Creates the "Admin" role and one personal admin account per person listed under "SeedAdmins"
/// in configuration. The passwords come from user-secrets (dev) or environment variables (server),
/// NEVER from code or appsettings.json — the lesson from login.php's hardcoded password.
/// </summary>
public static class AdminSeeder
{
    public const string AdminRole = "Admin";

    public static async Task SeedAsync(IServiceProvider services, IConfiguration config, ILogger logger)
    {
        var roles = services.GetRequiredService<RoleManager<IdentityRole>>();
        var users = services.GetRequiredService<UserManager<IdentityUser>>();

        if (!await roles.RoleExistsAsync(AdminRole))
            await roles.CreateAsync(new IdentityRole(AdminRole));

        // #90: the department roles + the handbook team, ONCE (the first start that has no Support role yet).
        // So an employee Marieke removes later (Tom, the demo leaver) doesn't come back at the next restart.
        // No passwords: each person gets a set-password link from Admin › People.
        if (!await roles.RoleExistsAsync(StaffService.Support))
        {
            foreach (var role in StaffService.Roles.Where(r => r != AdminRole))
                await roles.CreateAsync(new IdentityRole(role));
            var staff = services.GetRequiredService<StaffService>();
            foreach (var (name, email, role) in StaffService.Team)
                if ((await staff.InviteAsync(name, email, [role], "seed")).Error is { } error)
                    logger.LogWarning("Staff {Email} not seeded: {Error}", email, error);
            logger.LogInformation("Seeded the department roles and {Count} staff logins (no passwords)", StaffService.Team.Length);
        }

        // #157: older logins of a handbook person merged into one, at <firstname>@loopcasts.admin (before the
        // SeedAdmins below, so they find the login at its new address and never make a second one)
        await services.GetRequiredService<StaffService>().TidyTeamAsync(logger);

        var people = config.GetSection("SeedAdmins").GetChildren().ToList();
        if (people.Count == 0)
        {
            logger.LogWarning("No 'SeedAdmins' found in configuration (user-secrets). No admin accounts created. " +
                              "Run 'dotnet user-secrets list' inside the project folder to check.");
            return;
        }
        logger.LogInformation("Found {Count} SeedAdmins entries in configuration", people.Count);

        foreach (var person in people)
        {
            var email = person["Email"];
            var password = person["Password"];
            if (string.IsNullOrWhiteSpace(email))
            {
                logger.LogWarning("SeedAdmins:{Key} has no Email, skipped", person.Key);
                continue;
            }
            // #141/#157: a handbook person's login is always their team address (marieke@loopcasts.test = Marieke)
            var handbook = StaffService.HandbookPerson(email);
            if (handbook is { } h) email = h.Email;

            var user = await users.FindByEmailAsync(email);
            if (user is null)
            {
                // #157: a password is only needed to CREATE a login (live sets only the e-mail of an existing one)
                if (string.IsNullOrWhiteSpace(password))
                {
                    logger.LogWarning("SeedAdmins:{Key}: no login {Email} yet and no Password to create it, skipped", person.Key, email);
                    continue;
                }
                user = new IdentityUser { UserName = email, Email = email, EmailConfirmed = true };
                var result = await users.CreateAsync(user, password);   // stored as a salted hash, not MD5
                if (!result.Succeeded)
                {
                    logger.LogWarning("Could not create admin {Email}: {Errors}", email,
                        string.Join("; ", result.Errors.Select(e => e.Description)));
                    continue;
                }
                logger.LogInformation("Created admin account {Email}", email);
                if (handbook is { } created)   // only creation sets the department, so a later change in People sticks
                {
                    await users.AddToRoleAsync(user, created.Role);
                    await services.GetRequiredService<MemberService>().SetNameAsync(user, created.Name);
                }
            }
            else if (!string.IsNullOrWhiteSpace(password) && !await users.HasPasswordAsync(user))
            {
                var added = await users.AddPasswordAsync(user, password);   // the handbook team is seeded without passwords (#90)
                if (added.Succeeded) logger.LogInformation("Set the configured password of {Email} (it had none)", email);
                else logger.LogWarning("Could not set the configured password of {Email}: {Errors}", email,
                    string.Join("; ", added.Errors.Select(e => e.Code)));   // codes only, never the password
            }

            // The handbook Admin and any other seeded login stay Admin at every start (the live admin, SeedAdmins:0, is
            // never locked out); another handbook person works in their own department, never as Admin.
            if (handbook is { Role: not AdminRole }) continue;
            if (!await users.IsInRoleAsync(user, AdminRole))
                await users.AddToRoleAsync(user, AdminRole);
        }
    }
}
