using Application.Dtos.Orders.OrderDineIn;
using Application.Validators;
using FluentValidation;

public class DineInOrderCreateDtoValidator : AbstractValidator<DineInOrderCreateDto>
{
    public DineInOrderCreateDtoValidator()
    {
        RuleFor(x => x.Discount)
            .InclusiveBetween(0, 100)
            .WithMessage("Discount must be between 0% and 100%.")
            .When(x => x.Discount.HasValue);

        RuleFor(x => x.TableId)
            .NotEmpty()
            .WithMessage("Table ID is required.")
            .NotEqual(Guid.Empty)
            .WithMessage("Table ID must be a valid GUID.");

        RuleFor(x => x.OrderItems).NotEmpty().WithMessage("At least one order item is required.");

        RuleForEach(x => x.OrderItems).SetValidator(new OrderItemCreateDtoValidator());
    }
}
