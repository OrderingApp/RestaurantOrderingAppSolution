using Domain;
using FluentAssertions;

namespace RestaurantOrdering.Tests.Domain;

/// <summary>Money rules on Order: the single place totals and payment status are computed.</summary>
public class OrderTotalsTests
{
    private static Order OrderWith(params decimal[] prices)
    {
        var order = new Order { Type = OrderType.Takeaway };
        foreach (var price in prices)
            order.OrderItems.Add(new OrderItem { Price = price });
        order.RecalculateTotals();
        return order;
    }

    [Fact]
    public void OrderDiscount_IsAPercentage()
    {
        var order = OrderWith(30, 30);

        order.ApplyDiscount(10);

        order.TotalAmount.Should().Be(54m);
    }

    [Fact]
    public void ItemAndOrderDiscounts_AreBothPercentages()
    {
        var order = new Order { Type = OrderType.Takeaway, Discount = 10 };
        order.OrderItems.Add(new OrderItem { Price = 100, Discount = 50 });
        order.OrderItems.Add(new OrderItem { Price = 100 });

        order.RecalculateTotals();

        order.TotalAmount.Should().Be(135m); // (50 + 100) * 0.9
    }

    [Fact]
    public void CancelledItems_AreNotCharged()
    {
        var order = OrderWith(30, 20);
        order.OrderItems[1].Status = OrderItemStatus.Cancelled;

        order.RecalculateTotals();

        order.TotalAmount.Should().Be(30m);
    }

    [Fact]
    public void DeliveryPrice_IsAddedOnlyForDeliveryOrders_AndIsNotDiscounted()
    {
        var order = new Order { Type = OrderType.Delivery, DeliveryPrice = 10, Discount = 50 };
        order.OrderItems.Add(new OrderItem { Price = 100 });

        order.RecalculateTotals();
        order.TotalAmount.Should().Be(60m);

        order.Type = OrderType.Takeaway;
        order.RecalculateTotals();
        order.TotalAmount.Should().Be(50m);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(101)]
    public void ApplyDiscount_OutOfRange_Throws(decimal discount)
    {
        var order = OrderWith(30);

        var act = () => order.ApplyDiscount(discount);

        act.Should().Throw<BusinessRuleException>();
        order.Discount.Should().Be(0);
    }

    [Fact]
    public void PaidOrder_BecomesPartiallyPaid_WhenItemsAreAdded()
    {
        var order = OrderWith(50);
        order.Payments.Add(new Payment { Amount = 50 });
        order.RecalculatePayments();
        order.PaymentStatus.Should().Be(PaymentStatus.Paid);

        order.OrderItems.Add(new OrderItem { Price = 20 });
        order.RecalculateTotals();

        order.PaymentStatus.Should().Be(PaymentStatus.PartiallyPaid);
        order.RemainingAmount.Should().Be(20m);
    }

    [Fact]
    public void RefundedPayments_DoNotCount()
    {
        var order = OrderWith(50);
        order.Payments.Add(new Payment { Amount = 50, IsRefunded = true });
        order.Payments.Add(new Payment { Amount = 20 });

        order.RecalculatePayments();

        order.PaidAmount.Should().Be(20m);
        order.PaymentStatus.Should().Be(PaymentStatus.PartiallyPaid);
    }

    [Theory]
    [InlineData(OrderStatus.Closed)]
    [InlineData(OrderStatus.Cancelled)]
    public void FinalOrders_CannotBeChanged(OrderStatus status)
    {
        var order = OrderWith(10);
        order.Status = status;

        var act = () => order.EnsureOpen();

        act.Should().Throw<BusinessRuleException>();
    }
}
