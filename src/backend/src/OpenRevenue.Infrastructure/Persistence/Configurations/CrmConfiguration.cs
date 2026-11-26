using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using NpgsqlTypes;
using OpenRevenue.Domain.Common;
using OpenRevenue.Domain.Crm;

namespace OpenRevenue.Infrastructure.Persistence.Configurations;

/// <summary>
/// Full-text search uses a stored, generated tsvector shadow column per table (GIN-indexed) so the
/// Domain stays free of Npgsql types. The 'simple' config avoids stemming, which suits names and prefixes.
/// </summary>
internal static class SearchVector
{
    public const string Property = "SearchVector";

    public static void Configure<T>(EntityTypeBuilder<T> builder, params string[] columns) where T : class
    {
        var document = string.Join(" || ' ' || ", columns.Select(c => $"coalesce({c}, '')"));
        builder.Property<NpgsqlTsVector>(Property)
            .HasComputedColumnSql($"to_tsvector('simple', {document})", stored: true);
        builder.HasIndex(Property).HasMethod("GIN");
    }
}

internal sealed class CompanyConfiguration : IEntityTypeConfiguration<Company>
{
    public void Configure(EntityTypeBuilder<Company> builder)
    {
        builder.Property(c => c.Name).HasMaxLength(200).IsRequired();
        builder.Property(c => c.Domain).HasMaxLength(253);
        builder.Property(c => c.Industry).HasMaxLength(100);
        builder.Property(c => c.Phone).HasMaxLength(50);
        builder.Property(c => c.Website).HasMaxLength(2048);
        builder.Property(c => c.City).HasMaxLength(100);
        builder.Property(c => c.Region).HasMaxLength(100);
        builder.Property(c => c.Country).HasMaxLength(2).IsFixedLength();
        builder.Property(c => c.Description).HasMaxLength(4000);
        builder.HasIndex(c => new { c.TenantId, c.Name });
        builder.HasIndex(c => c.OwnerId);
        SearchVector.Configure(builder, "name", "domain", "industry", "city");
    }
}

internal sealed class ContactConfiguration : IEntityTypeConfiguration<Contact>
{
    public void Configure(EntityTypeBuilder<Contact> builder)
    {
        builder.Property(c => c.FirstName).HasMaxLength(100).IsRequired();
        builder.Property(c => c.LastName).HasMaxLength(100).IsRequired();
        builder.Property(c => c.Email).HasMaxLength(256);
        builder.Property(c => c.Phone).HasMaxLength(50);
        builder.Property(c => c.JobTitle).HasMaxLength(150);
        builder.HasOne(c => c.Company).WithMany(c => c.Contacts).HasForeignKey(c => c.CompanyId).OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(c => new { c.TenantId, c.Email });
        builder.HasIndex(c => c.OwnerId);
        SearchVector.Configure(builder, "first_name", "last_name", "email", "job_title");
    }
}

internal sealed class DealConfiguration : IEntityTypeConfiguration<Deal>
{
    public void Configure(EntityTypeBuilder<Deal> builder)
    {
        builder.Property(d => d.Name).HasMaxLength(200).IsRequired();
        builder.Property(d => d.Stage).HasConversion<string>().HasMaxLength(20);
        builder.Property(d => d.Currency).HasMaxLength(Currencies.CodeLength).IsFixedLength();
        builder.Property(d => d.LostReason).HasMaxLength(500);
        builder.Property(d => d.Description).HasMaxLength(4000);
        builder.HasOne(d => d.Company).WithMany(c => c.Deals).HasForeignKey(d => d.CompanyId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne(d => d.PrimaryContact).WithMany().HasForeignKey(d => d.PrimaryContactId).OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(d => new { d.TenantId, d.Stage });
        builder.HasIndex(d => d.OwnerId);
        SearchVector.Configure(builder, "name");
    }
}

internal sealed class ActivityLogConfiguration : IEntityTypeConfiguration<ActivityLog>
{
    public void Configure(EntityTypeBuilder<ActivityLog> builder)
    {
        builder.ToTable("activities");
        builder.Property(a => a.Kind).HasConversion<string>().HasMaxLength(20);
        builder.Property(a => a.Subject).HasMaxLength(300).IsRequired();
        builder.Property(a => a.Body).HasMaxLength(8000);
        builder.Property(a => a.ActorName).HasMaxLength(200).IsRequired();
        builder.HasOne<Company>().WithMany().HasForeignKey(a => a.CompanyId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Contact>().WithMany().HasForeignKey(a => a.ContactId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Deal>().WithMany().HasForeignKey(a => a.DealId).OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(a => new { a.CompanyId, a.OccurredAt });
        builder.HasIndex(a => new { a.ContactId, a.OccurredAt });
        builder.HasIndex(a => new { a.DealId, a.OccurredAt });
        builder.HasIndex(a => new { a.AssigneeId, a.CompletedAt });
        SearchVector.Configure(builder, "subject", "body");
    }
}
