using CalendarIT.Application.Calendars;
using calendarITCore.Extensions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace calendarITCore.Controllers;

/// <summary>The signed-in user's whole account as one file, and back.</summary>
[ApiController]
[Route("api/backup")]
[Authorize]
[EnableRateLimiting("heavy")]
public sealed class BackupController(IAccountBackup backup, TimeProvider timeProvider) : ControllerBase
{
    /// <summary>Largest backup a restore accepts. The app itself answers for it; nginx in the
    /// bundle image allows as much on this path.</summary>
    public const int MaxBytes = 100 * 1024 * 1024;

    /// <summary>All calendars (events, guests, reminders, tasks), subscriptions, categories and
    /// contacts, as a zip of .ics and .vcf files.</summary>
    [HttpGet]
    [Produces("application/zip")]
    public async Task<IActionResult> Create(CancellationToken cancellationToken) =>
        File(await backup.CreateAsync(User.GetUserId(), cancellationToken), "application/zip",
            $"24seven-backup-{timeProvider.GetUtcNow():yyyy-MM-dd}.zip");

    /// <summary>Adds what a backup (the request body) holds and the account doesn't.</summary>
    [HttpPost("restore")]
    [RequestSizeLimit(MaxBytes)]
    [ProducesResponseType<RestoreResult>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<RestoreResult> Restore(CancellationToken cancellationToken)
    {
        using var buffer = new MemoryStream(); // a zip is read from its end
        await Request.Body.CopyToAsync(buffer, cancellationToken);
        buffer.Position = 0;
        return await backup.RestoreAsync(User.GetUserId(), buffer, cancellationToken);
    }
}
