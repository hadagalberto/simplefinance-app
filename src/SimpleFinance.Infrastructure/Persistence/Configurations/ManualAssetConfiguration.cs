using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using SimpleFinance.Domain.Entities;

namespace SimpleFinance.Infrastructure.Persistence.Configurations;

public class ManualAssetConfiguration : IEntityTypeConfiguration<ManualAsset>
{
    public void Configure(EntityTypeBuilder<ManualAsset> builder)
    {
        builder.ToTable("ManualAssets");

        builder.HasKey(a => a.Id);

        builder.Property(a => a.Name)
            .HasMaxLength(128)
            .IsRequired();

        builder.Property(a => a.Notes)
            .HasMaxLength(512);

        builder.HasIndex(a => a.UserId);
    }
}
