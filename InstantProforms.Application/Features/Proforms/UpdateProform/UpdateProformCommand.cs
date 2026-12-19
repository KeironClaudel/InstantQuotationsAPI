using FluentValidation;
using InstantProforms.Application.Features.Proforms.CreateProform;
using MediatR;

namespace InstantProforms.Application.Features.Proforms.UpdateProform;

public sealed record UpdateProformCommand(Guid ProformId, DateTime Version, CreateProformCommand Quotation)
    : IRequest<CreateProformResponse?>;

public sealed class UpdateProformCommandValidator : AbstractValidator<UpdateProformCommand>
{
    public UpdateProformCommandValidator()
    {
        RuleFor(x => x.ProformId).NotEmpty();
        RuleFor(x => x.Version).NotEmpty();
        RuleFor(x => x.Quotation).NotNull().SetValidator(new CreateProformCommandValidator());
        When(x => x.Quotation != null, () =>
        {
            RuleFor(x => x.Quotation.ClientName).NotEmpty();
            RuleFor(x => x.Quotation.Currency).NotNull();
            RuleForEach(x => x.Quotation.Items).ChildRules(line =>
            {
                line.RuleFor(x => x.Quantity).PrecisionScale(18, 2, true);
                line.RuleFor(x => x.UnitPrice).PrecisionScale(18, 2, true);
            });
        });
    }
}

public sealed class ProformConflictException(string message) : Exception(message);
