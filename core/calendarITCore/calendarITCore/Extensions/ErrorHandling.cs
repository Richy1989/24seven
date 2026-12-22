using CalendarIT.Application;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.EntityFrameworkCore;

namespace calendarITCore.Extensions;

/// <summary>
/// Turns <see cref="InvalidInputException"/> — input the caller can fix, like a repeat rule that
/// doesn't parse or a file that isn't iCalendar — into a 400 with its message. Anything else that
/// escapes a request becomes a bare 500 problem response from the framework: never a stack trace,
/// and never a half-written body.
/// </summary>
public sealed class InvalidInputExceptionHandler(IProblemDetailsService problems) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(HttpContext httpContext, Exception exception, CancellationToken cancellationToken)
    {
        // Someone else's change got there first (StaleVersionException: seen up front;
        // DbUpdateConcurrencyException: seen by the database): nothing was saved.
        var (status, detail) = exception switch
        {
            InvalidInputException invalid => (StatusCodes.Status400BadRequest, invalid.Message),
            StaleVersionException or DbUpdateConcurrencyException => (StatusCodes.Status409Conflict, StaleVersionException.DefaultMessage),
            _ => (0, null),
        };
        if (status == 0)
        {
            return false;
        }

        httpContext.Response.StatusCode = status;
        return await problems.TryWriteAsync(new ProblemDetailsContext
        {
            HttpContext = httpContext,
            Exception = exception,
            ProblemDetails =
            {
                Status = status,
                Title = "The request couldn't be processed.",
                Detail = detail,
            },
        });
    }
}
