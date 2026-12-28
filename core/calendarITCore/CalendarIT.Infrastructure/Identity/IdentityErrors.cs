using CalendarIT.Application;
using Microsoft.AspNetCore.Identity;

namespace CalendarIT.Infrastructure.Identity;

/// <summary>What Identity says about a password that won't do, in the language of the request.</summary>
public sealed class IdentityErrors : IdentityErrorDescriber
{
    public override IdentityError PasswordMismatch() => Say(nameof(PasswordMismatch), "password.wrong");

    public override IdentityError PasswordTooShort(int length) => Say(nameof(PasswordTooShort), "password.tooShort", length);

    public override IdentityError PasswordRequiresUniqueChars(int uniqueChars) => Say(nameof(PasswordRequiresUniqueChars), "password.unique", uniqueChars);

    public override IdentityError PasswordRequiresNonAlphanumeric() => Say(nameof(PasswordRequiresNonAlphanumeric), "password.symbol");

    public override IdentityError PasswordRequiresDigit() => Say(nameof(PasswordRequiresDigit), "password.digit");

    public override IdentityError PasswordRequiresLower() => Say(nameof(PasswordRequiresLower), "password.lower");

    public override IdentityError PasswordRequiresUpper() => Say(nameof(PasswordRequiresUpper), "password.upper");

    private static IdentityError Say(string code, string key, int count = 0) =>
        new() { Code = code, Description = Texts.Get(key, ("count", count)) };
}
