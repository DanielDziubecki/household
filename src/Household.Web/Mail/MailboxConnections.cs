using System.Security.Cryptography;
using System.Text;
using Household.Web.Data;
using Microsoft.EntityFrameworkCore;

namespace Household.Web.Mail;

/// <summary>
/// Mailbox connections of one owner (the account key that saved items use too), for a Gmail or an IMAP connector.
/// The credential is the connector's own opaque text; nothing here shows it to a page.
/// </summary>
public interface IMailboxConnections
{
    /// <summary>Replaces the owner's connection for this purpose. The new one has a new ID, so work on the old one can't change it.</summary>
    Task<MailboxConnection> SaveAsync(string owner, string purpose, string credential, CancellationToken cancellationToken);

    Task<MailboxConnection?> FindAsync(string owner, string purpose, CancellationToken cancellationToken);

    /// <summary>Null when this owner has no such connection.</summary>
    /// <exception cref="CryptographicException">The app's key can't read the stored credential.</exception>
    Task<string?> ReadCredentialAsync(string owner, Guid id, CancellationToken cancellationToken);

    /// <summary>A permanent failure sets <see cref="MailboxConnection.AccessLostAt"/> until the owner connects again; a transient one changes nothing.</summary>
    Task ReportFailureAsync(string owner, Guid id, MailboxFailure failure, CancellationToken cancellationToken);

    Task DisconnectAsync(string owner, string purpose, CancellationToken cancellationToken);
}

public enum MailboxFailure
{
    Transient,
    Permanent,
}

public sealed record MailboxConnection(Guid Id, DateTimeOffset ConnectedAt, DateTimeOffset? AccessLostAt);

public sealed class StoredMailboxConnection
{
    public Guid Id { get; init; }
    public required string Owner { get; init; }
    /// <summary>What the connection is for, so the proof never becomes a real mailbox connection.</summary>
    public required string Purpose { get; init; }
    public required byte[] ProtectedCredential { get; init; }
    public DateTimeOffset ConnectedAt { get; init; }
    public DateTimeOffset? AccessLostAt { get; init; }
}

public sealed class MailboxConnections(HouseholdDbContext database, GmailProofSettings settings, TimeProvider clock) : IMailboxConnections
{
    private const int NonceSize = 12;
    private const int TagSize = 16;

    public async Task<MailboxConnection> SaveAsync(string owner, string purpose, string credential, CancellationToken cancellationToken)
    {
        var id = Guid.NewGuid();
        var stored = new StoredMailboxConnection
        {
            Id = id,
            Owner = owner,
            Purpose = purpose,
            ProtectedCredential = Protect(credential, id, owner),
            ConnectedAt = clock.GetUtcNow(),
        };
        // Joins the caller's transaction, if there is one.
        await using var transaction = database.Database.CurrentTransaction is null
            ? await database.Database.BeginTransactionAsync(cancellationToken) : null;
        await DisconnectAsync(owner, purpose, cancellationToken);
        database.MailboxConnections.Add(stored);
        await database.SaveChangesAsync(cancellationToken);
        if (transaction is not null)
        {
            await transaction.CommitAsync(cancellationToken);
        }
        return new(id, stored.ConnectedAt, null);
    }

    public Task<MailboxConnection?> FindAsync(string owner, string purpose, CancellationToken cancellationToken) =>
        database.MailboxConnections.Where(item => item.Owner == owner && item.Purpose == purpose)
            .Select(item => new MailboxConnection(item.Id, item.ConnectedAt, item.AccessLostAt)).SingleOrDefaultAsync(cancellationToken);

    public async Task<string?> ReadCredentialAsync(string owner, Guid id, CancellationToken cancellationToken) =>
        await database.MailboxConnections.Where(item => item.Id == id && item.Owner == owner)
            .Select(item => item.ProtectedCredential).SingleOrDefaultAsync(cancellationToken) is { } stored ? Unprotect(stored, id, owner) : null;

    public async Task ReportFailureAsync(string owner, Guid id, MailboxFailure failure, CancellationToken cancellationToken)
    {
        if (failure == MailboxFailure.Permanent)
        {
            DateTimeOffset? now = clock.GetUtcNow();
            await database.MailboxConnections.Where(item => item.Id == id && item.Owner == owner && item.AccessLostAt == null)
                .ExecuteUpdateAsync(update => update.SetProperty(item => item.AccessLostAt, now), cancellationToken);
        }
    }

    public Task DisconnectAsync(string owner, string purpose, CancellationToken cancellationToken) =>
        database.MailboxConnections.Where(item => item.Owner == owner && item.Purpose == purpose).ExecuteDeleteAsync(cancellationToken);

    private byte[] Key => settings.EncryptionKey ?? throw new InvalidOperationException("Mailbox credentials need an encryption key.");

    // Stored as nonce, tag, ciphertext. The row's ID and owner are authenticated, so a credential can't be moved to another row.
    private byte[] Protect(string credential, Guid id, string owner)
    {
        var plain = Encoding.UTF8.GetBytes(credential);
        var stored = new byte[NonceSize + TagSize + plain.Length];
        RandomNumberGenerator.Fill(stored.AsSpan(0, NonceSize));
        using var cipher = new AesGcm(Key, TagSize);
        cipher.Encrypt(stored.AsSpan(0, NonceSize), plain, stored.AsSpan(NonceSize + TagSize), stored.AsSpan(NonceSize, TagSize), Row(id, owner));
        return stored;
    }

    private string Unprotect(byte[] stored, Guid id, string owner)
    {
        if (stored.Length < NonceSize + TagSize)
        {
            throw new CryptographicException("The stored credential is damaged.");
        }
        var plain = new byte[stored.Length - NonceSize - TagSize];
        using var cipher = new AesGcm(Key, TagSize);
        cipher.Decrypt(stored.AsSpan(0, NonceSize), stored.AsSpan(NonceSize + TagSize), stored.AsSpan(NonceSize, TagSize), plain, Row(id, owner));
        return Encoding.UTF8.GetString(plain);
    }

    private static byte[] Row(Guid id, string owner) => Encoding.UTF8.GetBytes($"{id:N}:{owner}");
}
