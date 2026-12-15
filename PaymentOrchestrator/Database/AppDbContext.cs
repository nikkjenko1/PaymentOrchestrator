using Microsoft.AspNetCore.DataProtection.EntityFrameworkCore;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using PaymentOrchestrator.Contracts;

namespace PaymentOrchestrator.Database;

public sealed class AppDbContext(DbContextOptions<AppDbContext> options) : IdentityDbContext<IdentityUser>(options), IDataProtectionKeyContext
{
    // ==================== Settings ====================

    private const string DatabaseClock = "clock_timestamp()";

    private const string OpenCardDebitFilter =
        $"operation = '{nameof(TransactionOperation.Debit)}' AND parent_id IS NOT NULL AND status IN " +
        $"('{nameof(TransactionStatus.Pending)}', '{nameof(TransactionStatus.RedirectRequired)}', '{nameof(TransactionStatus.Succeeded)}')";

    // ==================== Tables ====================

    public DbSet<DataProtectionKey> DataProtectionKeys => Set<DataProtectionKey>();
    public DbSet<GatewayAccount> GatewayAccounts => Set<GatewayAccount>();
    public DbSet<Transaction> Transactions => Set<Transaction>();
    public DbSet<TransactionEvent> TransactionEvents => Set<TransactionEvent>();
    public DbSet<SavedCard> SavedCards => Set<SavedCard>();

    // ==================== Saving ====================

    public async Task<bool> TrySaveAsync()
    {
        try
        {
            await SaveChangesAsync();
            return true;
        }
        catch (DbUpdateConcurrencyException)
        {
            return false;
        }
    }

    // ==================== Model ====================

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        configurationBuilder.Properties<Enum>().HaveConversion<string>();
        configurationBuilder.Properties<decimal>().HavePrecision(18, 2);
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        modelBuilder.Entity<GatewayAccount>().HasIndex(x => new { x.UserId, x.GatewayCode, x.Sandbox }).IsUnique();

        modelBuilder.Entity<Transaction>(e =>
        {
            e.Property<uint>("ConcurrencyVersion").IsRowVersion();
            e.Property(x => x.CreatedAt).HasDefaultValueSql(DatabaseClock);
            e.HasOne(x => x.Account).WithMany().HasForeignKey(x => x.GatewayAccountId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.Parent).WithMany().HasForeignKey(x => x.ParentId).OnDelete(DeleteBehavior.Restrict);
            e.HasMany(x => x.Events).WithOne(x => x.Transaction).HasForeignKey(x => x.TransactionId).OnDelete(DeleteBehavior.Restrict);
            e.HasIndex(x => x.GatewayAccountId);
            e.HasIndex(x => new { x.GatewayAccountId, x.MerchantReference })
                .HasDatabaseName("ix_transactions_one_open_card_debit_per_merchant_reference")
                .IsUnique()
                .HasFilter(OpenCardDebitFilter);
        });

        modelBuilder.Entity<TransactionEvent>(e =>
        {
            e.Property(x => x.OccurredAt).HasDefaultValueSql(DatabaseClock);
            e.HasIndex(x => x.OccurredAt).HasFilter("webhook_delivered_at IS NULL");
        });

        modelBuilder.Entity<SavedCard>(e =>
        {
            e.Property(x => x.CreatedAt).HasDefaultValueSql(DatabaseClock);
            e.HasOne(x => x.Account).WithMany().HasForeignKey(x => x.GatewayAccountId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<Transaction>().WithMany().HasForeignKey(x => x.RegistrationTransactionId).OnDelete(DeleteBehavior.Restrict);
            e.HasIndex(x => new { x.GatewayAccountId, x.CustomerReference });
            e.HasIndex(x => x.RegistrationTransactionId).IsUnique();
        });
    }
}
