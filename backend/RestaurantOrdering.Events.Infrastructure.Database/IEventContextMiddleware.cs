using RestaurantOrdering.Events.Domain;

namespace RestaurantOrdering.Events.Infrastructure.Database;

/// <summary>Runs the in-process reactions to an event after it has been stored.</summary>
public interface IEventContextMiddleware
{
    Task HandleEventContextAddedAsync(EventContext eventContext);
}
