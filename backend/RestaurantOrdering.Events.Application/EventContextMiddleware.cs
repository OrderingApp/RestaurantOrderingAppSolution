using System.Text.Json;
using Microsoft.Extensions.Logging;
using RestaurantOrdering.Events.Application.Orders.OrderModifications;
using RestaurantOrdering.Events.Application.Payments;
using RestaurantOrdering.Events.Domain;
using RestaurantOrdering.Events.Domain.Orders.ModificationsOrder;
using RestaurantOrdering.Events.Domain.Payments;
using RestaurantOrdering.Events.Infrastructure.Database;

namespace RestaurantOrdering.Events.Application;

public class EventContextMiddleware(
    OrderClosedEventHandler orderClosedEventHandler,
    PaymentRefundedEventHandler paymentRefundedEventHandler,
    ILogger<EventContextMiddleware> logger
) : IEventContextMiddleware
{
    public async Task HandleEventContextAddedAsync(EventContext eventContext)
    {
        switch (eventContext.EventType)
        {
            case nameof(OrderClosedEvent):
                logger.LogDebug("Handling {EventType} {EventId}", eventContext.EventType, eventContext.Id);
                await orderClosedEventHandler.HandleEventAsync(
                    JsonSerializer.Deserialize<OrderClosedEvent>(eventContext.PayloadJson)!
                );
                break;

            case nameof(PaymentRefundedEvent):
                logger.LogDebug("Handling {EventType} {EventId}", eventContext.EventType, eventContext.Id);
                await paymentRefundedEventHandler.HandleEventAsync(
                    JsonSerializer.Deserialize<PaymentRefundedEvent>(eventContext.PayloadJson)!
                );
                break;
        }
    }
}
