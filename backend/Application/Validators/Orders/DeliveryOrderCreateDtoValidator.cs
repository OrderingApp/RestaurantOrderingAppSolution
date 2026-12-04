using Application.Dtos.Orders.OrderDelivery;
using Application.Validators;
using Application.Validators.CustomerInformation;
using FluentValidation;

public class DeliveryOrderCreateDtoValidator : AbstractValidator<DeliveryOrderCreateDto>
{
    public DeliveryOrderCreateDtoValidator()
    {
        RuleFor(x => x.DeliveryPrice)
            .GreaterThanOrEqualTo(0).WithMessage("Delivery price cannot be negative.")
            .When(x => x.DeliveryPrice.HasValue);

        RuleFor(x => x.Discount)
            .InclusiveBetween(0, 100)
            .WithMessage("Discount must be between 0% and 100%.")
            .When(x => x.Discount.HasValue);

        RuleFor(x => x.OrderItems)
            .NotEmpty().WithMessage("At least one order item is required.");

        RuleFor(x => x.CustomerInformation)
            .NotNull()
            .WithMessage("Customer information is required.")
            .SetValidator(new CustomerInformationCreateDtoValidator());

        RuleForEach(x => x.OrderItems).SetValidator(new OrderItemCreateDtoValidator());
    }
}
