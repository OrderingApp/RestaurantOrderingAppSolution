using Domain;
using Infrastructure.Database;
using Microsoft.EntityFrameworkCore;

namespace Application.Helpers;

/// <summary>
/// One place that decides when a table is taken or free, so every order operation
/// (create, move, close, cancel, join, delete, change type) follows the same rule:
/// a table is free when it has no open (Ongoing or Completed) orders.
/// </summary>
public static class TableOccupancy
{
    public static Task<bool> HasOtherOpenOrdersAsync(
        RestaurantOrderingContext context,
        Guid tableId,
        Guid exceptOrderId
    ) =>
        context.Orders.AnyAsync(o =>
            o.TableId == tableId
            && o.Id != exceptOrderId
            && (o.Status == OrderStatus.Ongoing || o.Status == OrderStatus.Completed)
        );

    /// <summary>Marks the table Available if no other open order uses it.</summary>
    public static async Task ReleaseIfFreeAsync(
        RestaurantOrderingContext context,
        Guid? tableId,
        Guid exceptOrderId
    )
    {
        if (tableId is null)
            return;

        if (await HasOtherOpenOrdersAsync(context, tableId.Value, exceptOrderId))
            return;

        var table = await context.Tables.FindAsync(tableId.Value);
        if (table is null)
            return;

        table.Status = TableStatus.Available;
        table.ActiveSince = null;
    }

    public static void Occupy(Table table, bool hasPendingItems)
    {
        table.ActiveSince ??= RestaurantTime.Now;
        table.Status = hasPendingItems ? TableStatus.PendingServingOrderItems : TableStatus.Ongoing;
    }

    public static async Task<Table> GetUsableTableAsync(RestaurantOrderingContext context, Guid tableId)
    {
        var table = await context.Tables.FirstOrDefaultAsync(t => t.Id == tableId);

        if (table is null || table.IsDeleted || !table.IsUsed)
            throw new BusinessRuleException("Specified table does not exist.");

        return table;
    }
}
