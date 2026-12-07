using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace CalendarIT.CalDav;

/// <summary>Registers the CalDAV Basic-auth scheme and maps the /dav endpoint tree.</summary>
public static class CalDavEndpoints
{
    public static IServiceCollection AddCalDav(this IServiceCollection services)
    {
        // Registered alongside the default JWT scheme; only the /dav endpoints ask for it.
        services.AddAuthentication()
            .AddScheme<AuthenticationSchemeOptions, CalDavBasicAuthHandler>(CalDavBasicAuthHandler.SchemeName, null);
        services.AddScoped<CalDavHandler>();
        services.AddScoped<CardDavHandler>();
        // Singleton: the cache (and the pepper keying it) must outlive the request that filled it.
        services.AddMemoryCache();
        services.AddSingleton<CalDavCredentialCache>();
        services.AddSingleton<CalDavFailureThrottle>();
        return services;
    }

    public static IEndpointRouteBuilder MapCalDav(this IEndpointRouteBuilder app)
    {
        // RFC 6764 bootstrapping: clients probe the domain root for this path.
        app.MapMethods("/.well-known/caldav", ["GET", "OPTIONS", "PROPFIND"],
            () => Results.Redirect("/dav/", permanent: true)).AllowAnonymous();
        // The same for contacts (RFC 6352 §11): one server, one login, one address for both.
        app.MapMethods("/.well-known/carddav", ["GET", "OPTIONS", "PROPFIND"],
            () => Results.Redirect("/dav/", permanent: true)).AllowAnonymous();

        var dav = app.MapGroup("/dav")
            .RequireAuthorization(new AuthorizeAttribute { AuthenticationSchemes = CalDavBasicAuthHandler.SchemeName });

        dav.MapMethods("/", ["OPTIONS"], (CalDavHandler h, HttpContext ctx) => h.Options(ctx));
        dav.MapMethods("/{**path}", ["OPTIONS"], (CalDavHandler h, HttpContext ctx) => h.Options(ctx));

        dav.MapMethods("/", ["PROPFIND"], (CalDavHandler h, HttpContext ctx) => h.PropfindRoot(ctx));
        dav.MapMethods("/principal", ["PROPFIND"], (CalDavHandler h, HttpContext ctx) => h.PropfindPrincipal(ctx));
        dav.MapMethods("/calendars", ["PROPFIND"], (CalDavHandler h, HttpContext ctx) => h.PropfindHome(ctx));
        dav.MapMethods("/calendars/{calendarId:guid}", ["PROPFIND"],
            (Guid calendarId, CalDavHandler h, HttpContext ctx) => h.PropfindCalendar(calendarId, ctx));
        dav.MapMethods("/calendars/{calendarId:guid}", ["REPORT"],
            (Guid calendarId, CalDavHandler h, HttpContext ctx) => h.Report(calendarId, ctx));

        dav.MapMethods("/calendars/{calendarId:guid}/{resource}", ["PROPFIND"],
            (Guid calendarId, string resource, CalDavHandler h, HttpContext ctx) => h.PropfindEvent(calendarId, resource, ctx));
        dav.MapMethods("/calendars/{calendarId:guid}/{resource}", ["GET", "HEAD"],
            (Guid calendarId, string resource, CalDavHandler h, HttpContext ctx) => h.GetEvent(calendarId, resource, ctx));
        dav.MapMethods("/calendars/{calendarId:guid}/{resource}", ["PUT"],
            (Guid calendarId, string resource, CalDavHandler h, HttpContext ctx) => h.PutEvent(calendarId, resource, ctx));
        dav.MapMethods("/calendars/{calendarId:guid}/{resource}", ["DELETE"],
            (Guid calendarId, string resource, CalDavHandler h, HttpContext ctx) => h.DeleteEvent(calendarId, resource, ctx));

        dav.MapMethods("/addressbooks", ["PROPFIND"], (CardDavHandler h, HttpContext ctx) => h.PropfindHome(ctx));
        dav.MapMethods("/addressbooks/{addressBookId:guid}", ["PROPFIND"],
            (Guid addressBookId, CardDavHandler h, HttpContext ctx) => h.PropfindBook(addressBookId, ctx));
        dav.MapMethods("/addressbooks/{addressBookId:guid}", ["REPORT"],
            (Guid addressBookId, CardDavHandler h, HttpContext ctx) => h.Report(addressBookId, ctx));
        dav.MapMethods("/addressbooks/{addressBookId:guid}/{resource}", ["PROPFIND"],
            (Guid addressBookId, string resource, CardDavHandler h, HttpContext ctx) => h.PropfindContact(addressBookId, resource, ctx));
        dav.MapMethods("/addressbooks/{addressBookId:guid}/{resource}", ["GET", "HEAD"],
            (Guid addressBookId, string resource, CardDavHandler h, HttpContext ctx) => h.GetContact(addressBookId, resource, ctx));
        dav.MapMethods("/addressbooks/{addressBookId:guid}/{resource}", ["PUT"],
            (Guid addressBookId, string resource, CardDavHandler h, HttpContext ctx) => h.PutContact(addressBookId, resource, ctx));
        dav.MapMethods("/addressbooks/{addressBookId:guid}/{resource}", ["DELETE"],
            (Guid addressBookId, string resource, CardDavHandler h, HttpContext ctx) => h.DeleteContact(addressBookId, resource, ctx));

        return app;
    }
}
