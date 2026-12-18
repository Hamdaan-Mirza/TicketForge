using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TicketForge.Domain.Events;

namespace TicketForge.Infrastructure.Persistence.Configurations;

internal sealed class EventConfiguration : IEntityTypeConfiguration<Event>
{
    public void Configure(EntityTypeBuilder<Event> builder)
    {
        builder.ToTable("Events");
        builder.HasKey(e => e.Id);
        builder.Property(e => e.Id).ValueGeneratedNever();
        builder.Property(e => e.Name).HasMaxLength(Event.NameMaxLength).IsRequired();
        builder.Property(e => e.Venue).HasMaxLength(Event.VenueMaxLength).IsRequired();
        builder.Property(e => e.Description).HasMaxLength(Event.DescriptionMaxLength).IsRequired();
        builder.Property(e => e.Currency).HasMaxLength(3).IsFixedLength().IsRequired();
        builder.Ignore(e => e.RowCount);
        builder.HasIndex(e => e.StartsAtUtc);

        builder.OwnsMany(e => e.Tiers, tier =>
        {
            tier.ToTable("PriceTiers");
            tier.WithOwner().HasForeignKey("EventId");
            tier.HasKey("EventId", nameof(PriceTier.Position));
            tier.Property(t => t.Position).ValueGeneratedNever();
            tier.Property(t => t.Name).HasMaxLength(PriceTier.NameMaxLength).IsRequired();
            tier.Property(t => t.FirstRow).HasMaxLength(1).IsRequired();
            tier.Property(t => t.LastRow).HasMaxLength(1).IsRequired();
        });

        builder.HasMany(e => e.Seats)
            .WithOne()
            .HasForeignKey(s => s.EventId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class SeatConfiguration : IEntityTypeConfiguration<Seat>
{
    public void Configure(EntityTypeBuilder<Seat> builder)
    {
        builder.ToTable("Seats");
        builder.HasKey(s => s.Id);
        builder.Property(s => s.Id).ValueGeneratedNever();
        builder.Property(s => s.Row).HasMaxLength(1).IsRequired();
        builder.Property(s => s.TierName).HasMaxLength(PriceTier.NameMaxLength).IsRequired();
        builder.Property(s => s.Currency).HasMaxLength(3).IsFixedLength().IsRequired();
        builder.Property(s => s.Status).HasConversion<string>().HasMaxLength(16);

        // Optimistic concurrency: UPDATE ... WHERE Id = @id AND Version = @originalVersion.
        builder.Property(s => s.Version).IsConcurrencyToken();

        builder.Ignore(s => s.Label);
        builder.Ignore(s => s.Price);

        builder.HasIndex(s => new { s.EventId, s.RowIndex, s.Number }).IsUnique();
        builder.HasIndex(s => s.HoldId);
    }
}
