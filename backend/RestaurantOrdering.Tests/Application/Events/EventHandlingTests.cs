using Domain;
using FluentAssertions;
using Infrastructure.Database;
using Microsoft.EntityFrameworkCore;
using Moq;
using RestaurantOrdering.Events.Application;
using RestaurantOrdering.Events.Application.Orders.OrderModifications;
using RestaurantOrdering.Events.Application.Payments;
using RestaurantOrdering.Events.Domain;
using RestaurantOrdering.Events.Domain.Orders.ModificationsOrder;
using RestaurantOrdering.Events.Domain.Payments;
using RestaurantOrdering.Events.Infrastructure.Database;

namespace RestaurantOrdering.Tests.Application.Events;

public class EventHandlingTests
{
    private static RestaurantOrderingContext NewOrderingContext() =>
        new(
            new DbContextOptionsBuilder<RestaurantOrderingContext>()
                .UseInMemoryDatabase(Guid.NewGuid().ToString())
                .Options
        );

    [Fact]
    public async Task EachEvent_IsStoredAndDispatchedExactlyOnce()
    {
        var eventsContext = new EventsDatabaseContext(
            new DbContextOptionsBuilder<EventsDatabaseContext>()
                .UseInMemoryDatabase(Guid.NewGuid().ToString())
                .Options
        );
        var dispatcher = new Mock<IEventContextMiddleware>();
        var service = new EventHandlerService(eventsContext, dispatcher.Object);

        await service.HandleEventAsync(new OrderClosedEvent { OrderId = Guid.NewGuid() });

        eventsContext.EventContexts.Should().ContainSingle();
        dispatcher.Verify(
            d => d.HandleEventContextAddedAsync(It.IsAny<EventContext>()),
            Times.Once
        );
    }

    [Fact]
    public async Task ClosedOrder_CountsRevenueOnce_AndGroupsSalesPerMenuItem()
    {
        var context = NewOrderingContext();
        var handler = new OrderClosedEventHandler(context);
        var pizza = Guid.NewGuid();

        await handler.HandleEventAsync(
            new OrderClosedEvent
            {
                OrderItems =
                [
                    new OrderClosedEventOrderItem { MenuItemId = pizza, Price = 30 },
                    new OrderClosedEventOrderItem { MenuItemId = pizza, Price = 30 },
                ],
                Payments = [new OrderClosedEventPayment { Amount = 60 }],
            }
        );

        context.SalesRevenues.Single().Amount.Should().Be(60m);
        context.SalesRevenues.Single().Date.Should().Be(RestaurantTime.Today);
        var sale = context.MenuItemSales.Single();
        sale.MenuItemId.Should().Be(pizza);
        sale.Amount.Should().Be(2);
    }

    [Fact]
    public async Task RefundAfterClosing_IsTakenOutOfTodaysRevenue()
    {
        var context = NewOrderingContext();
        await context.SalesRevenues.AddAsync(
            new SalesRevenue { Amount = 100, Date = RestaurantTime.Today }
        );
        await context.SaveChangesAsync();

        await new PaymentRefundedEventHandler(context).HandleEventAsync(
            new PaymentRefundedEvent { Amount = 30, OrderWasClosed = true }
        );

        context.SalesRevenues.Single().Amount.Should().Be(70m);
    }

    [Fact]
    public async Task RefundBeforeClosing_DoesNotTouchRevenue()
    {
        var context = NewOrderingContext();

        await new PaymentRefundedEventHandler(context).HandleEventAsync(
            new PaymentRefundedEvent { Amount = 30, OrderWasClosed = false }
        );

        context.SalesRevenues.Should().BeEmpty();
    }
}
