using LoopCastsWeb.Models;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace LoopCastsWeb.Data;

// IdentityDbContext = our DbContext + the login tables (AspNetUsers, AspNetRoles, AspNetUserRoles, ...)
public class AppDbContext : IdentityDbContext<IdentityUser>
{
    public AppDbContext(DbContextOptions<AppDbContext> options) : base(options) { }
    public DbSet<Course> Courses => Set<Course>();
    public DbSet<Order> Orders => Set<Order>();
    public DbSet<Invoice> Invoices => Set<Invoice>();
    public DbSet<Account> Accounts => Set<Account>();
    public DbSet<Video> Videos => Set<Video>();
    public DbSet<AuditEntry> AuditEntries => Set<AuditEntry>();
    public DbSet<Proposal> Proposals => Set<Proposal>();
    public DbSet<AgentRun> AgentRuns => Set<AgentRun>();             // #104
    public DbSet<AgentSetting> AgentSettings => Set<AgentSetting>();   // #104
    public DbSet<StaffChange> StaffChanges => Set<StaffChange>();     // #95
    public DbSet<RevokedMcpKey> RevokedMcpKeys => Set<RevokedMcpKey>();   // #95
    public DbSet<McpKey> McpKeys => Set<McpKey>();   // #198: keys made on Admin › Connections (SHA-256 only)
    public DbSet<Ticket> Tickets => Set<Ticket>();                       // #96
    public DbSet<StripeTransaction> StripeTransactions => Set<StripeTransaction>();   // #97
    public DbSet<NewsletterSubscriber> NewsletterSubscribers => Set<NewsletterSubscriber>();   // #87
    public DbSet<SentNewsletter> SentNewsletters => Set<SentNewsletter>();                     // #87
    public DbSet<Case> Cases => Set<Case>();                                                   // #159
    public DbSet<CaseEvent> CaseEvents => Set<CaseEvent>();                                    // #159
    public DbSet<FaqEntry> FaqEntries => Set<FaqEntry>();                                      // #164

    // #91: the audit log is append-only. Every save goes through here (SaveChanges calls SaveChangesAsync's twin).
    // ponytail: ExecuteUpdate/ExecuteDelete skip this check; nothing uses them on AuditEntries.
    public override Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        RefuseAuditChanges();
        return base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
    }

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        RefuseAuditChanges();
        return base.SaveChanges(acceptAllChangesOnSuccess);
    }

    private void RefuseAuditChanges()
    {
        if (ChangeTracker.Entries<AuditEntry>().Any(e => e.State is EntityState.Modified or EntityState.Deleted))
            throw new InvalidOperationException("The audit log is append-only: entries can't be changed or deleted.");
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);   // REQUIRED: configures the Identity tables

        modelBuilder.Entity<Course>()
            .Property(c => c.Level)
            .HasConversion<string>();
        // "Valid" / "NotVerified" in the database instead of 0 / 2: readable in a DB browser
        modelBuilder.Entity<Order>().Property(o => o.VatCheckResult).HasConversion<string>();
        modelBuilder.Entity<Invoice>().Property(i => i.VatCheckResult).HasConversion<string>();

        // The database itself refuses duplicates: no invoice number twice, max. one invoice per order
        modelBuilder.Entity<Invoice>().HasIndex(i => i.Number).IsUnique();
        modelBuilder.Entity<Invoice>().HasIndex(i => i.OrderId).IsUnique();

        // #63: lessons; one position per course, status readable as text
        modelBuilder.Entity<Video>().HasIndex(v => new { v.CourseId, v.Position }).IsUnique();
        modelBuilder.Entity<Video>().Property(v => v.Status).HasConversion<string>();

        // #91: audit log (newest first, filter by who) and proposals (pending per department)
        modelBuilder.Entity<AuditEntry>().HasIndex(a => a.At);
        modelBuilder.Entity<AuditEntry>().HasIndex(a => a.Actor);
        modelBuilder.Entity<Proposal>().Property(p => p.Status).HasConversion<string>().IsConcurrencyToken();
        modelBuilder.Entity<Proposal>().HasIndex(p => new { p.Status, p.Department });

        // #159: the work board. Stage as text; ONE open case per subject (the database refuses a second, so two sources
        // at the same moment can't both open one); a queue = stage + department.
        modelBuilder.Entity<Case>().Property(c => c.Stage).HasConversion<string>();
        modelBuilder.Entity<Case>().HasIndex(c => c.About).IsUnique().HasFilter("\"Stage\" <> 'Done'");
        modelBuilder.Entity<Case>().HasIndex(c => new { c.Stage, c.Department });
        modelBuilder.Entity<CaseEvent>().HasIndex(e => new { e.CaseId, e.At });
        modelBuilder.Entity<CaseEvent>().HasIndex(e => e.At);

        // #104: agent runs (history per agent, newest first) and the few settings people change
        modelBuilder.Entity<AgentRun>().Property(r => r.Status).HasConversion<string>();
        modelBuilder.Entity<AgentRun>().HasIndex(r => new { r.Agent, r.StartedAt });
        modelBuilder.Entity<AgentSetting>().HasKey(s => s.Agent);

        // #95: joiners and leavers (newest first), their steps as text, revoked MCP keys looked up by fingerprint
        modelBuilder.Entity<StaffChange>().HasIndex(c => c.At);
        modelBuilder.Entity<StaffChangeStep>().Property(s => s.Status).HasConversion<string>();
        modelBuilder.Entity<RevokedMcpKey>().HasIndex(k => k.Fingerprint).IsUnique();
        modelBuilder.Entity<McpKey>().HasIndex(k => k.Fingerprint).IsUnique();
        modelBuilder.Entity<Ticket>().Property(t => t.Status).HasConversion<string>();
        modelBuilder.Entity<Ticket>().HasIndex(t => t.Email);
        modelBuilder.Entity<Ticket>().HasIndex(t => new { t.Status, t.WaitingSince });
        modelBuilder.Entity<StripeTransaction>().HasIndex(t => t.StripeId).IsUnique();   // a sync twice stores nothing twice
        modelBuilder.Entity<NewsletterSubscriber>().HasIndex(s => s.Email).IsUnique();   // #87: one entry per address
        modelBuilder.Entity<NewsletterSubscriber>().HasIndex(s => s.Token).IsUnique();
        modelBuilder.Entity<SentNewsletter>().HasIndex(n => n.SentAt);
        modelBuilder.Entity<FaqEntry>().Property(f => f.Question).HasMaxLength(FaqEntry.QuestionMax);
        modelBuilder.Entity<FaqEntry>().Property(f => f.Answer).HasMaxLength(FaqEntry.AnswerMax);
    }
}
