using System.Buffers;
using System.Text;
using System.Text.RegularExpressions;
using Backend.Api.Services.Development;
using FluentValidation;

namespace Backend.Api.Core.Validators;

public sealed record AccountCredentials(string? Email, string? FirstName, string? LastName, string? Password)
{
    internal AccountCredentials TrimIdentity() =>
        new(Email?.Trim(), FirstName?.Trim(), LastName?.Trim(), Password);
}

public sealed class AccountCredentialsValidator : AbstractValidator<AccountCredentials>
{
    // Keep this format compatible with the existing browser login email validator.
    private static readonly Regex EmailFormat = new(
        @"\A(?!\.)(?!.*\.\.)[A-Za-z0-9_'+.\-]*[A-Za-z0-9_+\-]@(?:[A-Za-z0-9](?:[A-Za-z0-9\-]*[A-Za-z0-9])?\.)+[A-Za-z]{2,}\z");

    public AccountCredentialsValidator()
    {
        RuleFor(x => x.Email).Cascade(CascadeMode.Stop)
            .NotEmpty().WithMessage("Email is required.")
            .Must(email => Fits(email!, 255) && EmailFormat.IsMatch(email!))
            .WithMessage("Enter a valid email address of at most 255 characters.")
            .Must(email => !DevelopmentDataSeeder.IsFixtureEmail(email!))
            .WithMessage("This email is reserved for a development fixture.");
        RuleFor(x => x.FirstName)
            .Must(name => !string.IsNullOrWhiteSpace(name) && Fits(name, 100))
            .WithMessage("First name must contain 1 to 100 characters on one line.");
        RuleFor(x => x.LastName)
            .Must(name => !string.IsNullOrWhiteSpace(name) && Fits(name, 100))
            .WithMessage("Last name must contain 1 to 100 characters on one line.");
        RuleFor(x => x.Password)
            .Must(password => !string.IsNullOrWhiteSpace(password) && Fits(password, 128, min: 15))
            .WithMessage("Use 15 to 128 characters on one line, including at least one non-whitespace character.");
    }

    private static bool Fits(string value, int max, int min = 1)
    {
        // Login uses a single-line password input. Keep the exact value interoperable with it.
        var remaining = value.AsSpan();
        var count = 0;
        while (!remaining.IsEmpty)
        {
            if (Rune.DecodeFromUtf16(remaining, out var rune, out var consumed) != OperationStatus.Done ||
                rune.Value is 0 or '\r' or '\n' || ++count > max)
                return false;
            remaining = remaining[consumed..];
        }
        return count >= min;
    }
}
