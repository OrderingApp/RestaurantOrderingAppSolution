using Domain;
using Infrastructure.Database;
using Microsoft.EntityFrameworkCore;
using RestaurantOrdering.Events.Domain.Payments;

namespace RestaurantOrdering.Events.Application.Payments;

/// <summary>
/// A refund on an order that is already closed takes the money out of today's revenue.
/// Refunds before closing need nothing here: closing counts only non-refunded payments.
/// </summary>
public class PaymentRefundedEventHandler(RestaurantOrderingContext restaurantOrderingContext)
{
    public async Task HandleEventAsync(PaymentRefundedEvent paymentRefundedEvent)
    {
        if (!paymentRefundedEvent.OrderWasClosed)
            return;

        var today = RestaurantTime.Today;

        var dailyRevenue = await restaurantOrderingContext.SalesRevenues.FirstOrDefaultAsync(sr =>
            sr.Date == today
        );

        if (dailyRevenue != null)
            dailyRevenue.Amount -= paymentRefundedEvent.Amount;
        else
            await restaurantOrderingContext.SalesRevenues.AddAsync(
                new SalesRevenue { Amount = -paymentRefundedEvent.Amount, Date = today }
            );

        await restaurantOrderingContext.SaveChangesAsync();
    }
}
