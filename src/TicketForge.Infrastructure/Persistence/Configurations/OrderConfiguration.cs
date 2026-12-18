using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TicketForge.Domain.Events;
using TicketForge.Domain.Orders;
using TicketForge.Domain.Reservations;
using TicketForge.Infrastructure.Identity;

namespace TicketForge.Infrastructure.Persistence.Configurations;

internal sealed class OrderConfiguration : IEntityTypeConfiguration<Order>
{
    public void Configure(EntityTypeBuilder<Order> builder)
    {
        builder.ToTable("Orders");
        builder.HasKey(o => o.Id);
        builder.Property(o => o.Id).ValueGeneratedNever();
        builder.Property(o => o.UserId).HasMaxLength(450).IsRequired();
        builder.Property(o => o.IdempotencyKey).HasMaxLength(Order.IdempotencyKeyMaxLength).IsRequired();
        builder.Property(o => o.Currency).HasMaxLength(3).IsFixedLength().IsRequired();
        builder.Ignore(o => o.Total);

        builder.HasOne<Event>().WithMany().HasForeignKey(o => o.EventId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Hold>().WithMany().HasForeignKey(o => o.HoldId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<AppUser>().WithMany().HasForeignKey(o => o.UserId).OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(o => new { o.UserId, o.IdempotencyKey }).IsUnique();
        builder.HasIndex(o => o.HoldId).IsUnique(); // a hold can be checked out once
        builder.HasIndex(o => new { o.UserId, o.CreatedAtUtc });

        builder.OwnsMany(o => o.Tickets, ticket =>
        {
            ticket.ToTable("Tickets");
            ticket.WithOwner().HasForeignKey("OrderId");
            ticket.Property<int>("Id");
            ticket.HasKey("Id");
            ticket.Property(t => t.Code).HasMaxLength(16).IsRequired();
            ticket.Property(t => t.Row).HasMaxLength(1).IsRequired();
            ticket.Property(t => t.TierName).HasMaxLength(PriceTier.NameMaxLength).IsRequired();
            ticket.Ignore(t => t.SeatLabel);
            ticket.HasIndex(t => t.Code).IsUnique();
            ticket.HasIndex(t => t.SeatId).IsUnique(); // a seat can never be sold twice
        });
    }
}
