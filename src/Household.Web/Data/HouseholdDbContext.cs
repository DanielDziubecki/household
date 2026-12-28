using Microsoft.EntityFrameworkCore;

namespace Household.Web.Data;

public sealed class HouseholdDbContext(DbContextOptions<HouseholdDbContext> options) : DbContext(options)
{
    public DbSet<StoredSource> Sources => Set<StoredSource>();
    public DbSet<CalendarEvent> Events => Set<CalendarEvent>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<StoredSource>().ToTable("sources", table => table.HasCheckConstraint(
            "source_has_one_representation",
            "(\"Bytes\" IS NOT NULL AND \"MediaType\" IS NOT NULL AND \"Note\" IS NULL) OR (\"Bytes\" IS NULL AND \"MediaType\" IS NULL AND \"Note\" IS NOT NULL)"));
        modelBuilder.Entity<CalendarEvent>().ToTable("events");
        modelBuilder.Entity<CalendarEvent>().HasKey(item => item.SourceId);
        modelBuilder.Entity<CalendarEvent>().HasOne<StoredSource>().WithOne().HasForeignKey<CalendarEvent>(item => item.SourceId);
        modelBuilder.Entity<CalendarEvent>().Property(item => item.Title).HasMaxLength(300);
        modelBuilder.Entity<StoredSource>().Property(source => source.Status).HasConversion<string>();
    }
}

public enum SourceStatus
{
    Pending,
    Succeeded,
    MissingKey,
    NoEligibleRoute,
    InvalidOutput,
    Uncertain,
    OpenRouterUnauthorized,
    OpenRouterInsufficientCredit,
    OpenRouterRateLimited,
    OpenRouterTimeout,
    OpenRouterConnectionFailed,
}

public sealed class StoredSource
{
    public Guid Id { get; init; }
    public byte[]? Bytes { get; init; }
    public string? MediaType { get; init; }
    public string? Note { get; init; }
    public DateTimeOffset IntakeAt { get; init; }
    public SourceStatus Status { get; internal set; }
    public string Link => $"/sources/{Id:D}";
}

public sealed record CalendarEvent(Guid SourceId, string Title, DateOnly Date, TimeOnly? Time);
