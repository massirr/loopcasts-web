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
            if (string.IsNullOrWhiteSpace(email) || string.IsNullOrWhiteSpace(password))
            {
                logger.LogWarning("SeedAdmins:{Key} is missing Email or Password, skipped", person.Key);
                continue;
            }

            var user = await users.FindByEmailAsync(email);
            var created = user is null;
            if (user is null)
            {
                user = new IdentityUser { UserName = email, Email = email, EmailConfirmed = true };
                var result = await users.CreateAsync(user, password);   // stored as a salted hash, not MD5
                if (!result.Succeeded)
                {
                    logger.LogWarning("Could not create admin {Email}: {Errors}", email,
                        string.Join("; ", result.Errors.Select(e => e.Description)));
                    continue;
                }
                logger.LogInformation("Created admin account {Email}", email);
            }
            else
            {
                logger.LogInformation("Admin account {Email} already exists", email);
            }

            // #141: a seeded login of a handbook person (marieke@loopcasts.test) IS that person: their handbook login
            // goes into it, and it works in their department. Only creation and the merge set the department, so a
            // later change in People sticks. The handbook Admin and any other seeded login stay Admin at every start
            // (the live admin, SeedAdmins:0, is never locked out).
            if (StaffService.HandbookPerson(email) is { } handbook)
            {
                var twin = await users.FindByEmailAsync(handbook.Email);
                if (twin is not null && twin.Id != user.Id)
                {
                    try
                    {
                        await services.GetRequiredService<StaffService>().MergeAsync(twin, user, handbook.Role);
                        logger.LogInformation("Merged the handbook login of {Name} into its seeded login", handbook.Name);
                    }
                    catch (Exception ex)   // rolled back: both logins stay, the site still starts, the next start retries
                    {
                        logger.LogWarning(ex, "Could not merge the handbook login of {Name}", handbook.Name);
                    }
                }
                else if (created)
                {
                    await users.AddToRoleAsync(user, handbook.Role);
                    await services.GetRequiredService<MemberService>().SetNameAsync(user, handbook.Name);
                }
                if (handbook.Role != AdminRole) continue;
            }

            if (!await users.IsInRoleAsync(user, AdminRole))
                await users.AddToRoleAsync(user, AdminRole);
        }
    }
}
