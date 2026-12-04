using System.Net;
using RestaurantOrdering.Tests.TestData;
using Application.Dtos.OrderItems;
using Application.Dtos.Orders;
using Application.Services;
using AutoMapper;
using Domain;
using FluentAssertions;
using Infrastructure.Database;
using Microsoft.EntityFrameworkCore;
using Moq;
using RestaurantOrdering.Events.Application.Contracts;

namespace RestaurantOrdering.Tests.Application.Services;

/// <summary>
/// Regression tests for order rules that used to be broken: totals not recalculated after
/// item changes, closing unpaid orders through the status endpoint, and tables left occupied.
/// </summary>
public class OrderRulesTests
{
    private readonly RestaurantOrderingContext _dbContext;
    private readonly OrderService _orderService;
    private readonly OrderItemService _orderItemService;

    public OrderRulesTests()
    {
        var options = new DbContextOptionsBuilder<RestaurantOrderingContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;

        _dbContext = new RestaurantOrderingContext(options);
        var events = new Mock<IEventHandlerService>();
        var mapper = new Mock<IMapper>();
        mapper.Setup(m => m.Map<OrderReadDto>(It.IsAny<Order>())).Returns(new OrderReadDto());
        mapper
            .Setup(m => m.Map<OrderItemReadDto>(It.IsAny<OrderItem>()))
            .Returns(new OrderItemReadDto());

        _orderService = new OrderService(_dbContext, events.Object, mapper.Object);
        _orderItemService = new OrderItemService(_dbContext, events.Object, mapper.Object);
    }

    private async Task<(Order order, Table table)> SeedDineInOrderAsync(params decimal[] prices)
    {
        var table = TableTestData.CreateOngoingTable();
        var menuItem = MenuItemTestData.CreateMenuItem(price: 30);
        var order = OrderTestData.CreateOrder(tableId: table.Id, totalAmount: 0);

        foreach (var price in prices)
            order.OrderItems.Add(
                OrderItemTestData.CreateOrderItem(
                    orderId: order.Id,
                    menuItemId: menuItem.Id,
                    price: price
                )
            );
        order.RecalculateTotals();

        await _dbContext.Tables.AddAsync(table);
        await _dbContext.MenuItems.AddAsync(menuItem);
        await _dbContext.Orders.AddAsync(order);
        await _dbContext.SaveChangesAsync();

        return (order, table);
    }

    [Fact]
    public async Task UpdateOrderItem_RecalculatesOrderTotal()
    {
        var (order, _) = await SeedDineInOrderAsync(30, 30);
        var item = order.OrderItems[0];

        var result = await _orderItemService.UpdateOrderItem(
            order.Id,
            item.Id,
            new OrderItemUpdateDto { Discount = 50 }
        );

        result.IsSuccess.Should().BeTrue();
        (await _dbContext.Orders.FindAsync(order.Id))!.TotalAmount.Should().Be(45m);
    }

    [Fact]
    public async Task DeleteOrderItem_RecalculatesOrderTotal()
    {
        var (order, _) = await SeedDineInOrderAsync(30, 20);

        var result = await _orderItemService.DeleteOrderItem(order.Id, order.OrderItems[0].Id);

        result.IsSuccess.Should().BeTrue();
        (await _dbContext.Orders.FindAsync(order.Id))!.TotalAmount.Should().Be(20m);
    }

    [Fact]
    public async Task CancellingAnItem_RemovesItFromTheTotal()
    {
        var (order, _) = await SeedDineInOrderAsync(30, 20);

        await _orderItemService.UpdateOrderItemStatus(
            order.Id,
            order.OrderItems[1].Id,
            OrderItemStatus.Cancelled
        );

        (await _dbContext.Orders.FindAsync(order.Id))!.TotalAmount.Should().Be(30m);
    }

    [Fact]
    public async Task ItemChanges_AreRefused_OnClosedOrders()
    {
        var (order, _) = await SeedDineInOrderAsync(30);
        order.Status = OrderStatus.Closed;
        await _dbContext.SaveChangesAsync();

        var act = async () => await _orderItemService.DeleteOrderItem(order.Id, order.OrderItems[0].Id);

        await act.Should().ThrowAsync<BusinessRuleException>();
    }

    [Fact]
    public async Task UpdateOrderStatus_ToClosed_IsRefused_WhenUnpaid()
    {
        var (order, table) = await SeedDineInOrderAsync(30);

        var act = async () => await _orderService.UpdateOrderStatus(order.Id, OrderStatus.Closed);

        await act.Should()
            .ThrowAsync<BusinessRuleException>()
            .WithMessage("Order cannot be closed until it is fully paid.");
        order.Status.Should().Be(OrderStatus.Ongoing);
        table.Status.Should().Be(TableStatus.Ongoing);
    }

    [Fact]
    public async Task UpdateOrderStatus_FromClosed_IsRefused()
    {
        var (order, _) = await SeedDineInOrderAsync(30);
        order.Status = OrderStatus.Closed;
        await _dbContext.SaveChangesAsync();

        var act = async () => await _orderService.UpdateOrderStatus(order.Id, OrderStatus.Ongoing);

        await act.Should().ThrowAsync<BusinessRuleException>();
    }

    [Fact]
    public async Task CancellingAnOrder_FreesTheTable()
    {
        var (order, table) = await SeedDineInOrderAsync(30);

        var result = await _orderService.UpdateOrderStatus(order.Id, OrderStatus.Cancelled);

        result.IsSuccess.Should().BeTrue();
        table.Status.Should().Be(TableStatus.Available);
        table.ActiveSince.Should().BeNull();
    }

    [Fact]
    public async Task CancelledOrders_DoNotKeepTheTableOccupied()
    {
        var (order, table) = await SeedDineInOrderAsync(30);
        var cancelled = OrderTestData.CreateOrder(tableId: table.Id, status: OrderStatus.Cancelled);
        await _dbContext.Orders.AddAsync(cancelled);
        order.PaidAmount = order.TotalAmount;
        await _dbContext.SaveChangesAsync();

        await _orderService.CloseOrder(order.Id);

        table.Status.Should().Be(TableStatus.Available);
    }

    [Fact]
    public async Task CancellingAnOrder_IsRefused_WhenItHasPayments()
    {
        var (order, _) = await SeedDineInOrderAsync(30);
        order.PaidAmount = 10;
        await _dbContext.SaveChangesAsync();

        var act = async () => await _orderService.UpdateOrderStatus(order.Id, OrderStatus.Cancelled);

        await act.Should().ThrowAsync<BusinessRuleException>();
    }

    [Fact]
    public async Task DeleteOrder_WithPayments_ReturnsConflict()
    {
        var (order, _) = await SeedDineInOrderAsync(30);
        var payment = PaymentTestData.CreatePayment(orderId: order.Id, amount: 10);
        await _dbContext.Payments.AddAsync(payment);
        await _dbContext.SaveChangesAsync();

        var result = await _orderService.DeleteOrder(order.Id);

        result.IsSuccess.Should().BeFalse();
        result.HttpStatusCode.Should().Be(HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task DeleteOrder_FreesTheTable()
    {
        var (order, table) = await SeedDineInOrderAsync(30);

        await _orderService.DeleteOrder(order.Id);

        table.Status.Should().Be(TableStatus.Available);
    }

    [Fact]
    public async Task ApplyOrderDiscount_IsAPercentage_AndUpdatesPaymentStatus()
    {
        var (order, _) = await SeedDineInOrderAsync(30, 30);
        order.PaidAmount = 54;
        await _dbContext.SaveChangesAsync();

        await _orderService.ApplyOrderDiscount(order.Id, 10);

        order.TotalAmount.Should().Be(54m);
        order.PaymentStatus.Should().Be(PaymentStatus.Paid);
    }
}
