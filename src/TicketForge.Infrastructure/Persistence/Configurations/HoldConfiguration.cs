using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TicketForge.Domain.Events;
using TicketForge.Domain.Reservations;
using TicketForge.Infrastructure.Identity;

namespace TicketForge.Infrastructure.Persistence.Configurations;

internal sealed class HoldConfiguration : IEntityTypeConfiguration<Hold>
{
    public void Configure(EntityTypeBuilder<Hold> builder)
    {
        builder.ToTable("Holds");
        builder.HasKey(h => h.Id);
        builder.Property(h => h.Id).ValueGeneratedNever();
        builder.Property(h => h.UserId).HasMaxLength(450).IsRequired();
        builder.Property(h => h.Status).HasConversion<string>().HasMaxLength(16);
        builder.Property(h => h.Version).IsConcurrencyToken();

        // Stored as a JSON array column (EF Core primitive collection).
        builder.PrimitiveCollection(h => h.SeatIds).IsRequired();

        builder.HasOne<Event>().WithMany().HasForeignKey(h => h.EventId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<AppUser>().WithMany().HasForeignKey(h => h.UserId).OnDelete(DeleteBehavior.Cascade);

        // Database-level guarantee of "one active hold per customer per event", even under races.
        builder.HasIndex(h => new { h.EventId, h.UserId })
            .IsUnique()
            .HasFilter("\"Status\" = 'Active'")
            .HasDatabaseName("IX_Holds_OneActivePerUserAndEvent");

        // Lets the expiry sweep find lapsed holds without a table scan.
        builder.HasIndex(h => new { h.Status, h.ExpiresAtUtc });
    }
}
