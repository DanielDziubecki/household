using Household.Web.Ask;
using Household.Web.Auth;
using Household.Web.Extraction;
using Household.Web.Mail;
using Household.Web.Push;
using Microsoft.AspNetCore.DataProtection.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace Household.Web.Data;

public sealed class HouseholdDbContext(DbContextOptions<HouseholdDbContext> options, IHttpContextAccessor? request = null) : DbContext(options), IDataProtectionKeyContext
{
    internal const string LegacyOwnerKey = "legacy-owner";
    private VerifiedAccount? Account => HouseholdAuth.RequestAccount(request?.HttpContext);
    internal string? AccountKey => Account?.Key;
    internal bool IsOwner => Account?.IsOwner == true;

    public DbSet<StoredSource> Sources => Set<StoredSource>();
    /// <summary>The visible items this account may share, unshare or delete: its own, never another person's shared ones.</summary>
    public IQueryable<StoredSource> OwnedSources => Sources.Where(source =>
        source.OwnerKey == AccountKey || (IsOwner && source.OwnerKey == LegacyOwnerKey));
    public DbSet<CalendarEvent> Events => Set<CalendarEvent>();
    public DbSet<ItemFacts> Items => Set<ItemFacts>();
    public DbSet<Payment> Payments => Set<Payment>();
    public DbSet<StoredTypeSuggestion> TypeSuggestions => Set<StoredTypeSuggestion>();
    public DbSet<ApprovedType> ApprovedTypes => Set<ApprovedType>();
    public DbSet<PushSubscription> PushSubscriptions => Set<PushSubscription>();
    public DbSet<ReminderClaim> ReminderClaims => Set<ReminderClaim>();
    public DbSet<DataProtectionKey> DataProtectionKeys => Set<DataProtectionKey>();
    public DbSet<StoredMailboxConnection> MailboxConnections => Set<StoredMailboxConnection>();
    public DbSet<GmailProofCheck> GmailProofChecks => Set<GmailProofCheck>();
    public DbSet<AskUsageClaim> AskUsage => Set<AskUsageClaim>();
    public DbSet<AskSearchChunk> AskSearchChunks => Set<AskSearchChunk>();
    public DbSet<AskFileText> AskFileTexts => Set<AskFileText>();
    internal DbSet<AskFileReplacedValue> AskFileReplacedValues => Set<AskFileReplacedValue>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<StoredSource>().ToTable("sources", table => table.HasCheckConstraint(
            "source_has_one_representation",
            "(\"Bytes\" IS NOT NULL AND \"MediaType\" IS NOT NULL AND \"Note\" IS NULL) OR (\"Bytes\" IS NULL AND \"MediaType\" IS NULL AND \"Note\" IS NOT NULL)"));
        modelBuilder.Entity<CalendarEvent>().ToTable("events");
        modelBuilder.Entity<CalendarEvent>().HasOne<StoredSource>().WithMany().HasForeignKey(item => item.SourceId);
        modelBuilder.Entity<CalendarEvent>().Property(item => item.Title).HasMaxLength(300);
        modelBuilder.Entity<StoredSource>().Property(source => source.Status).HasConversion<string>();
        modelBuilder.Entity<StoredSource>().Property(source => source.PageOutcome).HasConversion<string>();
        modelBuilder.Entity<SavedAnswerCitation>().ToTable("saved_answer_citations").HasKey(citation => new { citation.SourceId, citation.Position });
        modelBuilder.Entity<StoredSource>().HasMany(source => source.SavedAnswerCitations).WithOne().HasForeignKey(citation => citation.SourceId);
        modelBuilder.Entity<SavedAnswerCitation>().Property(citation => citation.Field).HasConversion<string>();
        modelBuilder.Entity<ItemFacts>().ToTable("item_facts").HasKey(item => item.SourceId);
        modelBuilder.Entity<ItemFacts>().HasOne<StoredSource>().WithOne().HasForeignKey<ItemFacts>(item => item.SourceId);
        modelBuilder.Entity<ItemFacts>().Property(item => item.OtherFactsJson).HasColumnType("jsonb");
        modelBuilder.Entity<Payment>().ToTable("payments");
        modelBuilder.Entity<Payment>().HasOne<StoredSource>().WithMany().HasForeignKey(item => item.SourceId);
        modelBuilder.Entity<Payment>().Property(item => item.Title).HasMaxLength(300);
        modelBuilder.Entity<Payment>().Property(item => item.IsPaid).HasDefaultValue(false);
        modelBuilder.Entity<StoredTypeSuggestion>().ToTable("type_suggestions").HasKey(suggestion => suggestion.SourceId);
        modelBuilder.Entity<StoredTypeSuggestion>().HasOne<ItemFacts>().WithOne().HasForeignKey<StoredTypeSuggestion>(suggestion => suggestion.SourceId);
        modelBuilder.Entity<ApprovedType>().ToTable("approved_types").HasKey(type => type.NameKey);
        modelBuilder.Entity<ApprovedType>().Property(type => type.NameKey).HasMaxLength(TypeCatalog.MaxNameLength);
        modelBuilder.Entity<ApprovedType>().Property(type => type.Name).HasMaxLength(TypeCatalog.MaxNameLength);
        modelBuilder.Entity<ApprovedType>().Property(type => type.Description).HasMaxLength(TypeCatalog.MaxDescriptionLength);
        modelBuilder.Entity<DataProtectionKey>().ToTable("data_protection_keys");
        // Accounts have no table of their own: AccountKey is the same key as in sources.OwnerKey.
        modelBuilder.Entity<PushSubscription>().ToTable("push_subscriptions").HasKey(subscription => subscription.Endpoint);
        modelBuilder.Entity<PushSubscription>().Property(subscription => subscription.Endpoint).HasMaxLength(PushSubscriptionEndpoints.MaxEndpointLength);
        // The default lets the previous app version, still running during a deploy, register a browser.
        modelBuilder.Entity<PushSubscription>().Property(subscription => subscription.RemindersEnabled).HasDefaultValue(true);
        modelBuilder.Entity<ReminderClaim>().ToTable("reminder_claims").HasKey(claim => new { claim.AccountKey, claim.SendDate });

        modelBuilder.Entity<StoredSource>().Property(source => source.OwnerKey).HasDefaultValue(LegacyOwnerKey);
        modelBuilder.Entity<StoredSource>().Property(source => source.IsShared).HasDefaultValue(false);
        // EF parameterizes context members per query; never capture a request's identity in the cached model.
        modelBuilder.Entity<StoredSource>().HasQueryFilter(source => AccountKey != null
            && (source.IsShared || source.OwnerKey == AccountKey || (IsOwner && source.OwnerKey == LegacyOwnerKey)));
        modelBuilder.Entity<CalendarEvent>().HasQueryFilter(row => Sources.Any(source => source.Id == row.SourceId));
        modelBuilder.Entity<Payment>().HasQueryFilter(row => Sources.Any(source => source.Id == row.SourceId));
        modelBuilder.Entity<ItemFacts>().HasQueryFilter(row => Sources.Any(source => source.Id == row.SourceId));
        modelBuilder.Entity<StoredTypeSuggestion>().HasQueryFilter(row => Sources.Any(source => source.Id == row.SourceId));

        modelBuilder.HasPostgresExtension("vector");
        modelBuilder.Entity<AskSearchChunk>().ToTable("ask_search_chunks").HasKey(chunk => new { chunk.SourceId, chunk.Field, chunk.Ordinal });
        modelBuilder.Entity<AskSearchChunk>().HasOne<StoredSource>().WithMany().HasForeignKey(chunk => chunk.SourceId);
        modelBuilder.Entity<AskSearchChunk>().HasQueryFilter(chunk => Sources.Any(source => source.Id == chunk.SourceId));
        modelBuilder.Entity<AskFileText>().ToTable("ask_file_texts").HasKey(file => file.SourceId);
        modelBuilder.Entity<AskFileText>().HasOne<StoredSource>().WithOne().HasForeignKey<AskFileText>(file => file.SourceId);
        modelBuilder.Entity<AskFileText>().Property(file => file.Outcome).HasConversion<string>();
        modelBuilder.Entity<AskFileText>().HasQueryFilter(file => Sources.Any(source => source.Id == file.SourceId));
        modelBuilder.Entity<AskFileReplacedValue>().ToTable("ask_file_replaced_values").HasKey(value => new { value.SourceId, value.Kind, value.Text, value.Qualifier });
        modelBuilder.Entity<AskFileReplacedValue>().HasOne<StoredSource>().WithMany().HasForeignKey(value => value.SourceId);
        modelBuilder.Entity<AskFileReplacedValue>().HasQueryFilter(value => Sources.Any(source => source.Id == value.SourceId));
        modelBuilder.Entity<AskUsageClaim>().ToTable("ask_usage").HasIndex(claim => new { claim.Operation, claim.Day });
        modelBuilder.Entity<StoredMailboxConnection>().ToTable("mailbox_connections");
        modelBuilder.Entity<StoredMailboxConnection>().Property(connection => connection.Owner).HasMaxLength(255);
        modelBuilder.Entity<StoredMailboxConnection>().Property(connection => connection.Purpose).HasMaxLength(40);
        modelBuilder.Entity<StoredMailboxConnection>().HasIndex(connection => new { connection.Owner, connection.Purpose }).IsUnique();
        modelBuilder.Entity<GmailProofCheck>().ToTable("gmail_proof_checks").HasKey(check => check.ConnectionId);
        modelBuilder.Entity<GmailProofCheck>().HasOne<StoredMailboxConnection>().WithOne().HasForeignKey<GmailProofCheck>(check => check.ConnectionId);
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

public enum PageOutcome
{
    Pending,
    Read,
    Failed,
}

public sealed class StoredSource
{
    public Guid Id { get; init; }
    public byte[]? Bytes { get; init; }
    public string? MediaType { get; init; }
    public string? Note { get; init; }
    public DateTimeOffset IntakeAt { get; init; }
    public string OwnerKey { get; init; } = HouseholdDbContext.LegacyOwnerKey;
    public bool IsShared { get; init; }
    public DateTimeOffset? SharedEventAlertClaimedAt { get; init; }
    /// <summary>How extraction ended; reading a linked page has its own <see cref="PageOutcome"/>.</summary>
    public SourceStatus Status { get; internal set; }
    /// <summary>The selected address until reading succeeds, then the validated final address; null for non-link sources.</summary>
    public string? LinkAddress { get; init; }
    public PageOutcome? PageOutcome { get; init; }
    /// <summary>The linked page's readable text, kept as it was when it was read.</summary>
    public string? PageText { get; init; }
    /// <summary>The name of a <see cref="PageFetchFailure"/>, <see cref="PageUnreadableReason"/> or <see cref="LinkNoteWorker"/> category; never page content.</summary>
    public string? PageFailure { get; init; }
    public string Link => $"/sources/{Id:D}";
    public List<SavedAnswerCitation> SavedAnswerCitations { get; init; } = [];
}

// The original ID is deliberately not a foreign key: a deleted original must not erase the note's provenance.
public sealed record SavedAnswerCitation(Guid SourceId, int Position, Guid OriginalId, EvidenceField Field, bool CurrentFields);

public sealed record CalendarEvent(Guid Id, Guid SourceId, string Title, DateOnly? Date, TimeOnly? Time, string? DateReason)
{
    /// <summary>The last day of the event, counted as part of it. Null for an event that names only its first day.</summary>
    public DateOnly? EndDate { get; init; }
}
