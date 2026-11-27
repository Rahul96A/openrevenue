using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using OpenRevenue.Domain.Billing;
using OpenRevenue.Domain.Common;
using OpenRevenue.Domain.Contracts;

namespace OpenRevenue.Infrastructure.Persistence.Configurations;

internal sealed class SubscriptionConfiguration : IEntityTypeConfiguration<Subscription>
{
    public void Configure(EntityTypeBuilder<Subscription> builder)
    {
        builder.Property(s => s.Status).HasConversion<string>().HasMaxLength(20);
        builder.Property(s => s.BillingCycle).HasConversion<string>().HasMaxLength(20);
        builder.Property(s => s.Currency).HasMaxLength(Currencies.CodeLength).IsFixedLength();
        builder.Property(s => s.CancelReason).HasMaxLength(1000);
        builder.HasIndex(s => new { s.TenantId, s.Number }).IsUnique();
        builder.HasIndex(s => new { s.TenantId, s.Status, s.NextBillingDate });
        builder.HasIndex(s => s.CompanyId);
        builder.HasOne(s => s.Company).WithMany().HasForeignKey(s => s.CompanyId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne(s => s.Contact).WithMany().HasForeignKey(s => s.ContactId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Contract>().WithMany().HasForeignKey(s => s.ContractId).OnDelete(DeleteBehavior.Restrict);
        builder.HasMany(s => s.Items).WithOne().HasForeignKey(i => i.SubscriptionId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class SubscriptionItemConfiguration : IEntityTypeConfiguration<SubscriptionItem>
{
    public void Configure(EntityTypeBuilder<SubscriptionItem> builder)
    {
        builder.Property(i => i.Sku).HasMaxLength(64).IsRequired();
        builder.Property(i => i.Name).HasMaxLength(200).IsRequired();
        builder.Property(i => i.Unit).HasMaxLength(30);
        builder.Property(i => i.UnitPrice).HasPrecision(18, 4);
    }
}

internal sealed class SubscriptionChangeConfiguration : IEntityTypeConfiguration<SubscriptionChange>
{
    public void Configure(EntityTypeBuilder<SubscriptionChange> builder)
    {
        builder.Property(c => c.Kind).HasConversion<string>().HasMaxLength(30);
        builder.Property(c => c.Description).HasMaxLength(500).IsRequired();
        builder.Property(c => c.ItemName).HasMaxLength(200);
        builder.Property(c => c.ActorName).HasMaxLength(200).IsRequired();
        builder.HasIndex(c => c.SubscriptionId);
        builder.HasOne<Subscription>().WithMany().HasForeignKey(c => c.SubscriptionId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class TaxRuleConfiguration : IEntityTypeConfiguration<TaxRule>
{
    public void Configure(EntityTypeBuilder<TaxRule> builder)
    {
        builder.Property(r => r.Name).HasMaxLength(120).IsRequired();
        builder.Property(r => r.Country).HasMaxLength(2).IsFixedLength().IsRequired();
        builder.Property(r => r.Region).HasMaxLength(100);
        builder.Property(r => r.RatePercent).HasPrecision(6, 3);
    }
}

internal sealed class InvoiceConfiguration : IEntityTypeConfiguration<Invoice>
{
    public void Configure(EntityTypeBuilder<Invoice> builder)
    {
        builder.Property(i => i.Status).HasConversion<string>().HasMaxLength(20);
        builder.Property(i => i.Currency).HasMaxLength(Currencies.CodeLength).IsFixedLength();
        builder.Property(i => i.TaxName).HasMaxLength(120);
        builder.Property(i => i.TaxRatePercent).HasPrecision(6, 3);
        builder.Property(i => i.VoidReason).HasMaxLength(1000);
        builder.Property(i => i.Notes).HasMaxLength(2000);
        builder.HasIndex(i => new { i.TenantId, i.Number }).IsUnique();
        builder.HasIndex(i => new { i.TenantId, i.Status, i.DueDate });
        builder.HasIndex(i => new { i.CompanyId, i.IssueDate });
        builder.HasIndex(i => i.SubscriptionId);
        builder.HasOne(i => i.Company).WithMany().HasForeignKey(i => i.CompanyId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne(i => i.Contact).WithMany().HasForeignKey(i => i.ContactId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne(i => i.Subscription).WithMany().HasForeignKey(i => i.SubscriptionId).OnDelete(DeleteBehavior.Restrict);
        builder.HasMany(i => i.Lines).WithOne().HasForeignKey(l => l.InvoiceId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class InvoiceLineConfiguration : IEntityTypeConfiguration<InvoiceLine>
{
    public void Configure(EntityTypeBuilder<InvoiceLine> builder)
    {
        builder.Property(l => l.Kind).HasConversion<string>().HasMaxLength(20);
        builder.Property(l => l.Description).HasMaxLength(500).IsRequired();
        builder.Property(l => l.UnitPrice).HasPrecision(18, 4);
    }
}

internal sealed class CreditNoteConfiguration : IEntityTypeConfiguration<CreditNote>
{
    public void Configure(EntityTypeBuilder<CreditNote> builder)
    {
        builder.Property(c => c.Status).HasConversion<string>().HasMaxLength(20);
        builder.Property(c => c.Currency).HasMaxLength(Currencies.CodeLength).IsFixedLength();
        builder.Property(c => c.Reason).HasMaxLength(1000).IsRequired();
        builder.HasIndex(c => new { c.TenantId, c.Number }).IsUnique();
        builder.HasIndex(c => new { c.CompanyId, c.Status });
        builder.HasOne(c => c.Company).WithMany().HasForeignKey(c => c.CompanyId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Invoice>().WithMany().HasForeignKey(c => c.InvoiceId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class PaymentConfiguration : IEntityTypeConfiguration<Payment>
{
    public void Configure(EntityTypeBuilder<Payment> builder)
    {
        builder.Property(p => p.Method).HasConversion<string>().HasMaxLength(20);
        builder.Property(p => p.Provider).HasConversion<string>().HasMaxLength(20);
        builder.Property(p => p.Currency).HasMaxLength(Currencies.CodeLength).IsFixedLength();
        builder.Property(p => p.ProviderReference).HasMaxLength(255);
        builder.Property(p => p.Reference).HasMaxLength(255);
        builder.Property(p => p.RecordedByName).HasMaxLength(200).IsRequired();
        builder.Property(p => p.Notes).HasMaxLength(1000);
        builder.HasIndex(p => p.InvoiceId);
        builder.HasIndex(p => new { p.TenantId, p.ReceivedAt });
        // Webhooks can be delivered more than once; the provider reference makes recording idempotent.
        builder.HasIndex(p => p.ProviderReference).IsUnique().HasFilter("provider_reference IS NOT NULL");
        builder.HasOne(p => p.Invoice).WithMany().HasForeignKey(p => p.InvoiceId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class PaymentLinkConfiguration : IEntityTypeConfiguration<PaymentLink>
{
    public void Configure(EntityTypeBuilder<PaymentLink> builder)
    {
        builder.Property(l => l.Provider).HasConversion<string>().HasMaxLength(20);
        builder.Property(l => l.Status).HasConversion<string>().HasMaxLength(20);
        builder.Property(l => l.Token).HasMaxLength(64).IsRequired();
        builder.Property(l => l.Url).HasMaxLength(2048).IsRequired();
        builder.Property(l => l.ProviderSessionId).HasMaxLength(255);
        builder.Property(l => l.Currency).HasMaxLength(Currencies.CodeLength).IsFixedLength();
        builder.Property(l => l.CreatedByName).HasMaxLength(200).IsRequired();
        builder.HasIndex(l => l.Token).IsUnique();
        builder.HasIndex(l => l.InvoiceId);
        builder.HasOne(l => l.Invoice).WithMany().HasForeignKey(l => l.InvoiceId).OnDelete(DeleteBehavior.Restrict);
    }
}
