using Microsoft.EntityFrameworkCore;
using RestaurantOrdering.Events.Domain;

namespace RestaurantOrdering.Events.Infrastructure.Database
{
    /// <summary>
    /// Plain event store. Dispatching events to handlers is done explicitly by
    /// EventHandlerService after the event is saved, so every event is handled exactly once.
    /// </summary>
    public class EventsDatabaseContext(DbContextOptions<EventsDatabaseContext> options)
        : DbContext(options)
    {
        public DbSet<EventContext> EventContexts { get; set; }
    }
}
