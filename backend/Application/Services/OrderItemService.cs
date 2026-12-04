using System.Net;
using Application.Contracts;
using Application.Dtos.Common;
using Application.Dtos.OrderItems;
using Application.Dtos.Orders;
using Application.Helpers;
using AutoMapper;
using Domain;
using Infrastructure.Database;
using Microsoft.EntityFrameworkCore;
using RestaurantOrdering.Events.Application.Contracts;
using RestaurantOrdering.Events.Domain.OrderItems;

namespace Application.Services;

/// <summary>
/// Every change to an order item recalculates the order total and payment status,
/// and is refused once the order is Closed or Cancelled.
/// </summary>
public class OrderItemService(
    RestaurantOrderingContext orderingContext,
    IEventHandlerService eventHandlerService,
    IMapper mapper
) : IOrderItemService
{
    public async Task<ResultDto<OrderReadDto>> AddOrderItemsToOrder(
        Guid orderId,
        List<OrderItemCreateDto> orderItemDtos
    )
    {
        var order = await LoadOrderAsync(orderId);

        if (order == null)
            return ResultDto<OrderReadDto>.Failure("Order not found.", HttpStatusCode.NotFound);

        order.EnsureOpen();

        var orderItems = await OrderCalculationHelper.PopulateOrderItemsAsync(
            orderingContext,
            orderItemDtos,
            orderId
        );

        // Add through the DbSet: items already have their Guid key, so if EF found them only
        // through the navigation it would treat them as existing rows and issue an UPDATE.
        await orderingContext.OrderItems.AddRangeAsync(orderItems);
        foreach (var item in orderItems.Where(item => !order.OrderItems.Contains(item)))
            order.OrderItems.Add(item);

        order.RecalculateTotals();

        await orderingContext.SaveChangesAsync();

        var orderItemsAddedEvent = mapper.Map<OrderItemAddedEvent>((orderId, orderItems));
        await eventHandlerService.HandleEventAsync(orderItemsAddedEvent);

        var updatedOrderDto = mapper.Map<OrderReadDto>(order);
        return ResultDto<OrderReadDto>.Success(updatedOrderDto, HttpStatusCode.OK);
    }

    public async Task<ResultDto<OrderItemReadDto>> GetOrderItem(Guid orderId, Guid id)
    {
        var orderItem = await orderingContext
            .OrderItems.AsNoTracking()
            .Include(oi => oi.MenuItem)
            .ThenInclude(mi => mi.MenuItemIngredientRels)
            .ThenInclude(rel => rel.Ingredient)
            .FirstOrDefaultAsync(oi => oi.Id == id && oi.OrderId == orderId);

        if (orderItem == null)
            return ResultDto<OrderItemReadDto>.Failure(
                "Order item not found.",
                HttpStatusCode.NotFound
            );

        var orderItemDto = mapper.Map<OrderItemReadDto>(orderItem);
        return ResultDto<OrderItemReadDto>.Success(orderItemDto, HttpStatusCode.OK);
    }

    public async Task<ResultDto<List<OrderItemsListDto>>> GetOrderItems(Guid orderId)
    {
        var orderItems = await orderingContext
            .OrderItems.AsNoTracking()
            .Where(oi => oi.OrderId == orderId)
            .Include(oi => oi.MenuItem)
            .OrderBy(oi => oi.Status == OrderItemStatus.Pending ? 0 : 1)
            .ToListAsync();

        var orderItemsDto = mapper.Map<List<OrderItemsListDto>>(orderItems);
        return ResultDto<List<OrderItemsListDto>>.Success(orderItemsDto, HttpStatusCode.OK);
    }

    public async Task<ResultDto<OrderItemReadDto>> UpdateOrderItem(
        Guid orderId,
        Guid id,
        OrderItemUpdateDto updateDto
    )
    {
        var order = await LoadOrderAsync(orderId);
        var orderItem = order?.OrderItems.FirstOrDefault(oi => oi.Id == id);

        if (order == null || orderItem == null)
            return ResultDto<OrderItemReadDto>.Failure(
                "Order item not found.",
                HttpStatusCode.NotFound
            );

        order.EnsureOpen();

        orderItem.SpecialInstructions = updateDto.SpecialInstructions;
        orderItem.Discount = updateDto.Discount ?? 0;

        var ingredients = await OrderCalculationHelper.LoadExtraIngredientsAsync(
            orderingContext,
            updateDto.ExtraIngredients
        );

        OrderCalculationHelper.ApplyIngredientChanges(
            orderItem,
            orderItem.MenuItem,
            updateDto.ExtraIngredients,
            updateDto.RemovedIngredientIds,
            ingredients
        );

        order.RecalculateTotals();

        await orderingContext.SaveChangesAsync();

        var orderItemUpdatedEvent = mapper.Map<OrderItemUpdatedEvent>(orderItem);
        await eventHandlerService.HandleEventAsync(orderItemUpdatedEvent);

        var updatedOrderItem = mapper.Map<OrderItemReadDto>(orderItem);
        return ResultDto<OrderItemReadDto>.Success(updatedOrderItem, HttpStatusCode.OK);
    }

    public async Task<ResultDto<bool>> UpdateOrderItemStatus(
        Guid orderId,
        Guid id,
        OrderItemStatus status
    )
    {
        var order = await LoadOrderAsync(orderId);
        var orderItem = order?.OrderItems.FirstOrDefault(oi => oi.Id == id);

        if (order == null || orderItem == null)
            return ResultDto<bool>.Failure("Order item not found.", HttpStatusCode.NotFound);

        order.EnsureOpen();

        var previousStatus = orderItem.Status;

        orderItem.Status = status;

        // Cancelled items are not charged, so the total can change.
        order.RecalculateTotals();

        await orderingContext.SaveChangesAsync();

        var orderItemStatusUpdatedEvent = mapper.Map<OrderItemStatusUpdatedEvent>(
            (orderItem, previousStatus)
        );
        await eventHandlerService.HandleEventAsync(orderItemStatusUpdatedEvent);

        return ResultDto<bool>.Success(true, HttpStatusCode.OK);
    }

    public async Task<ResultDto<bool>> DeleteOrderItem(Guid orderId, Guid id)
    {
        var order = await LoadOrderAsync(orderId);
        var orderItem = order?.OrderItems.FirstOrDefault(oi => oi.Id == id);

        if (order == null || orderItem == null)
            return ResultDto<bool>.Failure("Order item not found.", HttpStatusCode.NotFound);

        order.EnsureOpen();

        order.OrderItems.Remove(orderItem);
        orderingContext.OrderItems.Remove(orderItem);
        order.RecalculateTotals();

        await orderingContext.SaveChangesAsync();

        var orderItemDeletedEvent = mapper.Map<OrderItemDeletedEvent>(orderItem);
        await eventHandlerService.HandleEventAsync(orderItemDeletedEvent);

        return ResultDto<bool>.Success(true, HttpStatusCode.OK);
    }

    private Task<Order?> LoadOrderAsync(Guid orderId) =>
        orderingContext
            .Orders.Include(o => o.OrderItems)
            .ThenInclude(oi => oi.MenuItem)
            .ThenInclude(mi => mi.MenuItemIngredientRels)
            .ThenInclude(rel => rel.Ingredient)
            .FirstOrDefaultAsync(o => o.Id == orderId);
}
