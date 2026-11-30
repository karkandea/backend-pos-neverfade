using Microsoft.EntityFrameworkCore;
using NeverfadePos.Api.Auth;
using NeverfadePos.Api.Common;
using NeverfadePos.Api.Entities;
using NeverfadePos.Api.Services.Outlet;

namespace NeverfadePos.Api.Data;

public class AppDbContext : DbContext
{
    private readonly ITenantExecutionContext? _tenantExecutionContext;
    private readonly IOutletExecutionContext? _outletExecutionContext;

    public AppDbContext(
        DbContextOptions<AppDbContext> options,
        ITenantExecutionContext? tenantExecutionContext = null,
        IOutletExecutionContext? outletExecutionContext = null)
        : base(options)
    {
        _tenantExecutionContext = tenantExecutionContext;
        _outletExecutionContext = outletExecutionContext;
    }

    public DbSet<Tenant> Tenants => Set<Tenant>();
    public DbSet<PlatformUser> PlatformUsers => Set<PlatformUser>();
    public DbSet<PlatformAuditEvent> PlatformAuditEvents => Set<PlatformAuditEvent>();
    public DbSet<PlatformProvisioningRequest> PlatformProvisioningRequests => Set<PlatformProvisioningRequest>();
    public DbSet<User> Users => Set<User>();
    public DbSet<MfaCredential> MfaCredentials => Set<MfaCredential>();
    public DbSet<Settings> Settings => Set<Settings>();
    public DbSet<Outlet> Outlets => Set<Outlet>();
    public DbSet<UserOutletAssignment> UserOutletAssignments => Set<UserOutletAssignment>();

    public DbSet<WhatsAppSender> WhatsAppSenders => Set<WhatsAppSender>();
    public DbSet<Product> Products => Set<Product>();
    public DbSet<ProductVariant> ProductVariants => Set<ProductVariant>();
    public DbSet<PriceLevel> PriceLevels => Set<PriceLevel>();
    public DbSet<ProductPrice> ProductPrices => Set<ProductPrice>();
    public DbSet<RetailReturn> RetailReturns => Set<RetailReturn>();
    public DbSet<RetailReturnItem> RetailReturnItems => Set<RetailReturnItem>();
    public DbSet<Customer> Customers => Set<Customer>();
    public DbSet<Karyawan> Karyawans => Set<Karyawan>();
    public DbSet<Absensi> Absensis => Set<Absensi>();
    public DbSet<EmployeeWeeklySchedule> EmployeeWeeklySchedules => Set<EmployeeWeeklySchedule>();
    public DbSet<EmployeeScheduleException> EmployeeScheduleExceptions => Set<EmployeeScheduleException>();
    public DbSet<AttendanceCorrection> AttendanceCorrections => Set<AttendanceCorrection>();
    public DbSet<AttendancePolicy> AttendancePolicies => Set<AttendancePolicy>();
    public DbSet<SharedPosDevice> SharedPosDevices => Set<SharedPosDevice>();
    public DbSet<SharedPosSession> SharedPosSessions => Set<SharedPosSession>();
    public DbSet<TenantAuditEvent> TenantAuditEvents => Set<TenantAuditEvent>();
    public DbSet<StockHistory> StockHistories => Set<StockHistory>();
    public DbSet<StockBalance> StockBalances => Set<StockBalance>();
    public DbSet<SaleQuote> SaleQuotes => Set<SaleQuote>();
    public DbSet<Job> Jobs => Set<Job>();
    public DbSet<UserSessionRevocation> UserSessionRevocations => Set<UserSessionRevocation>();
    public DbSet<OpsAlert> OpsAlerts => Set<OpsAlert>();
    public DbSet<Transaction> Transactions => Set<Transaction>();
    public DbSet<TransactionItem> TransactionItems => Set<TransactionItem>();
    public DbSet<Payment> Payments => Set<Payment>();
    public DbSet<PaymentLedgerEntry> PaymentLedgerEntries => Set<PaymentLedgerEntry>();
    public DbSet<PaymentWebhookEvent> PaymentWebhookEvents => Set<PaymentWebhookEvent>();
    public DbSet<PaymentRoute> PaymentRoutes => Set<PaymentRoute>();
    public DbSet<WithdrawalBankAccount> WithdrawalBankAccounts => Set<WithdrawalBankAccount>();
    public DbSet<WithdrawalRequest> WithdrawalRequests => Set<WithdrawalRequest>();
    public DbSet<WithdrawalRoute> WithdrawalRoutes => Set<WithdrawalRoute>();
    public DbSet<RestaurantTable> RestaurantTables => Set<RestaurantTable>();
    public DbSet<RestaurantOrder> RestaurantOrders => Set<RestaurantOrder>();
    public DbSet<RestaurantOrderItem> RestaurantOrderItems => Set<RestaurantOrderItem>();
    public DbSet<LaundryWorkOrder> LaundryWorkOrders => Set<LaundryWorkOrder>();
    public DbSet<LaundryWorkOrderItem> LaundryWorkOrderItems => Set<LaundryWorkOrderItem>();
    public DbSet<LaundryWorkOrderStatusHistory> LaundryWorkOrderStatusHistory => Set<LaundryWorkOrderStatusHistory>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        modelBuilder.ApplyConfigurationsFromAssembly(typeof(AppDbContext).Assembly);
        modelBuilder.Entity<PriceLevel>()
            .Property(x => x.AllowBelowMinimum)
            .HasDefaultValue(false);
        modelBuilder.Entity<TransactionItem>(entity =>
        {
            entity.Property(x => x.LineKey).HasMaxLength(64).HasDefaultValue("");
            entity.HasIndex(x => new { x.TransactionId, x.LineKey })
                .IsUnique().HasFilter("\"LineKey\" <> ''");
        });

        ApplyTenantFilters(modelBuilder);
    }

    private void ApplyTenantFilters(ModelBuilder modelBuilder)
    {
        foreach (var entityType in modelBuilder.Model.GetEntityTypes())
        {
            if (!typeof(BaseEntity).IsAssignableFrom(entityType.ClrType))
                continue;

            var method = typeof(AppDbContext)
                .GetMethod(nameof(SetTenantFilter), System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
                .MakeGenericMethod(entityType.ClrType);

            method.Invoke(this, new object[] { modelBuilder });
        }
    }

    private void SetTenantFilter<TEntity>(ModelBuilder builder)
        where TEntity : BaseEntity
    {
        builder.Entity<TEntity>()
            .HasQueryFilter(x =>
                HasTargetTenant &&
                x.TenantId == TargetTenantId);
    }

    public override int SaveChanges()
    {
        ApplyOutletSnapshots();
        ValidateTenantWrites();

        return base.SaveChanges();
    }

    public override int SaveChanges(
        bool acceptAllChangesOnSuccess)
    {
        ApplyOutletSnapshots();
        ValidateTenantWrites();

        return base.SaveChanges(
            acceptAllChangesOnSuccess);
    }

    public override Task<int> SaveChangesAsync(
        CancellationToken cancellationToken = default)
    {
        ApplyOutletSnapshots();
        ValidateTenantWrites();

        return base.SaveChangesAsync(
            cancellationToken);
    }

    public override Task<int> SaveChangesAsync(
        bool acceptAllChangesOnSuccess,
        CancellationToken cancellationToken = default)
    {
        ApplyOutletSnapshots();
        ValidateTenantWrites();

        return base.SaveChangesAsync(
            acceptAllChangesOnSuccess,
            cancellationToken);
    }

    private bool HasTargetTenant =>
        _tenantExecutionContext?.HasTargetTenant == true;

    private Guid TargetTenantId =>
        _tenantExecutionContext?.TargetTenantId ??
        Guid.Empty;

    private void ApplyOutletSnapshots()
    {
        var outletId = _outletExecutionContext?.OutletId;
        if (!outletId.HasValue || outletId.Value == Guid.Empty)
        {
            return;
        }

        foreach (var entry in ChangeTracker
            .Entries<Transaction>()
            .Where(x =>
                x.State == EntityState.Added &&
                !x.Entity.OutletId.HasValue))
        {
            entry.Entity.OutletId = outletId.Value;
        }

        foreach (var entry in ChangeTracker
            .Entries<StockHistory>()
            .Where(x =>
                x.State == EntityState.Added &&
                !x.Entity.OutletId.HasValue))
        {
            entry.Entity.OutletId = outletId.Value;
        }
    }

    private void ValidateTenantWrites()
    {
        var entries = ChangeTracker
            .Entries<BaseEntity>()
            .Where(x =>
                x.State is
                    EntityState.Added or
                    EntityState.Modified or
                    EntityState.Deleted)
            .ToList();

        if (entries.Count == 0)
        {
            return;
        }

        if (!HasTargetTenant)
        {
            throw new InvalidOperationException(
                "Tenant-scoped writes require an explicit tenant execution context.");
        }

        var targetTenantId = TargetTenantId;

        foreach (var entry in entries)
        {
            var tenantProperty = entry.Property(
                nameof(BaseEntity.TenantId));

            if (entry.State == EntityState.Added &&
                entry.Entity.TenantId == Guid.Empty)
            {
                entry.Entity.TenantId = targetTenantId;
            }

            if (entry.State != EntityState.Added &&
                tenantProperty.IsModified)
            {
                throw new InvalidOperationException(
                    "TenantId cannot be changed.");
            }

            if (entry.Entity.TenantId != targetTenantId)
            {
                throw new InvalidOperationException(
                    "Tenant-scoped entity does not match the active tenant execution context.");
            }

            if (entry.State != EntityState.Added &&
                entry.OriginalValues.GetValue<Guid>(
                    nameof(BaseEntity.TenantId)) !=
                targetTenantId)
            {
                throw new InvalidOperationException(
                    "Tenant-scoped entity does not belong to the active tenant execution context.");
            }
        }
    }
}
