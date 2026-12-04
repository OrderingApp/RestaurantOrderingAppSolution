using System.Net;
using Application.Contracts;
using Application.Dtos.Common;
using Application.Dtos.Payments;
using AutoMapper;
using Domain;
using Infrastructure.Database;
using Microsoft.EntityFrameworkCore;
using RestaurantOrdering.Events.Application.Contracts;
using RestaurantOrdering.Events.Domain.Payments;

namespace Application.Services;

/// <summary>
/// Order.PaidAmount is a concurrency token, so two payments saved at the same time cannot both
/// pass the "does not exceed the total" check: the second one fails with HTTP 409.
/// </summary>
public class PaymentService(
    RestaurantOrderingContext orderingContext,
    IEventHandlerService eventHandlerService,
    IMapper mapper
) : IPaymentService
{
    public async Task<ResultDto<PaymentReadDto>> AddPayment(
        Guid orderId,
        PaymentCreateDto paymentDto
    )
    {
        var order = await orderingContext
            .Orders.Include(o => o.Payments)
            .FirstOrDefaultAsync(o => o.Id == orderId);

        if (order == null)
            return ResultDto<PaymentReadDto>.Failure("Order not found", HttpStatusCode.NotFound);

        if (!order.IsOpen)
            return ResultDto<PaymentReadDto>.Failure(
                "Cannot add a payment to an order that is closed or cancelled.",
                HttpStatusCode.BadRequest
            );

        var activelyPaid = order.Payments.Where(p => !p.IsRefunded).Sum(p => p.Amount);

        if (activelyPaid + paymentDto.Amount > order.TotalAmount)
            return ResultDto<PaymentReadDto>.Failure(
                "Payment exceeds order total.",
                HttpStatusCode.BadRequest
            );

        var payment = mapper.Map<Payment>(paymentDto);
        payment.OrderId = orderId;

        order.Payments.Add(payment);
        orderingContext.Payments.Add(payment);
        order.RecalculatePayments();

        await orderingContext.SaveChangesAsync();

        var paymentReadDto = mapper.Map<PaymentReadDto>(payment);

        var paymentCreatedEvent = mapper.Map<PaymentCreatedEvent>(payment);
        await eventHandlerService.HandleEventAsync(paymentCreatedEvent);

        return ResultDto<PaymentReadDto>.Success(paymentReadDto, HttpStatusCode.Created);
    }

    public async Task<ResultDto<List<PaymentReadDto>>> GetAllOrderPayments(Guid orderId)
    {
        var orderExists = await orderingContext.Orders.AnyAsync(o => o.Id == orderId);
        if (!orderExists)
            return ResultDto<List<PaymentReadDto>>.Failure(
                "Order not found",
                HttpStatusCode.NotFound
            );

        var payments = await orderingContext
            .Payments.AsNoTracking()
            .Where(p => p.OrderId == orderId)
            .ToListAsync();

        var paymentReadDtos = mapper.Map<List<PaymentReadDto>>(payments);

        return ResultDto<List<PaymentReadDto>>.Success(paymentReadDtos, HttpStatusCode.OK);
    }

    public async Task<ResultDto<PaymentReadDto>> MarkPaymentAsRefunded(Guid id, Guid orderId)
    {
        var order = await orderingContext
            .Orders.Include(o => o.Payments)
            .FirstOrDefaultAsync(o => o.Id == orderId);

        if (order == null)
            return ResultDto<PaymentReadDto>.Failure("Order not found", HttpStatusCode.NotFound);

        var payment = order.Payments.FirstOrDefault(p => p.Id == id);

        if (payment == null)
            return ResultDto<PaymentReadDto>.Failure("Payment not found", HttpStatusCode.NotFound);

        if (payment.IsRefunded)
            return ResultDto<PaymentReadDto>.Failure(
                "Payment has already been refunded.",
                HttpStatusCode.BadRequest
            );

        payment.IsRefunded = true;
        order.RecalculatePayments();

        await orderingContext.SaveChangesAsync();

        await eventHandlerService.HandleEventAsync(
            new PaymentRefundedEvent
            {
                PaymentId = payment.Id,
                OrderId = order.Id,
                Amount = payment.Amount,
                OrderWasClosed = order.Status == OrderStatus.Closed,
            }
        );

        var paymentReadDto = mapper.Map<PaymentReadDto>(payment);

        return ResultDto<PaymentReadDto>.Success(paymentReadDto, HttpStatusCode.OK);
    }
}
