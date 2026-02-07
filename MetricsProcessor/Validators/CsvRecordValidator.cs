using FluentValidation;
using MetricsProcessor.Models;
using MetricsProcessor.Services;

namespace MetricsProcessor.Validators
{
    public class CsvRecordValidator : AbstractValidator<CsvRecord>
    {
        public CsvRecordValidator()
        {
            RuleFor(x => x.Date)
                .NotEmpty().WithMessage("Date is required")
                .Must(date => date <= DateTime.UtcNow)
                .WithMessage("Date cannot be in the future")
                .Must(date => date >= new DateTime(2000, 1, 1))
                .WithMessage("Date cannot be earlier than 01.01.2000");

            RuleFor(x => x.ExecutionTime)
                .GreaterThanOrEqualTo(0).WithMessage("ExecutionTime cannot be negative");

            RuleFor(x => x.Value)
                .GreaterThanOrEqualTo(0).WithMessage("Value cannot be negative");
        }
    }
}