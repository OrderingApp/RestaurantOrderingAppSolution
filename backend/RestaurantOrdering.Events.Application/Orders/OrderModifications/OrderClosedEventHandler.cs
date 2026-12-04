using Domain;
using Infrastructure.Database;
using Microsoft.EntityFrameworkCore;
using RestaurantOrdering.Events.Domain.Orders.ModificationsOrder;

namespace RestaurantOrdering.Events.Application.Orders.OrderModifications;

/// <summary>Adds a closed order to the day's revenue and per-menu-item sales.</summary>
public class OrderClosedEventHandler(RestaurantOrderingContext restaurantOrderingContext)
{
    public async Task HandleEventAsync(OrderClosedEvent orderClosedEvent)
    {
        var today = RestaurantTime.Today;

        // The event carries only non-refunded payments and non-cancelled items (see the mapping).
        var totalAmount = orderClosedEvent.Payments.Sum(p => p.Amount);

        var dailyRevenue = await restaurantOrderingContext.SalesRevenues.FirstOrDefaultAsync(sr =>
            sr.Date == today
        );

        if (dailyRevenue != null)
            dailyRevenue.Amount += totalAmount;
        else
            await restaurantOrderingContext.SalesRevenues.AddAsync(
                new SalesRevenue { Amount = totalAmount, Date = today }
            );

        var soldCounts = orderClosedEvent
            .OrderItems.GroupBy(oi => oi.MenuItemId)
            .ToDictionary(g => g.Key, g => g.Count());

        var menuItemIds = soldCounts.Keys.ToList();
        var existingSales = await restaurantOrderingContext
            .MenuItemSales.Where(mi => menuItemIds.Contains(mi.MenuItemId) && mi.Date == today)
            .ToDictionaryAsync(mi => mi.MenuItemId);

        foreach (var (menuItemId, count) in soldCounts)
        {
            if (existingSales.TryGetValue(menuItemId, out var existingSale))
                existingSale.Amount += count;
            else
                await restaurantOrderingContext.MenuItemSales.AddAsync(
                    new MenuItemSale
                    {
                        Amount = count,
                        Date = today,
                        MenuItemId = menuItemId,
                    }
                );
        }

        await restaurantOrderingContext.SaveChangesAsync();
    }
}
