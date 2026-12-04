using System.Text.Json;
using Domain;
using RestaurantOrdering.Events.Application.Contracts;
using RestaurantOrdering.Events.Domain;
using RestaurantOrdering.Events.Infrastructure.Database;

namespace RestaurantOrdering.Events.Application;

public class EventHandlerService(
    EventsDatabaseContext eventsDatabaseContext,
    IEventContextMiddleware eventDispatcher
) : IEventHandlerService
{
    public async Task HandleEventAsync<TEvent>(TEvent eventToSend)
        where TEvent : BaseEvent
    {
        var eventContext = new EventContext
        {
            CorrelationId = Guid.NewGuid(),
            DateTime = RestaurantTime.Now,
            EventType = eventToSend.GetEventType(),
            PayloadJson = JsonSerializer.Serialize(eventToSend),
        };

        await eventsDatabaseContext.EventContexts.AddAsync(eventContext);
        await eventsDatabaseContext.SaveChangesAsync();

        // Awaited, in the request scope: handlers share the request's DbContext safely
        // and their failures surface instead of crashing the process.
        await eventDispatcher.HandleEventContextAddedAsync(eventContext);
    }
}
