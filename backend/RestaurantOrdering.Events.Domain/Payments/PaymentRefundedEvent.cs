namespace RestaurantOrdering.Events.Domain.Payments;

public class PaymentRefundedEvent : BaseEvent
{
    public Guid PaymentId { get; set; }
    public Guid OrderId { get; set; }
    public decimal Amount { get; set; }

    /// <summary>True when the order was already closed, so its revenue was already counted.</summary>
    public bool OrderWasClosed { get; set; }

    public override string GetEventType() => nameof(PaymentRefundedEvent);
}
