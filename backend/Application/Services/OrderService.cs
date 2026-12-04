using System.Net;
using Application.Contracts;
using Application.Dtos.Common;
using Application.Dtos.Orders;
using Application.Dtos.Orders.OrderDelivery;
using Application.Dtos.Orders.OrderDineIn;
using Application.Dtos.Orders.OrderTakeAway;
using Application.Helpers;
using AutoMapper;
using Domain;
using Infrastructure.Database;
using Microsoft.EntityFrameworkCore;
using RestaurantOrdering.Events.Application.Contracts;
using RestaurantOrdering.Events.Domain.Orders.CreatingOrder;
using RestaurantOrdering.Events.Domain.Orders.DeleteOrder;
using RestaurantOrdering.Events.Domain.Orders.DiscountsOrder;
using RestaurantOrdering.Events.Domain.Orders.ModificationsOrder;
using RestaurantOrdering.Events.Domain.Orders.PaymentsOrder;

namespace Application.Services;

public class OrderService(
    RestaurantOrderingContext orderingContext,
    IEventHandlerService eventHandlerService,
    IMapper mapper
) : IOrderService
{
    public async Task<ResultDto<OrderReadDto>> CreateDineInOrder(
        DineInOrderCreateDto dineInOrderDto
    )
    {
        var table = await orderingContext.Tables.FirstOrDefaultAsync(t =>
            t.Id == dineInOrderDto.TableId
        );

        if (table == null || table.IsDeleted || !table.IsUsed)
            return ResultDto<OrderReadDto>.Failure(
                "Specified table does not exist.",
                HttpStatusCode.BadRequest
            );

        var dineInOrder = mapper.Map<Order>(dineInOrderDto);

        dineInOrder.OrderItems = await OrderCalculationHelper.PopulateOrderItemsAsync(
            orderingContext,
            dineInOrderDto.OrderItems,
            dineInOrder.Id
        );

        dineInOrder.RecalculateTotals();

        TableOccupancy.Occupy(table, hasPendingItems: dineInOrder.OrderItems.Any());

        var result = await orderingContext.Orders.AddAsync(dineInOrder);
        await orderingContext.SaveChangesAsync();

        var createdOrderDto = mapper.Map<OrderReadDto>(dineInOrder);

        var orderCreatedEvent = mapper.Map<DineInOrderCreatedEvent>(result.Entity);
        await eventHandlerService.HandleEventAsync(orderCreatedEvent);

        return ResultDto<OrderReadDto>.Success(createdOrderDto, HttpStatusCode.Created);
    }

    public async Task<ResultDto<OrderReadDto>> CreateTakeawayOrder(
        TakeawayOrderCreateDto takeawayOrderDto
    )
    {
        var takeawayOrder = mapper.Map<Order>(takeawayOrderDto);

        TrackNewCustomerInformation(takeawayOrder);

        takeawayOrder.OrderItems = await OrderCalculationHelper.PopulateOrderItemsAsync(
            orderingContext,
            takeawayOrderDto.OrderItems,
            takeawayOrder.Id
        );

        takeawayOrder.RecalculateTotals();

        var result = await orderingContext.Orders.AddAsync(takeawayOrder);
        await orderingContext.SaveChangesAsync();

        var orderReadDto = mapper.Map<OrderReadDto>(takeawayOrder);

        var orderCreatedEvent = mapper.Map<TakeawayOrderCreatedEvent>(result.Entity);
        await eventHandlerService.HandleEventAsync(orderCreatedEvent);

        return ResultDto<OrderReadDto>.Success(orderReadDto, HttpStatusCode.Created);
    }

    public async Task<ResultDto<OrderReadDto>> CreateDeliveryOrder(
        DeliveryOrderCreateDto deliveryOrderDto
    )
    {
        var deliveryOrder = mapper.Map<Order>(deliveryOrderDto);

        TrackNewCustomerInformation(deliveryOrder);

        deliveryOrder.OrderItems = await OrderCalculationHelper.PopulateOrderItemsAsync(
            orderingContext,
            deliveryOrderDto.OrderItems,
            deliveryOrder.Id
        );

        deliveryOrder.RecalculateTotals();

        var result = await orderingContext.Orders.AddAsync(deliveryOrder);
        await orderingContext.SaveChangesAsync();

        var orderReadDto = mapper.Map<OrderReadDto>(deliveryOrder);

        var orderCreatedEvent = mapper.Map<DeliveryOrderCreatedEvent>(result.Entity);
        await eventHandlerService.HandleEventAsync(orderCreatedEvent);

        return ResultDto<OrderReadDto>.Success(orderReadDto, HttpStatusCode.Created);
    }

    public async Task<ResultDto<OrderReadDto>> GetOrder(Guid id)
    {
        var order = await ReadOrdersQuery().FirstOrDefaultAsync(o => o.Id == id);

        if (order == null)
            return ResultDto<OrderReadDto>.Failure("Order not found", HttpStatusCode.NotFound);

        return ResultDto<OrderReadDto>.Success(mapper.Map<OrderReadDto>(order), HttpStatusCode.OK);
    }

    public async Task<ResultDto<List<OrderReadDto>>> GetOrders(OrderStatus? orderStatus)
    {
        var query = ReadOrdersQuery();

        if (orderStatus.HasValue)
            query = query.Where(o => o.Status == orderStatus.Value);

        var orders = await query.ToListAsync();

        return ResultDto<List<OrderReadDto>>.Success(
            mapper.Map<List<OrderReadDto>>(orders),
            HttpStatusCode.OK
        );
    }

    public async Task<ResultDto<List<NonDineInOrderSummaryDto>>> GetOngoingAndClosedNonDineInOrders(
        OrderType orderType,
        IReadOnlyCollection<OrderStatus> statuses,
        IReadOnlyCollection<PaymentStatus>? paymentStatuses,
        DateTime? date = null
    )
    {
        if (orderType is not (OrderType.Delivery or OrderType.Takeaway))
            return ResultDto<List<NonDineInOrderSummaryDto>>.Failure(
                "Invalid order type. Only 'Delivery' and 'Takeaway' types are allowed.",
                HttpStatusCode.BadRequest
            );

        var day = (date ?? RestaurantTime.Now).Date;
        var nextDay = day.AddDays(1);

        var statusArr = statuses?.ToArray() ?? Array.Empty<OrderStatus>();
        var closedOnly = statusArr.Length == 1 && statusArr[0] == OrderStatus.Closed;

        // Base + projection with computed DueAt (ExpectedOrderCompletion ?? CreatedAt)
        var q = orderingContext
            .Orders.AsNoTracking()
            .Where(o => o.Type == orderType && statusArr.Contains(o.Status))
            .Select(o => new
            {
                Order = o,
                DueAt = (
                    o.CustomerInformation != null
                        ? (DateTime?)(o.CustomerInformation.ExpectedOrderCompletion)
                        : null
                ) ?? o.CreatedAt,
            });

        q = q.Where(x => x.DueAt >= day && x.DueAt < nextDay);

        if (paymentStatuses != null && paymentStatuses.Any())
        {
            var paymentStatusArr = paymentStatuses.ToArray();
            q = q.Where(x => paymentStatusArr.Contains(x.Order.PaymentStatus));
        }

        // Sort: closed -> newest; else -> by DueAt
        q = closedOnly
            ? q.OrderByDescending(x => x.Order.CreatedAt).ThenByDescending(x => x.Order.Id)
            : q.OrderBy(x => x.DueAt).ThenBy(x => x.Order.Id);

        var dtos = await q.Select(x => new NonDineInOrderSummaryDto
            {
                Id = x.Order.Id,
                CreatedAt = x.Order.CreatedAt,
                ExpectedOrderCompletion = x.DueAt,
                TotalAmount = x.Order.TotalAmount,
                PaidAmount = x.Order.PaidAmount,
                PaymentStatus = x.Order.PaymentStatus.ToString(),
                OrderStatus = x.Order.Status.ToString(),
                OrderType = x.Order.Type.ToString(),
                PhoneNumber =
                    x.Order.CustomerInformation != null
                        ? x.Order.CustomerInformation.PhoneNumber
                        : null,
                Address =
                    x.Order.CustomerInformation != null ? x.Order.CustomerInformation.Address : null,
            })
            .ToListAsync();

        return ResultDto<List<NonDineInOrderSummaryDto>>.Success(dtos, HttpStatusCode.OK);
    }

    public async Task<ResultDto<List<OrderSummaryDto>>> GetOngoingOrdersForTable(Guid tableId)
    {
        var ongoingOrders = await orderingContext
            .Orders.AsNoTracking()
            .Where(o => o.TableId == tableId && o.Status == OrderStatus.Ongoing)
            .Include(o => o.OrderItems)
            .ThenInclude(oi => oi.MenuItem)
            .ToListAsync();

        if (!ongoingOrders.Any())
            return ResultDto<List<OrderSummaryDto>>.Failure(
                "No ongoing orders found for this table.",
                HttpStatusCode.NotFound
            );

        return ResultDto<List<OrderSummaryDto>>.Success(
            mapper.Map<List<OrderSummaryDto>>(ongoingOrders),
            HttpStatusCode.OK
        );
    }

    public async Task<ResultDto<OrderReadDto>> ApplyOrderDiscount(
        Guid id,
        decimal discountPercentage
    )
    {
        var order = await orderingContext
            .Orders.Include(o => o.OrderItems)
            .FirstOrDefaultAsync(o => o.Id == id);

        if (order == null)
            return ResultDto<OrderReadDto>.Failure("Order not found.", HttpStatusCode.NotFound);

        if (discountPercentage < 0 || discountPercentage > 100)
            return ResultDto<OrderReadDto>.Failure(
                "Invalid discount percentage.",
                HttpStatusCode.BadRequest
            );

        order.EnsureOpen();
        order.ApplyDiscount(discountPercentage);

        await orderingContext.SaveChangesAsync();

        var updatedOrder = mapper.Map<OrderReadDto>(order);

        var orderDiscountEvent = mapper.Map<OrderDiscountAppliedEvent>(order);
        await eventHandlerService.HandleEventAsync(orderDiscountEvent);

        return ResultDto<OrderReadDto>.Success(updatedOrder, HttpStatusCode.OK);
    }

    public async Task<ResultDto<OrderReadDto>> ChangeOrderTable(Guid id, Guid newTableId)
    {
        var order = await orderingContext
            .Orders.Include(o => o.Table)
            .Include(o => o.OrderItems)
            .FirstOrDefaultAsync(o => o.Id == id);

        if (order == null)
            return ResultDto<OrderReadDto>.Failure("Order not found.", HttpStatusCode.NotFound);

        if (order.TableId == null)
            return ResultDto<OrderReadDto>.Failure(
                "This order is not associated with a table.",
                HttpStatusCode.BadRequest
            );

        order.EnsureOpen();

        if (order.TableId == newTableId)
            return ResultDto<OrderReadDto>.Failure(
                "The order is already at the specified table.",
                HttpStatusCode.BadRequest
            );

        var newTable = await orderingContext.Tables.FirstOrDefaultAsync(t => t.Id == newTableId);

        if (newTable == null || newTable.IsDeleted || !newTable.IsUsed)
            return ResultDto<OrderReadDto>.Failure(
                "Specified table does not exist.",
                HttpStatusCode.BadRequest
            );

        if (await TableOccupancy.HasOtherOpenOrdersAsync(orderingContext, newTableId, order.Id))
            return ResultDto<OrderReadDto>.Failure(
                "The specified table is currently occupied.",
                HttpStatusCode.Conflict
            );

        await TableOccupancy.ReleaseIfFreeAsync(orderingContext, order.TableId, order.Id);

        TableOccupancy.Occupy(
            newTable,
            hasPendingItems: order.OrderItems.Any(oi => oi.Status == OrderItemStatus.Pending)
        );
        order.TableId = newTableId;
        order.Table = newTable;

        await orderingContext.SaveChangesAsync();

        var updatedOrderDto = mapper.Map<OrderReadDto>(order);

        var orderTableChangeEvent = mapper.Map<OrderTableChangedEvent>(order);
        await eventHandlerService.HandleEventAsync(orderTableChangeEvent);

        return ResultDto<OrderReadDto>.Success(updatedOrderDto, HttpStatusCode.OK);
    }

    public async Task<ResultDto<OrderReadDto>> CloseOrder(Guid id)
    {
        var order = await LoadOrderForStatusChangeAsync(id);

        if (order == null)
            return ResultDto<OrderReadDto>.Failure("Order not found.", HttpStatusCode.NotFound);

        if (order.Status == OrderStatus.Closed)
            return ResultDto<OrderReadDto>.Failure(
                "Order is already closed.",
                HttpStatusCode.BadRequest
            );

        await CloseLoadedOrderAsync(order);
        await orderingContext.SaveChangesAsync();

        await eventHandlerService.HandleEventAsync(mapper.Map<OrderClosedEvent>(order));

        return ResultDto<OrderReadDto>.Success(mapper.Map<OrderReadDto>(order), HttpStatusCode.OK);
    }

    /// <summary>
    /// Allowed transitions: Ongoing &lt;-&gt; Completed, any open status -&gt; Closed (only when fully paid)
    /// or Cancelled (only when nothing is paid). Closed and Cancelled are final.
    /// </summary>
    public async Task<ResultDto<OrderReadDto>> UpdateOrderStatus(Guid id, OrderStatus newStatus)
    {
        var order = await LoadOrderForStatusChangeAsync(id);

        if (order == null)
            return ResultDto<OrderReadDto>.Failure("Order not found", HttpStatusCode.NotFound);

        if (order.Status == newStatus)
            return ResultDto<OrderReadDto>.Failure(
                $"Order is already {newStatus}.",
                HttpStatusCode.BadRequest
            );

        order.EnsureOpen();

        var previousOrderStatus = order.Status;

        switch (newStatus)
        {
            case OrderStatus.Closed:
                await CloseLoadedOrderAsync(order);
                break;

            case OrderStatus.Cancelled:
                if (order.PaidAmount > 0)
                    throw new BusinessRuleException(
                        "Order has payments. Refund them before cancelling the order."
                    );

                order.Status = OrderStatus.Cancelled;
                await TableOccupancy.ReleaseIfFreeAsync(orderingContext, order.TableId, order.Id);
                break;

            case OrderStatus.Ongoing:
            case OrderStatus.Completed:
                order.Status = newStatus;
                break;

            default:
                return ResultDto<OrderReadDto>.Failure(
                    "Invalid order status.",
                    HttpStatusCode.BadRequest
                );
        }

        await orderingContext.SaveChangesAsync();

        await eventHandlerService.HandleEventAsync(
            mapper.Map<OrderStatusChangedEvent>((order, previousOrderStatus))
        );

        if (newStatus == OrderStatus.Closed)
            await eventHandlerService.HandleEventAsync(mapper.Map<OrderClosedEvent>(order));

        return ResultDto<OrderReadDto>.Success(mapper.Map<OrderReadDto>(order), HttpStatusCode.OK);
    }

    public async Task<ResultDto<OrderReadDto>> UpdateOrderType(
        Guid id,
        OrderUpdateTypeDto updateTypeDto
    )
    {
        var order = await orderingContext
            .Orders.Include(o => o.OrderItems)
            .Include(o => o.CustomerInformation)
            .FirstOrDefaultAsync(o => o.Id == id);

        if (order == null)
            return ResultDto<OrderReadDto>.Failure("Order not found.", HttpStatusCode.NotFound);

        if (order.Type == updateTypeDto.NewOrderType)
            return ResultDto<OrderReadDto>.Failure(
                "Order type is already set to the requested type.",
                HttpStatusCode.BadRequest
            );

        order.EnsureOpen();

        var previousOrderType = order.Type;
        var previousTableId = order.TableId;

        switch (updateTypeDto.NewOrderType)
        {
            case OrderType.DineIn:
                await HandleDineInTransition(order, updateTypeDto.TableId);
                break;

            case OrderType.Takeaway:
                HandleTakeawayTransition(
                    order,
                    updateTypeDto.PhoneNumber,
                    updateTypeDto.AdditionalInstructions
                );
                break;

            case OrderType.Delivery:
                HandleDeliveryTransition(
                    order,
                    updateTypeDto.PhoneNumber,
                    updateTypeDto.AdditionalInstructions,
                    updateTypeDto.Address
                );
                break;

            default:
                return ResultDto<OrderReadDto>.Failure(
                    "Invalid order type.",
                    HttpStatusCode.BadRequest
                );
        }

        if (previousTableId.HasValue && previousTableId != order.TableId)
            await TableOccupancy.ReleaseIfFreeAsync(orderingContext, previousTableId, order.Id);

        order.Type = updateTypeDto.NewOrderType;
        order.RecalculateTotals();

        await orderingContext.SaveChangesAsync();

        var orderTypeChangeEvent = mapper.Map<OrderTypeChangeEvent>((order, previousOrderType));
        await eventHandlerService.HandleEventAsync(orderTypeChangeEvent);

        return ResultDto<OrderReadDto>.Success(mapper.Map<OrderReadDto>(order), HttpStatusCode.OK);
    }

    public async Task<ResultDto<OrderReadDto>> SplitOrder(Guid id, MoveOrderItemsDto splitOrderDto)
    {
        var originalOrder = await LoadOrderWithItemsAndPaymentsAsync(id);

        if (originalOrder == null)
            return ResultDto<OrderReadDto>.Failure("Order not found.", HttpStatusCode.NotFound);

        originalOrder.EnsureOpen();

        if (originalOrder.Payments.Any())
            return ResultDto<OrderReadDto>.Failure(
                "Order cannot be split after payments have been made.",
                HttpStatusCode.BadRequest
            );

        var createdOrders = new List<Order>();

        foreach (var group in splitOrderDto.SplitGroups)
        {
            var itemsToMove = originalOrder
                .OrderItems.Where(oi => group.OrderItemIds.Contains(oi.Id))
                .ToList();

            if (!itemsToMove.Any())
                continue;

            var newOrder = mapper.Map<Order, Order>(originalOrder);
            newOrder.Id = Guid.NewGuid();
            newOrder.CreatedAt = RestaurantTime.Now;
            newOrder.PaidAmount = 0;
            // The delivery fee and the customer details stay on the original order.
            newOrder.DeliveryPrice = null;
            newOrder.CustomerInformationId = null;
            newOrder.OrderItems = mapper.Map<List<OrderItem>>(itemsToMove);
            newOrder.RecalculateTotals();

            originalOrder.OrderItems.RemoveAll(oi => group.OrderItemIds.Contains(oi.Id));

            await orderingContext.Orders.AddAsync(newOrder);
            createdOrders.Add(newOrder);
        }

        originalOrder.RecalculateTotals();
        await orderingContext.SaveChangesAsync();

        foreach (var order in createdOrders)
        {
            var orderSplitEvent = mapper.Map<OrderSplitEvent>(order);
            await eventHandlerService.HandleEventAsync(orderSplitEvent);
        }

        return ResultDto<OrderReadDto>.Success(null, HttpStatusCode.Created);
    }

    public async Task<ResultDto<OrderReadDto>> JoinOrder(Guid sourceOrderId, Guid targetOrderId)
    {
        if (sourceOrderId == targetOrderId)
            return ResultDto<OrderReadDto>.Failure(
                "An order cannot be joined with itself.",
                HttpStatusCode.BadRequest
            );

        var sourceOrder = await LoadOrderWithItemsAndPaymentsAsync(sourceOrderId);
        var targetOrder = await LoadOrderWithItemsAndPaymentsAsync(targetOrderId);

        if (sourceOrder == null || targetOrder == null)
            return ResultDto<OrderReadDto>.Failure(
                "One or both orders not found.",
                HttpStatusCode.NotFound
            );

        sourceOrder.EnsureOpen();
        targetOrder.EnsureOpen();

        if (sourceOrder.Payments.Any() || targetOrder.Payments.Any())
            return ResultDto<OrderReadDto>.Failure(
                "Orders cannot be joined after payments have been made.",
                HttpStatusCode.BadRequest
            );

        MoveItems(sourceOrder, targetOrder, sourceOrder.OrderItems.ToList());
        targetOrder.RecalculateTotals();

        await TableOccupancy.ReleaseIfFreeAsync(orderingContext, sourceOrder.TableId, sourceOrder.Id);

        orderingContext.Orders.Remove(sourceOrder);
        await orderingContext.SaveChangesAsync();

        var orderJoinEvent = mapper.Map<OrderJoinEvent>(targetOrder);
        await eventHandlerService.HandleEventAsync(orderJoinEvent);

        return ResultDto<OrderReadDto>.Success(null, HttpStatusCode.OK);
    }

    public async Task<ResultDto<OrderReadDto>> MoveOrderItems(
        Guid sourceOrderId,
        Guid targetOrderId,
        SplitOrderGroupDto moveOrderItemsDto
    )
    {
        if (sourceOrderId == targetOrderId)
            return ResultDto<OrderReadDto>.Failure(
                "Source and target order must be different.",
                HttpStatusCode.BadRequest
            );

        var sourceOrder = await LoadOrderWithItemsAndPaymentsAsync(sourceOrderId);
        var targetOrder = await LoadOrderWithItemsAndPaymentsAsync(targetOrderId);

        if (sourceOrder == null || targetOrder == null)
            return ResultDto<OrderReadDto>.Failure(
                "One or both orders not found.",
                HttpStatusCode.NotFound
            );

        sourceOrder.EnsureOpen();
        targetOrder.EnsureOpen();

        if (sourceOrder.Payments.Any() || targetOrder.Payments.Any())
            return ResultDto<OrderReadDto>.Failure(
                "Cannot move items after payments have been made.",
                HttpStatusCode.BadRequest
            );

        var itemsToMove = sourceOrder
            .OrderItems.Where(oi => moveOrderItemsDto.OrderItemIds.Contains(oi.Id))
            .ToList();

        if (!itemsToMove.Any())
            return ResultDto<OrderReadDto>.Failure(
                "No valid items selected for moving.",
                HttpStatusCode.BadRequest
            );

        MoveItems(sourceOrder, targetOrder, itemsToMove);

        sourceOrder.RecalculateTotals();
        targetOrder.RecalculateTotals();

        await orderingContext.SaveChangesAsync();

        var orderMoveEvent = mapper.Map<OrderItemsMovedEvent>(
            (sourceOrder, targetOrder.Id, moveOrderItemsDto.OrderItemIds)
        );
        await eventHandlerService.HandleEventAsync(orderMoveEvent);

        return ResultDto<OrderReadDto>.Success(null, HttpStatusCode.OK);
    }

    public async Task<ResultDto<bool>> DeleteOrder(Guid id)
    {
        var orderToDelete = await orderingContext
            .Orders.Include(o => o.OrderItems)
            .Include(o => o.Payments)
            .FirstOrDefaultAsync(o => o.Id == id);

        if (orderToDelete == null)
            return ResultDto<bool>.Failure("order not found", HttpStatusCode.NotFound);

        if (orderToDelete.Payments.Any())
            return ResultDto<bool>.Failure(
                "Order has payments and cannot be deleted. Cancel it instead.",
                HttpStatusCode.Conflict
            );

        await TableOccupancy.ReleaseIfFreeAsync(
            orderingContext,
            orderToDelete.TableId,
            orderToDelete.Id
        );

        orderingContext.Orders.Remove(orderToDelete);
        await orderingContext.SaveChangesAsync();

        var orderDeletedEvent = new OrderDeletedEvent { OrderId = id };
        await eventHandlerService.HandleEventAsync(orderDeletedEvent);

        return ResultDto<bool>.Success(true, HttpStatusCode.OK);
    }

    private IQueryable<Order> ReadOrdersQuery() =>
        orderingContext
            .Orders.AsNoTracking()
            .AsSplitQuery()
            .Include(o => o.OrderItems)
            .ThenInclude(oi => oi.MenuItem)
            .ThenInclude(mi => mi.MenuItemIngredientRels)
            .ThenInclude(rel => rel.Ingredient)
            .Include(o => o.CustomerInformation);

    private Task<Order?> LoadOrderWithItemsAndPaymentsAsync(Guid id) =>
        orderingContext
            .Orders.Include(o => o.OrderItems)
            .ThenInclude(oi => oi.MenuItem)
            .Include(o => o.Payments)
            .FirstOrDefaultAsync(o => o.Id == id);

    private Task<Order?> LoadOrderForStatusChangeAsync(Guid id) =>
        orderingContext
            .Orders.Include(o => o.OrderItems)
            .Include(o => o.Payments)
            .Include(o => o.Table)
            .FirstOrDefaultAsync(o => o.Id == id);

    /// <summary>Closes an open, fully paid order and frees its table. Does not save.</summary>
    private async Task CloseLoadedOrderAsync(Order order)
    {
        order.EnsureOpen();

        if (order.RemainingAmount > 0)
            throw new BusinessRuleException("Order cannot be closed until it is fully paid.");

        order.Status = OrderStatus.Closed;

        await TableOccupancy.ReleaseIfFreeAsync(orderingContext, order.TableId, order.Id);
    }

    /// <summary>
    /// Re-parents items to the target order. Setting the navigation and the FK explicitly and
    /// running DetectChanges keeps EF from treating moved items as orphans of the source order.
    /// </summary>
    private void MoveItems(Order source, Order target, List<OrderItem> items)
    {
        foreach (var item in items)
        {
            item.Order = target;
            item.OrderId = target.Id;
            if (!target.OrderItems.Contains(item))
                target.OrderItems.Add(item);
        }

        orderingContext.ChangeTracker.DetectChanges();
        source.OrderItems.RemoveAll(items.Contains);
    }

    private void TrackNewCustomerInformation(Order order)
    {
        if (order.CustomerInformation == null)
            return;

        orderingContext.Entry(order.CustomerInformation).State = EntityState.Added;
        order.CustomerInformationId = order.CustomerInformation.Id;
    }

    private async Task HandleDineInTransition(Order order, Guid? tableId)
    {
        if (tableId == null)
            throw new BusinessRuleException("TableId is required for Dine-In orders.");

        var table = await TableOccupancy.GetUsableTableAsync(orderingContext, tableId.Value);

        if (order.CustomerInformation != null)
        {
            orderingContext.CustomerInformation.Remove(order.CustomerInformation);
            order.CustomerInformation = null;
            order.CustomerInformationId = null;
        }

        order.TableId = tableId;
        order.DeliveryPrice = null;
        TableOccupancy.Occupy(
            table,
            hasPendingItems: order.OrderItems.Any(oi => oi.Status == OrderItemStatus.Pending)
        );
    }

    private void HandleTakeawayTransition(
        Order order,
        string? phoneNumber,
        string? additionalInstructions
    )
    {
        if (string.IsNullOrWhiteSpace(phoneNumber))
            throw new BusinessRuleException("PhoneNumber is required for Takeaway orders.");

        order.TableId = null;
        order.DeliveryPrice = null;

        UpdateCustomerInformation(order, phoneNumber, additionalInstructions, null);
    }

    private void HandleDeliveryTransition(
        Order order,
        string? phoneNumber,
        string? additionalInstructions,
        string? address
    )
    {
        if (string.IsNullOrWhiteSpace(phoneNumber))
            throw new BusinessRuleException("PhoneNumber is required for Delivery orders.");

        if (string.IsNullOrWhiteSpace(address))
            throw new BusinessRuleException("Address is required for Delivery orders.");

        order.TableId = null;

        UpdateCustomerInformation(order, phoneNumber, additionalInstructions, address);
    }

    private void UpdateCustomerInformation(
        Order order,
        string phoneNumber,
        string? additionalInstructions,
        string? address
    )
    {
        if (order.CustomerInformation == null)
        {
            order.CustomerInformation = new CustomerInformation
            {
                OrderId = order.Id,
                PhoneNumber = phoneNumber,
                AdditionalInstructions = additionalInstructions,
                Address = address,
                OrderCompletionType = OrderCompletionType.Immediate,
                ExpectedOrderCompletion = null,
            };
            orderingContext.CustomerInformation.Add(order.CustomerInformation);
        }
        else
        {
            order.CustomerInformation.PhoneNumber = phoneNumber;
            order.CustomerInformation.AdditionalInstructions = additionalInstructions;
            order.CustomerInformation.Address = address;
        }
    }
}
