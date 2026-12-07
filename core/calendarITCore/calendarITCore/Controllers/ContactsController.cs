using System.ComponentModel.DataAnnotations;
using System.Text;
using calendarITCore.Extensions;
using CalendarIT.Application.Contacts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace calendarITCore.Controllers;

/// <summary>The signed-in user's address books.</summary>
[ApiController]
[Route("api/addressbooks")]
[Authorize]
public sealed class AddressBooksController(IContactService contacts) : ControllerBase
{
    /// <summary>The address books, the first ("Contacts") created when there is none.</summary>
    [HttpGet]
    [ProducesResponseType<IReadOnlyList<AddressBookDto>>(StatusCodes.Status200OK)]
    public async Task<IReadOnlyList<AddressBookDto>> List(CancellationToken cancellationToken)
        => await contacts.ListAddressBooksAsync(User.GetUserId(), cancellationToken);

    [HttpPost]
    [ProducesResponseType<AddressBookDto>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<AddressBookDto> Create(SaveAddressBookRequest request, CancellationToken cancellationToken)
        => await contacts.CreateAddressBookAsync(User.GetUserId(), request, cancellationToken);

    [HttpPut("{id:guid}")]
    [ProducesResponseType<AddressBookDto>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Update(Guid id, SaveAddressBookRequest request, CancellationToken cancellationToken)
    {
        var updated = await contacts.UpdateAddressBookAsync(User.GetUserId(), id, request, cancellationToken);
        return updated is null ? NotFound() : Ok(updated);
    }

    /// <summary>Deletes the address book with its contacts.</summary>
    [HttpDelete("{id:guid}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Delete(Guid id, CancellationToken cancellationToken)
        => await contacts.DeleteAddressBookAsync(User.GetUserId(), id, cancellationToken) ? NoContent() : NotFound();

    /// <summary>The address book's contacts as one .vcf file.</summary>
    [HttpGet("{id:guid}/export")]
    [Produces("text/vcard")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Export(Guid id, CancellationToken cancellationToken)
    {
        var vcf = await contacts.ExportAsync(User.GetUserId(), id, cancellationToken);
        return vcf is null ? NotFound() : File(Encoding.UTF8.GetBytes(vcf), "text/vcard", "contacts.vcf");
    }
}

/// <summary>The signed-in user's contacts (vCards), which sync to phones over CardDAV.</summary>
[ApiController]
[Route("api/contacts")]
[Authorize]
public sealed class ContactsController(IContactService contacts) : ControllerBase
{
    /// <summary>Largest .vcf file an import accepts — thousands of contacts with pictures fit.</summary>
    private const int MaxImportBytes = 32 * 1024 * 1024;

    /// <summary>The contacts of one address book, or of all of them, sorted by name.</summary>
    [HttpGet]
    [ProducesResponseType<IReadOnlyList<ContactSummaryDto>>(StatusCodes.Status200OK)]
    public async Task<IReadOnlyList<ContactSummaryDto>> List([FromQuery] Guid? addressBookId, CancellationToken cancellationToken)
        => await contacts.ListAsync(User.GetUserId(), addressBookId, cancellationToken);

    [HttpGet("{id:guid}")]
    [ProducesResponseType<ContactDto>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Get(Guid id, CancellationToken cancellationToken)
    {
        var contact = await contacts.GetAsync(User.GetUserId(), id, cancellationToken);
        return contact is null ? NotFound() : Ok(contact);
    }

    [HttpPost]
    [ProducesResponseType<ContactDto>(StatusCodes.Status201Created)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Create(SaveContactRequest request, CancellationToken cancellationToken)
    {
        var created = await contacts.CreateAsync(User.GetUserId(), request, cancellationToken);
        return CreatedAtAction(nameof(Get), new { id = created.Id }, created);
    }

    /// <summary>Saves the fields; whatever else the vCard holds is kept.</summary>
    [HttpPut("{id:guid}")]
    [ProducesResponseType<ContactDto>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Update(Guid id, SaveContactRequest request, CancellationToken cancellationToken)
    {
        var updated = await contacts.UpdateAsync(User.GetUserId(), id, request, cancellationToken);
        return updated is null ? NotFound() : Ok(updated);
    }

    [HttpDelete("{id:guid}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Delete(Guid id, CancellationToken cancellationToken)
        => await contacts.DeleteAsync(User.GetUserId(), id, cancellationToken) ? NoContent() : NotFound();

    /// <summary>The contact's picture.</summary>
    [HttpGet("{id:guid}/photo")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetPhoto(Guid id, CancellationToken cancellationToken)
    {
        var photo = await contacts.GetPhotoAsync(User.GetUserId(), id, cancellationToken);
        if (photo is null)
        {
            return NotFound();
        }
        Response.Headers.CacheControl = "private, max-age=300";
        return File(photo.Data, photo.ContentType);
    }

    /// <summary>Replaces the picture: the image itself as the body (PNG, JPEG, WebP or GIF, up to 160 KB).</summary>
    [HttpPut("{id:guid}/photo")]
    [RequestSizeLimit(1024 * 1024)]
    [ProducesResponseType<ContactDto>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> SetPhoto(Guid id, CancellationToken cancellationToken)
    {
        using var buffer = new MemoryStream();
        await Request.Body.CopyToAsync(buffer, cancellationToken);
        var updated = await contacts.SetPhotoAsync(User.GetUserId(), id, buffer.ToArray(), cancellationToken);
        return updated is null ? NotFound() : Ok(updated);
    }

    [HttpDelete("{id:guid}/photo")]
    [ProducesResponseType<ContactDto>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> ClearPhoto(Guid id, CancellationToken cancellationToken)
    {
        var updated = await contacts.ClearPhotoAsync(User.GetUserId(), id, cancellationToken);
        return updated is null ? NotFound() : Ok(updated);
    }

    /// <summary>One contact as a .vcf file.</summary>
    [HttpGet("{id:guid}/vcf")]
    [Produces("text/vcard")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> ExportContact(Guid id, CancellationToken cancellationToken)
    {
        var vcf = await contacts.ExportContactAsync(User.GetUserId(), id, cancellationToken);
        return vcf is null ? NotFound() : File(Encoding.UTF8.GetBytes(vcf), "text/vcard", "contact.vcf");
    }

    /// <summary>Every contact the user has as one .vcf file.</summary>
    [HttpGet("export")]
    [Produces("text/vcard")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public async Task<IActionResult> ExportAll(CancellationToken cancellationToken)
    {
        var vcf = await contacts.ExportAsync(User.GetUserId(), null, cancellationToken);
        return File(Encoding.UTF8.GetBytes(vcf ?? string.Empty), "text/vcard", "contacts.vcf");
    }

    /// <summary>Imports a .vcf file (vCard 2.1, 3.0 or 4.0; the file itself as the body) into an
    /// address book: a new one named <paramref name="newAddressBookName"/>, else
    /// <paramref name="addressBookId"/>, else the first.</summary>
    [HttpPost("import")]
    [RequestSizeLimit(MaxImportBytes)]
    [ProducesResponseType<ContactImportResult>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Import(
        [FromQuery] Guid? addressBookId,
        [FromQuery, MaxLength(200)] string? newAddressBookName,
        CancellationToken cancellationToken)
    {
        using var buffer = new MemoryStream();
        await Request.Body.CopyToAsync(buffer, cancellationToken);
        if (buffer.Length == 0)
        {
            return BadRequest(new { error = "Empty request body." });
        }
        return Ok(await contacts.ImportAsync(User.GetUserId(), buffer.ToArray(), addressBookId, newAddressBookName, cancellationToken));
    }
}
