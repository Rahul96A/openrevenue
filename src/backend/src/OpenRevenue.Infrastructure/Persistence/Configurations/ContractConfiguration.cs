using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using OpenRevenue.Domain.Common;
using OpenRevenue.Domain.Contracts;

namespace OpenRevenue.Infrastructure.Persistence.Configurations;

internal sealed class SignatureConfiguration : IEntityTypeConfiguration<Signature>
{
    public void Configure(EntityTypeBuilder<Signature> builder)
    {
        builder.Property(s => s.SignerName).HasMaxLength(200).IsRequired();
        builder.Property(s => s.SignerEmail).HasMaxLength(256).IsRequired();
        builder.Property(s => s.Method).HasConversion<string>().HasMaxLength(20);
        builder.Property(s => s.TypedName).HasMaxLength(200);
        builder.Property(s => s.IpAddress).HasMaxLength(64);
        builder.Property(s => s.UserAgent).HasMaxLength(512);
        builder.Property(s => s.ConsentText).HasMaxLength(1000).IsRequired();
        builder.Property(s => s.AcceptedPdfSha256).HasMaxLength(64).IsFixedLength();
        builder.Property(s => s.SignedPdfSha256).HasMaxLength(64).IsFixedLength();
        builder.HasOne(s => s.Quote).WithMany().HasForeignKey(s => s.QuoteId).OnDelete(DeleteBehavior.Restrict);
        // One signature per quote — also stops double-submits of the accept form.
        builder.HasIndex(s => s.QuoteId).IsUnique();
    }
}

internal sealed class ContractConfiguration : IEntityTypeConfiguration<Contract>
{
    public void Configure(EntityTypeBuilder<Contract> builder)
    {
        builder.Property(c => c.Title).HasMaxLength(200).IsRequired();
        builder.Property(c => c.Status).HasConversion<string>().HasMaxLength(20);
        builder.Property(c => c.RenewalType).HasConversion<string>().HasMaxLength(20);
        builder.Property(c => c.Currency).HasMaxLength(Currencies.CodeLength).IsFixedLength();
        builder.Property(c => c.Terms).HasMaxLength(8000);
        builder.Property(c => c.Notes).HasMaxLength(4000);
        builder.Property(c => c.TerminationReason).HasMaxLength(1000);

        builder.HasIndex(c => new { c.TenantId, c.Number }).IsUnique();
        builder.HasIndex(c => new { c.TenantId, c.Status, c.EndDate });
        builder.HasIndex(c => c.CompanyId);

        builder.HasOne(c => c.Deal).WithMany().HasForeignKey(c => c.DealId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne(c => c.Company).WithMany().HasForeignKey(c => c.CompanyId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne(c => c.Contact).WithMany().HasForeignKey(c => c.ContactId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne(c => c.Quote).WithMany().HasForeignKey(c => c.QuoteId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne(c => c.Signature).WithMany().HasForeignKey(c => c.SignatureId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Contract>().WithMany().HasForeignKey(c => c.PreviousContractId).OnDelete(DeleteBehavior.Restrict);
    }
}
