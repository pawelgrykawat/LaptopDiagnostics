using System.Text.Json;
using LaptopDiagnostics.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;

namespace LaptopDiagnostics.Infrastructure;

public sealed class AppDbContext(DbContextOptions<AppDbContext> options)
    : IdentityDbContext<ApplicationUser, IdentityRole<Guid>, Guid>(options)
{
    public DbSet<VisualAssessment> Inspections => Set<VisualAssessment>();
    public DbSet<AuditLog> Audit => Set<AuditLog>();
    public DbSet<ValuationModel> Models => Set<ValuationModel>();
    public DbSet<ValuationRuleSet> PricingRules => Set<ValuationRuleSet>();
    public DbSet<Valuation> Valuations => Set<Valuation>();
    public DbSet<ValuationDecision> Decisions => Set<ValuationDecision>();
    public DbSet<MarketImportBatch> MarketBatches => Set<MarketImportBatch>();
    public DbSet<MarketObservation> MarketObservations => Set<MarketObservation>();
    public DbSet<AgentSession> AgentSessions => Set<AgentSession>();
    public void Record(Guid? actor, string action, Guid? target, string result = "Success") =>
        Audit.Add(new AuditLog { UserId = actor, Action = action, ObjectId = target, Result = result });
    public const string Schema = "laptopdiagnostics";
    public DbSet<Device> Devices => Set<Device>();
    public DbSet<DeviceIdentifier> Identifiers => Set<DeviceIdentifier>();
    public DbSet<DiagnosticReport> Reports => Set<DiagnosticReport>();
    public DbSet<TechnicalAssessment> Assessments => Set<TechnicalAssessment>();
    public DbSet<HardwareSnapshot> Snapshots => Set<HardwareSnapshot>();
    public DbSet<BenchmarkResult> Benchmarks => Set<BenchmarkResult>();
    public DbSet<ReportImportConflict> Conflicts => Set<ReportImportConflict>();

    protected override void OnModelCreating(ModelBuilder model)
    {
        base.OnModelCreating(model);
        model.HasDefaultSchema(Schema);
        var visual = model.Entity<VisualAssessment>().ToTable("visual_assessments");
        visual.HasKey(v => new { v.ReportId, v.Version });
        visual.HasOne<DiagnosticReport>().WithMany().HasForeignKey(v => v.ReportId).OnDelete(DeleteBehavior.Restrict);
        visual.HasOne<ApplicationUser>().WithMany().HasForeignKey(v => v.AuthorId).OnDelete(DeleteBehavior.Restrict);
        visual.Property(v => v.Items).HasColumnType("jsonb").HasConversion(
            v => JsonSerializer.Serialize(v, (JsonSerializerOptions?)null),
            v => JsonSerializer.Deserialize<VisualAssessmentItem[]>(v, (JsonSerializerOptions?)null)!)
            .Metadata.SetValueComparer(new Microsoft.EntityFrameworkCore.ChangeTracking.ValueComparer<VisualAssessmentItem[]>(
                (a, b) => a!.SequenceEqual(b!), items => items.Aggregate(0, (hash, item) => HashCode.Combine(hash, item)), items => items.ToArray()));
        var pricing = model.Entity<ValuationModel>().ToTable("valuation_models");
        pricing.HasIndex(m => new { m.Synthetic, m.Id });
        pricing.Property(m => m.Snapshot).HasColumnType("jsonb").HasConversion(
            v => JsonSerializer.Serialize(v, (JsonSerializerOptions?)null),
            s => JsonSerializer.Deserialize<ModelSnapshot>(s, (JsonSerializerOptions?)null)!);
        var rules = model.Entity<ValuationRuleSet>().ToTable("valuation_rules");
        rules.Property(r => r.Id).HasIdentityOptions(startValue: 2);
        rules.Property(r => r.Visual).HasColumnType("jsonb").HasConversion(
            v => JsonSerializer.Serialize(v, (JsonSerializerOptions?)null),
            v => JsonSerializer.Deserialize<VisualRates>(v, (JsonSerializerOptions?)null));
        rules.HasData(new ValuationRuleSet(200, 150, 250, 0.25m, new DateTimeOffset(2026, 12, 22, 0, 0, 0, TimeSpan.Zero), null) { Id = 1, Version = "1.0", Visual = null });
        var prices = model.Entity<Valuation>().ToTable("valuations");
        prices.HasOne<DiagnosticReport>().WithMany().HasForeignKey(v => v.ReportId).OnDelete(DeleteBehavior.Restrict);
        prices.HasOne<TechnicalAssessment>().WithMany().HasForeignKey(v => v.AssessmentId).OnDelete(DeleteBehavior.Restrict);
        prices.HasOne<ValuationModel>().WithMany().HasForeignKey(v => v.ModelId).OnDelete(DeleteBehavior.Restrict);
        prices.HasOne<ValuationRuleSet>().WithMany().HasForeignKey(v => v.RulesId).OnDelete(DeleteBehavior.Restrict);
        prices.Property(v => v.Result).HasColumnType("jsonb").HasConversion(
            v => JsonSerializer.Serialize(v, (JsonSerializerOptions?)null),
            s => JsonSerializer.Deserialize<Estimate>(s, (JsonSerializerOptions?)null)!);
        var decisions = model.Entity<ValuationDecision>().ToTable("valuation_decisions");
        decisions.HasOne<Valuation>().WithMany().HasForeignKey(d => d.ValuationId).OnDelete(DeleteBehavior.Restrict);
        decisions.HasOne<ApplicationUser>().WithMany().HasForeignKey(d => d.AuthorId).OnDelete(DeleteBehavior.Restrict);
        decisions.Property(d => d.Price).HasPrecision(14, 2);
        pricing.HasOne<ApplicationUser>().WithMany().HasForeignKey(v => v.AuthorId).OnDelete(DeleteBehavior.Restrict);
        prices.HasOne<ApplicationUser>().WithMany().HasForeignKey(v => v.AuthorId).OnDelete(DeleteBehavior.Restrict);
        rules.HasOne<ApplicationUser>().WithMany().HasForeignKey(v => v.AuthorId).OnDelete(DeleteBehavior.Restrict);
        var batch = model.Entity<MarketImportBatch>().ToTable("market_import_batches");
        batch.Property(b => b.Channel).HasConversion<string>();
        batch.HasOne<ApplicationUser>().WithMany().HasForeignKey(b => b.UserId).OnDelete(DeleteBehavior.Restrict);
        batch.HasMany(b => b.Observations).WithOne().HasForeignKey(o => o.BatchId).OnDelete(DeleteBehavior.Restrict);
        var observation = model.Entity<MarketObservation>().ToTable("market_observations");
        observation.Property(o => o.Price).HasPrecision(12, 2);
        observation.HasIndex(o => new { o.IsSynthetic, o.Fingerprint, o.Observed });
        observation.Property(o => o.Features).HasColumnType("jsonb").HasConversion(
            f => JsonSerializer.Serialize(f, (JsonSerializerOptions?)null),
            s => JsonSerializer.Deserialize<MarketFeatures>(s, (JsonSerializerOptions?)null)!);
        var sessions = model.Entity<AgentSession>().ToTable("agent_sessions");
        sessions.HasKey(s => s.TokenHash);
        sessions.HasOne<ApplicationUser>().WithMany().HasForeignKey(s => s.UserId);
        sessions.HasIndex(s => s.ExpiresUtc);
        model.Entity<ApplicationUser>().ToTable("users");
        model.Entity<IdentityRole<Guid>>().ToTable("roles").HasData(
            AccountRules.Role(AccountRules.Admin, 1), AccountRules.Role(AccountRules.Employee, 2));
        model.Entity<IdentityUserRole<Guid>>().ToTable("user_roles");
        model.Entity<IdentityUserClaim<Guid>>().ToTable("user_claims");
        model.Entity<IdentityRoleClaim<Guid>>().ToTable("role_claims");
        model.Entity<IdentityUserToken<Guid>>().ToTable("user_tokens");
        model.Entity<IdentityUserLogin<Guid>>().ToTable("user_logins");
        model.Entity<AuditLog>().ToTable("audit_log").HasIndex(a => a.OccurredAtUtc);
        var device = model.Entity<Device>().ToTable("devices");
        device.Property(d => d.Status).HasConversion<string>();
        device.HasMany(d => d.Identifiers).WithOne().HasForeignKey(i => i.DeviceId);

        var id = model.Entity<DeviceIdentifier>().ToTable("device_identifiers");
        id.Property(i => i.Kind).HasConversion<string>();
        id.Property(i => i.Manufacturer).HasMaxLength(256);
        id.Property(i => i.Value).HasMaxLength(256);
        id.HasIndex(i => new { i.Kind, i.Manufacturer, i.Value }).IsUnique();

        var report = model.Entity<DiagnosticReport>().ToTable("diagnostic_reports");
        report.HasKey(r => r.ReportId);
        report.HasOne<ApplicationUser>().WithMany().HasForeignKey(r => r.ImportedByUserId)
            .OnDelete(DeleteBehavior.Restrict);
        report.Property(r => r.ReportId).ValueGeneratedNever();
        report.Property(r => r.Channel).HasConversion<string>();
        report.Property(r => r.Status).HasConversion<string>();
        report.Property(r => r.ContentJson).HasColumnType("jsonb");
        report.HasOne<Device>().WithMany().HasForeignKey(r => r.DeviceId).OnDelete(DeleteBehavior.Restrict);
        report.HasIndex(r => r.ImportedAtUtc);
        report.HasOne(r => r.Snapshot).WithOne().HasForeignKey<HardwareSnapshot>(s => s.ReportId);
        report.HasMany(r => r.Benchmarks).WithOne().HasForeignKey(b => b.ReportId);

        var assessment = model.Entity<TechnicalAssessment>().ToTable("technical_assessments");
        assessment.HasOne<DiagnosticReport>().WithMany().HasForeignKey(a => a.ReportId).OnDelete(DeleteBehavior.Restrict);
        assessment.Property(a => a.Grade).HasConversion<string>();
        assessment.Property(a => a.Details).HasColumnType("jsonb").HasConversion(
            details => JsonSerializer.Serialize(details, (JsonSerializerOptions?)null),
            json => JsonSerializer.Deserialize<AssessmentDetails>(json, (JsonSerializerOptions?)null)!);
        assessment.HasIndex(a => new { a.ReportId, a.AssessedAtUtc, a.Id });

        var snapshot = model.Entity<HardwareSnapshot>().ToTable("hardware_snapshots");
        snapshot.HasKey(s => s.ReportId);
        snapshot.Property(s => s.Manufacturer).HasMaxLength(256);
        snapshot.Property(s => s.Model).HasMaxLength(256);
        snapshot.HasIndex(s => new { s.Manufacturer, s.Model });
        snapshot.HasIndex(s => s.Model);
        snapshot.Property(s => s.RamBytes).HasPrecision(20, 0);
        snapshot.Property(s => s.GraphicsJson).HasColumnType("jsonb");
        snapshot.Property(s => s.DisksJson).HasColumnType("jsonb");

        model.Entity<BenchmarkResult>().ToTable("benchmark_results");
        var conflict = model.Entity<ReportImportConflict>().ToTable("report_import_conflicts");
        conflict.Property(c => c.Channel).HasConversion<string>();
        conflict.HasOne<DiagnosticReport>().WithMany().HasForeignKey(c => c.ReportId);

        foreach (var entity in model.Model.GetEntityTypes())
            foreach (var property in entity.GetProperties())
                property.SetColumnName(JsonNamingPolicy.SnakeCaseLower.ConvertName(property.Name));
    }
}
