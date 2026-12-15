using System.ComponentModel.DataAnnotations;

namespace PaymentOrchestrator.Contracts;

public sealed class MoneyAttribute : ValidationAttribute
{
    public MoneyAttribute() : base("The amount must be greater than zero and have at most 2 decimals.")
    {
    }

    public override bool IsValid(object? value)
    {
        if (value is not decimal amount)
        {
            return true;
        }

        bool hasAtMostTwoDecimals = decimal.Round(amount, 2) == amount;
        return amount > 0 && hasAtMostTwoDecimals;
    }
}

public sealed class ReferenceAttribute() : RegularExpressionAttribute("^[A-Za-z0-9_-]{1,50}$");
