using System.ComponentModel.DataAnnotations;
using CalendarIT.Application;
using Microsoft.AspNetCore.Mvc.ModelBinding.Metadata;

namespace calendarITCore.Extensions;

public static class RequestLanguage
{
    /// <summary>What a request is answered in: the language its client asks for (Accept-Language), which
    /// the web app and the Android app set to the one they are shown in. Goes before the exception
    /// handler, whose answers are texts too.</summary>
    public static IApplicationBuilder UseRequestLanguage(this IApplicationBuilder app) =>
        app.Use(async (context, next) =>
        {
            using var language = Texts.In(Texts.Match(context.Request.Headers.AcceptLanguage));
            await next(context);
        });
}

/// <summary>Has the validation attributes on request models answer from <see cref="Texts"/>.</summary>
public sealed class TranslatedValidation : IValidationMetadataProvider
{
    public void CreateValidationMetadata(ValidationMetadataProviderContext context)
    {
        foreach (var attribute in context.ValidationMetadata.ValidatorMetadata.OfType<ValidationAttribute>())
        {
            var name = attribute switch
            {
                RequiredAttribute => nameof(ValidationTexts.Required),
                EmailAddressAttribute => nameof(ValidationTexts.Email),
                MaxLengthAttribute => nameof(ValidationTexts.MaxLength),
                MinLengthAttribute => nameof(ValidationTexts.MinLength),
                RangeAttribute => nameof(ValidationTexts.Range),
                RegularExpressionAttribute => nameof(ValidationTexts.Pattern),
                _ => null,
            };
            if (name is not null && attribute.ErrorMessage is null && attribute.ErrorMessageResourceName is null)
            {
                attribute.ErrorMessageResourceType = typeof(ValidationTexts);
                attribute.ErrorMessageResourceName = name; // read anew for each message
            }
        }
    }
}

/// <summary>The attributes take their texts from static properties.</summary>
public static class ValidationTexts
{
    public static string Required => Texts.Get("validation.required");

    public static string Email => Texts.Get("validation.email");

    public static string MaxLength => Texts.Get("validation.maxLength");

    public static string MinLength => Texts.Get("validation.minLength");

    public static string Range => Texts.Get("validation.range");

    public static string Pattern => Texts.Get("validation.pattern");
}
