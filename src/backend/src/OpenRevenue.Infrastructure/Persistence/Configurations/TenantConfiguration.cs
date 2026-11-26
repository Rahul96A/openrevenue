using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using OpenRevenue.Domain.Common;
using OpenRevenue.Domain.Tenants;

namespace OpenRevenue.Infrastructure.Persistence.Configurations;

internal sealed class TenantConfiguration : IEntityTypeConfiguration<Tenant>
{
    public void Configure(EntityTypeBuilder<Tenant> builder)
    {
        builder.Property(t => t.Name).HasMaxLength(200).IsRequired();
        builder.Property(t => t.Slug).HasMaxLength(64).IsRequired();
        builder.HasIndex(t => t.Slug).IsUnique();
        builder.Property(t => t.DefaultCurrency).HasMaxLength(Currencies.CodeLength).IsFixedLength();
        builder.Property(t => t.TimeZone).HasMaxLength(64);
        builder.Property(t => t.BrandPrimaryColor).HasMaxLength(9);
        builder.Property(t => t.LogoUrl).HasMaxLength(2048);
    }
}
