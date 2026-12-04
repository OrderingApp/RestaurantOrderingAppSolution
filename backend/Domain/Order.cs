namespace Domain;

public abstract class AuditableEntity
{
    public DateTime CreatedAt { get; set; }
    public DateTime? LastModified { get; set; }
}

public class Order : AuditableEntity
{
    public Guid Id { get; set; }

    public decimal TotalAmount { get; set; }
    public decimal Discount { get; set; }
    public decimal? DeliveryPrice { get; set; }

    public decimal PaidAmount { get; set; }
    public decimal RemainingAmount => Math.Max(0, TotalAmount - PaidAmount);

    public OrderStatus Status { get; set; } = OrderStatus.Ongoing;
    public PaymentStatus PaymentStatus { get; set; } = PaymentStatus.Unpaid;
    public OrderType Type { get; set; }

    public List<OrderItem> OrderItems { get; set; } = new();

    public Guid? TableId { get; set; }
    public Table? Table { get; set; }

    public Guid? CustomerInformationId { get; set; }
    public CustomerInformation? CustomerInformation { get; set; }

    public List<Payment> Payments { get; set; } = new();

    /// <summary>Ongoing and Completed orders can still change; Closed and Cancelled are final.</summary>
    public bool IsOpen => Status is OrderStatus.Ongoing or OrderStatus.Completed;

    public void EnsureOpen()
    {
        if (!IsOpen)
            throw new BusinessRuleException($"Order is {Status} and can no longer be changed.");
    }

    /// <summary>Order discount is a percentage (0-100), the same as item discounts.</summary>
    public void ApplyDiscount(decimal discountPercentage)
    {
        if (discountPercentage < 0 || discountPercentage > 100)
            throw new BusinessRuleException("Discount must be between 0% and 100%.");

        Discount = discountPercentage;
        RecalculateTotals();
    }

    /// <summary>
    /// Recomputes TotalAmount from the items and refreshes PaymentStatus.
    /// Cancelled items are not charged. Call after any change to items, discount, type or delivery price.
    /// </summary>
    public void RecalculateTotals()
    {
        var itemsTotal = OrderItems
            .Where(oi => oi.Status != OrderItemStatus.Cancelled)
            .Sum(oi => oi.Price * (1 - oi.Discount / 100m));

        var total = itemsTotal * (1 - Discount / 100m);

        if (Type == OrderType.Delivery)
            total += DeliveryPrice ?? 0m;

        TotalAmount = Math.Round(Math.Max(0m, total), 2, MidpointRounding.AwayFromZero);
        PaymentStatus = DerivePaymentStatus();
    }

    /// <summary>Recomputes PaidAmount from non-refunded payments. Payments must be loaded.</summary>
    public void RecalculatePayments()
    {
        PaidAmount = Payments.Where(p => !p.IsRefunded).Sum(p => p.Amount);
        PaymentStatus = DerivePaymentStatus();
    }

    private PaymentStatus DerivePaymentStatus()
    {
        if (PaidAmount <= 0)
            return PaymentStatus.Unpaid;

        return PaidAmount < TotalAmount ? PaymentStatus.PartiallyPaid : PaymentStatus.Paid;
    }
}

public enum OrderStatus
{
    Ongoing,
    Completed,
    Closed,
    Cancelled,
}

public enum PaymentStatus
{
    Unpaid,
    PartiallyPaid,
    Paid,
}

public enum OrderType
{
    DineIn,
    Takeaway,
    Delivery,
}
