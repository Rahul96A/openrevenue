using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using OpenRevenue.Domain.Catalog;
using OpenRevenue.Domain.Common;
using OpenRevenue.Domain.Cpq;

namespace OpenRevenue.Infrastructure.Persistence.Configurations;

internal sealed class ProductConfiguration : IEntityTypeConfiguration<Product>
{
    public void Configure(EntityTypeBuilder<Product> builder)
    {
        builder.Property(p => p.Sku).HasMaxLength(64).IsRequired();
        builder.Property(p => p.Name).HasMaxLength(200).IsRequired();
        builder.Property(p => p.Description).HasMaxLength(2000);
        builder.Property(p => p.Type).HasConversion<string>().HasMaxLength(20);
        builder.Property(p => p.BillingPeriod).HasConversion<string>().HasMaxLength(20);
        builder.Property(p => p.Unit).HasMaxLength(30);
        builder.Property(p => p.Category).HasMaxLength(60);
        builder.HasIndex(p => new { p.TenantId, p.Sku }).IsUnique().HasFilter("is_deleted = false");
    }
}

internal sealed class PriceBookConfiguration : IEntityTypeConfiguration<PriceBook>
{
    public void Configure(EntityTypeBuilder<PriceBook> builder)
    {
        builder.Property(p => p.Name).HasMaxLength(120).IsRequired();
        builder.Property(p => p.Currency).HasMaxLength(Currencies.CodeLength).IsFixedLength();
        builder.Property(p => p.Description).HasMaxLength(500);
        // At most one default price book per tenant.
        builder.HasIndex(p => p.TenantId).IsUnique().HasFilter("is_default = true AND is_deleted = false")
            .HasDatabaseName("ix_price_books_one_default_per_tenant");
        builder.HasMany(p => p.Entries).WithOne(e => e.PriceBook).HasForeignKey(e => e.PriceBookId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class PriceBookEntryConfiguration : IEntityTypeConfiguration<PriceBookEntry>
{
    public void Configure(EntityTypeBuilder<PriceBookEntry> builder)
    {
        builder.Property(e => e.PricingModel).HasConversion<string>().HasMaxLength(20);
        builder.Property(e => e.UnitPrice).HasPrecision(18, 4);
        builder.HasOne(e => e.Product).WithMany().HasForeignKey(e => e.ProductId).OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(e => new { e.PriceBookId, e.ProductId }).IsUnique().HasFilter("is_deleted = false");
        // Tiers are a small value list; store them as jsonb on the entry.
        builder.OwnsMany(e => e.Tiers, tiers => tiers.ToJson());
    }
}

internal sealed class DiscountRuleConfiguration : IEntityTypeConfiguration<DiscountRule>
{
    public void Configure(EntityTypeBuilder<DiscountRule> builder)
    {
        builder.Property(r => r.Name).HasMaxLength(200).IsRequired();
        builder.Property(r => r.Metric).HasConversion<string>().HasMaxLength(30);
        builder.Property(r => r.Action).HasConversion<string>().HasMaxLength(30);
        builder.Property(r => r.ApproverRole).HasMaxLength(30);
    }
}

internal sealed class QuoteTemplateConfiguration : IEntityTypeConfiguration<QuoteTemplate>
{
    public void Configure(EntityTypeBuilder<QuoteTemplate> builder)
    {
        builder.Property(t => t.Name).HasMaxLength(120).IsRequired();
        builder.Property(t => t.AccentColor).HasMaxLength(9);
        builder.Property(t => t.LogoUrl).HasMaxLength(2048);
        builder.Property(t => t.HeaderText).HasMaxLength(2000);
        builder.Property(t => t.FooterText).HasMaxLength(2000);
        builder.Property(t => t.DefaultTerms).HasMaxLength(8000);
        builder.HasIndex(t => t.TenantId).IsUnique().HasFilter("is_default = true AND is_deleted = false")
            .HasDatabaseName("ix_quote_templates_one_default_per_tenant");
    }
}

internal sealed class QuoteConfiguration : IEntityTypeConfiguration<Quote>
{
    public void Configure(EntityTypeBuilder<Quote> builder)
    {
        builder.Property(q => q.Title).HasMaxLength(200).IsRequired();
        builder.Property(q => q.Status).HasConversion<string>().HasMaxLength(20);
        builder.Property(q => q.Currency).HasMaxLength(Currencies.CodeLength).IsFixedLength();
        builder.Property(q => q.Terms).HasMaxLength(8000);
        builder.Property(q => q.Notes).HasMaxLength(4000);
        builder.Property(q => q.MaxDiscountPercent).HasPrecision(5, 2);
        builder.Property(q => q.PublicToken).HasMaxLength(64);
        builder.Property(q => q.DeclineReason).HasMaxLength(1000);

        builder.HasIndex(q => new { q.TenantId, q.Number, q.Version }).IsUnique();
        builder.HasIndex(q => new { q.TenantId, q.Status });
        builder.HasIndex(q => q.DealId);
        builder.HasIndex(q => q.PublicToken).IsUnique().HasFilter("public_token IS NOT NULL");

        builder.HasOne(q => q.Deal).WithMany().HasForeignKey(q => q.DealId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne(q => q.Company).WithMany().HasForeignKey(q => q.CompanyId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne(q => q.Contact).WithMany().HasForeignKey(q => q.ContactId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne(q => q.PriceBook).WithMany().HasForeignKey(q => q.PriceBookId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne(q => q.Template).WithMany().HasForeignKey(q => q.TemplateId).OnDelete(DeleteBehavior.Restrict);

        // Lines and approval steps are owned children: replaced lines are deleted for real.
        builder.HasMany(q => q.Lines).WithOne().HasForeignKey(l => l.QuoteId).OnDelete(DeleteBehavior.Cascade);
        builder.HasMany(q => q.Approvals).WithOne().HasForeignKey(a => a.QuoteId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class QuoteLineItemConfiguration : IEntityTypeConfiguration<QuoteLineItem>
{
    public void Configure(EntityTypeBuilder<QuoteLineItem> builder)
    {
        builder.ToTable("quote_line_items");
        builder.Property(l => l.Sku).HasMaxLength(64).IsRequired();
        builder.Property(l => l.Name).HasMaxLength(200).IsRequired();
        builder.Property(l => l.Description).HasMaxLength(1000);
        builder.Property(l => l.ProductType).HasConversion<string>().HasMaxLength(20);
        builder.Property(l => l.BillingPeriod).HasConversion<string>().HasMaxLength(20);
        builder.Property(l => l.PricingModel).HasConversion<string>().HasMaxLength(20);
        builder.Property(l => l.Unit).HasMaxLength(30);
        builder.Property(l => l.ListUnitPrice).HasPrecision(18, 4);
        builder.Property(l => l.DiscountPercent).HasPrecision(5, 2);
        builder.HasIndex(l => new { l.QuoteId, l.SortOrder });
    }
}

internal sealed class QuoteApprovalConfiguration : IEntityTypeConfiguration<QuoteApproval>
{
    public void Configure(EntityTypeBuilder<QuoteApproval> builder)
    {
        builder.Property(a => a.ApproverRole).HasMaxLength(30).IsRequired();
        builder.Property(a => a.Reason).HasMaxLength(1000).IsRequired();
        builder.Property(a => a.Status).HasConversion<string>().HasMaxLength(20);
        builder.Property(a => a.DecidedByName).HasMaxLength(200);
        builder.Property(a => a.Comment).HasMaxLength(2000);
        builder.HasIndex(a => new { a.TenantId, a.Status, a.ApproverRole });
    }
}

/// <summary>Per-tenant counters for human-readable numbers (Q-1001, INV-1042). Not tenant-filtered: keyed by tenant.</summary>
public sealed class NumberSequence
{
    public Guid TenantId { get; set; }
    public required string Name { get; set; }
    public long NextValue { get; set; }
}

internal sealed class NumberSequenceConfiguration : IEntityTypeConfiguration<NumberSequence>
{
    public void Configure(EntityTypeBuilder<NumberSequence> builder)
    {
        builder.ToTable("number_sequences");
        builder.HasKey(s => new { s.TenantId, s.Name });
        builder.Property(s => s.Name).HasMaxLength(40);
    }
}
