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

        builder.Entity<FileCopy>(c =>
        {
            c.HasKey(x => new { x.StoredFileId, x.UserId });
            c.HasOne(x => x.StoredFile).WithMany(f => f.Copies).HasForeignKey(x => x.StoredFileId).OnDelete(DeleteBehavior.Cascade);
            c.HasOne(x => x.User).WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.NoAction);
        });

        builder.Entity<RecipientUser>(t =>
        {
            t.HasOne(x => x.Batch).WithMany(b => b.RecipientUsers).HasForeignKey(x => x.BatchId).OnDelete(DeleteBehavior.Cascade);
            t.HasOne(x => x.User).WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.NoAction);
            t.HasIndex(x => new { x.BatchId, x.UserId }).IsUnique();
        });
    }
}