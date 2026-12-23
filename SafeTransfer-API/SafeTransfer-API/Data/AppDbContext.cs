using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using SafeTransfer_API.Crypto;
using SafeTransfer_API.Models;

namespace SafeTransfer_API.Data;

public class AppDbContext(DbContextOptions options) : IdentityDbContext<AppUser>(options)
{
    public DbSet<UploadBatch> UploadBatches => Set<UploadBatch>();
    public DbSet<StoredFile> StoredFiles => Set<StoredFile>();
    public DbSet<RecipientUser> RecipientUsers => Set<RecipientUser>();
    public DbSet<FileCopy> FileCopies => Set<FileCopy>();
    public DbSet<ShareLink> ShareLinks => Set<ShareLink>();

    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);
        builder.Entity<AppUser>(u =>
        {
            u.Property(x => x.RingLwePublicKey).HasMaxLength(2 * Key.n * sizeof(ushort));
            u.Property(x => x.KdfSalt).HasMaxLength(PrivateKeyLock.SaltSize);
            u.Property(x => x.KeyNonce).HasMaxLength(PrivateKeyLock.NonceSize);
            u.Property(x => x.KeyTag).HasMaxLength(PrivateKeyLock.TagSize);
            u.Property(x => x.EncryptedPrivateKey).HasMaxLength(PrivateKeyLock.PrivateKeySize);
        });

        builder.Entity<UploadBatch>(b =>
        {
            b.HasOne(x => x.Owner).WithMany().HasForeignKey(x => x.OwnerId).OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<StoredFile>(f =>
        {
            f.HasOne(x => x.Batch).WithMany(b => b.Files).HasForeignKey(x => x.BatchId).OnDelete(DeleteBehavior.Cascade);
            f.HasOne(x => x.Owner).WithMany().HasForeignKey(x => x.OwnerId).OnDelete(DeleteBehavior.NoAction);
            f.HasIndex(x => x.ExpiresAt);
            f.Property(x => x.Sha256Hash).HasMaxLength(32);
        });

        builder.Entity<ShareLink>(l =>
        {
            l.HasOne(x => x.Batch).WithMany(b => b.ShareLinks).HasForeignKey(x => x.BatchId).OnDelete(DeleteBehavior.Cascade);
            l.HasIndex(x => x.ExpiresAt);
            l.Property(x => x.RingLwePublicKey).HasMaxLength(2 * Key.n * sizeof(ushort));
            l.Property(x => x.KdfSalt).HasMaxLength(PrivateKeyLock.SaltSize);
            l.Property(x => x.KeyNonce).HasMaxLength(PrivateKeyLock.NonceSize);
            l.Property(x => x.KeyTag).HasMaxLength(PrivateKeyLock.TagSize);
            l.Property(x => x.EncryptedPrivateKey).HasMaxLength(PrivateKeyLock.PrivateKeySize);
        });

        builder.Entity<FileCopy>(c =>
        {
            c.HasKey(x => x.Id);
            c.HasOne(x => x.StoredFile).WithMany(f => f.Copies).HasForeignKey(x => x.StoredFileId).OnDelete(DeleteBehavior.Cascade);
            c.HasOne(x => x.User).WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.NoAction);
            c.HasOne(x => x.ShareLink).WithMany(l => l.Copies).HasForeignKey(x => x.ShareLinkId).OnDelete(DeleteBehavior.ClientCascade);
            c.HasIndex(x => new { x.StoredFileId, x.UserId }).IsUnique().HasFilter("[UserId] IS NOT NULL");
            c.HasIndex(x => new { x.StoredFileId, x.ShareLinkId }).IsUnique().HasFilter("[ShareLinkId] IS NOT NULL");
            c.ToTable(t => t.HasCheckConstraint("CK_FileCopies_OneReader",
                "([UserId] IS NOT NULL AND [ShareLinkId] IS NULL) OR ([UserId] IS NULL AND [ShareLinkId] IS NOT NULL)"));
        });

        builder.Entity<RecipientUser>(t =>
        {
            t.HasOne(x => x.Batch).WithMany(b => b.RecipientUsers).HasForeignKey(x => x.BatchId).OnDelete(DeleteBehavior.Cascade);
            t.HasOne(x => x.User).WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.NoAction);
            t.HasIndex(x => new { x.BatchId, x.UserId }).IsUnique();
        });
    }
}