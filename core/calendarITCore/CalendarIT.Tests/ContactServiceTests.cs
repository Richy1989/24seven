using System.Text;
using CalendarIT.Application;
using CalendarIT.Application.Contacts;
using CalendarIT.Infrastructure.Calendars;
using CalendarIT.Infrastructure.Contacts;
using CalendarIT.Infrastructure.Identity;
using CalendarIT.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace CalendarIT.Tests;

/// <summary>Contacts: address books, editing that keeps the rest of the vCard, pictures, and .vcf import/export.</summary>
public sealed class ContactServiceTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly AppDbContext _db;
    private readonly Guid _userId = Guid.NewGuid();
    private readonly Guid _otherUserId = Guid.NewGuid();

    public ContactServiceTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();
        _db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_connection).Options);
        _db.Database.EnsureCreated();
        _db.Users.Add(new ApplicationUser { Id = _userId, UserName = "c@test", NormalizedUserName = "C@TEST" });
        _db.Users.Add(new ApplicationUser { Id = _otherUserId, UserName = "o@test", NormalizedUserName = "O@TEST" });
        _db.SaveChanges();
    }

    public void Dispose()
    {
        _db.Dispose();
        _connection.Dispose();
    }

    private ContactService Contacts(QuotaOptions? quotas = null) => new(_db, TimeProvider.System, quotas);

    private static byte[] Vcf(string text) => Encoding.UTF8.GetBytes(text);

    private static readonly byte[] Jpeg = [0xFF, 0xD8, 0xFF, 0xE0, 0, 0x10, (byte)'J', (byte)'F', (byte)'I', (byte)'F'];

    [Fact]
    public async Task AContact_IsCreatedInTheFirstAddressBook_AndReadBack()
    {
        var created = await Contacts().CreateAsync(_userId, new SaveContactRequest
        {
            GivenName = " Ada ", FamilyName = "Lovelace", Birthday = "1815-12-10",
            Emails = [new ContactValue { Value = "ada@example.org", Label = "Home" }, new ContactValue { Value = "  " }],
            Phones = [new ContactValue { Value = "+44 1", Label = "mobile" }],
        });

        Assert.Equal("Ada Lovelace", created.FullName); // made from the name parts
        Assert.Equal("Contacts", Assert.Single(await Contacts().ListAddressBooksAsync(_userId)).Name);
        var read = await Contacts().GetAsync(_userId, created.Id);
        Assert.Equal("1815-12-10", read!.Birthday);
        Assert.Equal("ada@example.org", Assert.Single(read.Emails).Value);
        Assert.Equal("home", read.Emails[0].Label);
        var row = _db.Contacts.AsNoTracking().Single();
        Assert.Equal(("Ada Lovelace", "ada@example.org", "+44 1"), (row.FullName, row.Email, row.Phone));
        Assert.Contains("TEL;TYPE=CELL:+44 1", row.VCard);
        Assert.Null(await Contacts().GetAsync(_otherUserId, created.Id));
    }

    [Fact]
    public async Task AContactWithNothingToCallIt_IsRefused()
    {
        await Assert.ThrowsAsync<InvalidInputException>(() => Contacts().CreateAsync(_userId, new SaveContactRequest { Note = "who?" }));
        await Assert.ThrowsAsync<InvalidInputException>(() => Contacts().CreateAsync(_userId, new SaveContactRequest { FullName = "X", Birthday = "1999-02-30" }));
    }

    [Fact]
    public async Task AnEditFromTheWeb_KeepsWhatAPhoneWrote()
    {
        await Contacts().ImportAsync(_userId, Vcf(
            "BEGIN:VCARD\r\nVERSION:3.0\r\nUID:phone-1\r\nFN:Bo\r\nN:;Bo;;;\r\nX-PHONETIC-FIRST-NAME:Boh\r\n" +
            "EMAIL;TYPE=INTERNET,WORK;X-CUSTOM=1:bo@work.example\r\nCATEGORIES:Friends\r\nEND:VCARD\r\n"));
        var id = _db.Contacts.Single().Id;
        var before = await Contacts().GetAsync(_userId, id);

        var after = await Contacts().UpdateAsync(_userId, id, new SaveContactRequest
        {
            FullName = before!.FullName, GivenName = before.GivenName, Emails = before.Emails, JobTitle = "Pilot",
        });

        Assert.Equal("Pilot", after!.JobTitle);
        var vcard = _db.Contacts.AsNoTracking().Single().VCard;
        Assert.Contains("X-PHONETIC-FIRST-NAME:Boh", vcard);
        Assert.Contains("EMAIL;TYPE=INTERNET,WORK;X-CUSTOM=1:bo@work.example", vcard);
        Assert.Contains("CATEGORIES:Friends", vcard);
        Assert.Contains("UID:phone-1", vcard);
    }

    [Fact]
    public async Task SavingWithoutAChange_KeepsTheVersion()
    {
        var created = await Contacts().CreateAsync(_userId, new SaveContactRequest { FullName = "Cy" });
        var row = _db.Contacts.AsNoTracking().Single();

        await Contacts().UpdateAsync(_userId, created.Id, new SaveContactRequest { FullName = "Cy" });

        Assert.Equal(row.UpdatedAt, _db.Contacts.AsNoTracking().Single().UpdatedAt);
        Assert.Equal(row.VCard, _db.Contacts.AsNoTracking().Single().VCard);
    }

    [Fact]
    public async Task DeletingOrMovingAContact_IsRecordedForSync()
    {
        var service = Contacts();
        await service.ListAddressBooksAsync(_userId); // the first ("Contacts") is the default
        var other = await service.CreateAddressBookAsync(_userId, new SaveAddressBookRequest { Name = "Work" });
        var a = await service.CreateAsync(_userId, new SaveContactRequest { FullName = "A" });
        var b = await service.CreateAsync(_userId, new SaveContactRequest { FullName = "B" });

        await service.UpdateAsync(_userId, a.Id, new SaveContactRequest { FullName = "A", AddressBookId = other.Id });
        await service.DeleteAsync(_userId, b.Id);

        var gone = _db.DeletedContacts.AsNoTracking().OrderBy(d => d.Uid).ToList();
        Assert.Equal(2, gone.Count);
        Assert.All(gone, d => Assert.Equal(a.AddressBookId, d.AddressBookId));
        Assert.Equal(new[] { a.Id, b.Id }.Order(), gone.Select(d => d.ContactId).Order());
        Assert.Equal(other.Id, (await service.GetAsync(_userId, a.Id))!.AddressBookId);
    }

    [Fact]
    public async Task APicture_MustBeAnImage_AndIsServedBack()
    {
        var created = await Contacts().CreateAsync(_userId, new SaveContactRequest { FullName = "Pic" });

        await Assert.ThrowsAsync<InvalidInputException>(() => Contacts().SetPhotoAsync(_userId, created.Id, Encoding.UTF8.GetBytes("<svg/>")));
        var withPhoto = await Contacts().SetPhotoAsync(_userId, created.Id, Jpeg);

        Assert.True(withPhoto!.HasPhoto);
        var photo = await Contacts().GetPhotoAsync(_userId, created.Id);
        Assert.Equal("image/jpeg", photo!.ContentType);
        Assert.Equal(Jpeg, photo.Data);
        Assert.Null(await Contacts().GetPhotoAsync(_otherUserId, created.Id));
        Assert.False((await Contacts().ClearPhotoAsync(_userId, created.Id))!.HasPhoto);
    }

    [Fact]
    public async Task Import_UpdatesByUid_AndSkipsCopiesWithoutOne()
    {
        var file = Vcf(
            "BEGIN:VCARD\r\nVERSION:3.0\r\nUID:u-1\r\nFN:One\r\nEND:VCARD\r\n" +
            "BEGIN:VCARD\r\nVERSION:3.0\r\nFN:No Uid\r\nTEL:123\r\nEND:VCARD\r\n" +
            "BEGIN:VCARD\r\nVERSION:3.0\r\nEND:VCARD\r\n");

        var first = await Contacts().ImportAsync(_userId, file);
        var again = await Contacts().ImportAsync(_userId, file);
        var changed = await Contacts().ImportAsync(_userId, Vcf("BEGIN:VCARD\r\nVERSION:3.0\r\nUID:u-1\r\nFN:One Changed\r\nEND:VCARD\r\n"));

        Assert.Equal(new ContactImportResult(2, 0, 1, 0), first); // the empty card is skipped
        Assert.Equal(new ContactImportResult(0, 0, 3, 0), again);
        Assert.Equal(new ContactImportResult(0, 1, 0, 0), changed);
        Assert.Equal(["No Uid", "One Changed"], (await Contacts().ListAsync(_userId, null)).Select(c => c.FullName));
        Assert.Equal(2, _db.Contacts.AsNoTracking().Select(c => c.Uid).Distinct().Count());
    }

    [Fact]
    public async Task Import_IntoANewAddressBook_AndExportGivesTheCardsBack()
    {
        var result = await Contacts().ImportAsync(_userId,
            Vcf("BEGIN:VCARD\r\nVERSION:4.0\r\nUID:urn:uuid:1\r\nFN:Four\r\nEND:VCARD\r\n"), newAddressBookName: "Imported");

        Assert.Equal(1, result.Imported);
        var book = (await Contacts().ListAddressBooksAsync(_userId)).Single(b => b.Name == "Imported");
        Assert.Equal(1, book.ContactCount);
        var exported = await Contacts().ExportAsync(_userId, book.Id);
        var card = Assert.Single(VCardReader.Parse(exported!));
        Assert.Equal(("4.0", "urn:uuid:1"), (card.Version, card.Uid));
        Assert.Null(await Contacts().ExportAsync(_otherUserId, book.Id));
    }

    [Fact]
    public async Task Import_DropsAPictureThatMakesTheCardTooLarge()
    {
        var bigPhoto = Convert.ToBase64String([.. Jpeg, .. new byte[700 * 1024]]);
        var file = Vcf($"BEGIN:VCARD\r\nVERSION:3.0\r\nUID:big\r\nFN:Big\r\nPHOTO;ENCODING=b;TYPE=JPEG:{bigPhoto}\r\nEND:VCARD\r\n");

        var result = await Contacts().ImportAsync(_userId, file);

        Assert.Equal(new ContactImportResult(1, 0, 0, 1), result);
        Assert.False(_db.Contacts.AsNoTracking().Single().HasPhoto);
    }

    [Fact]
    public async Task Import_IsHeldToTheQuota()
    {
        var file = Vcf(string.Concat(Enumerable.Range(0, 3).Select(i => $"BEGIN:VCARD\r\nVERSION:3.0\r\nUID:q{i}\r\nFN:Q{i}\r\nEND:VCARD\r\n")));

        await Assert.ThrowsAsync<QuotaExceededException>(() => Contacts(new QuotaOptions { Contacts = 2 }).ImportAsync(_userId, file));

        Assert.Empty(_db.Contacts.AsNoTracking());
    }

    [Fact]
    public async Task AFileWithoutCards_IsRefused() =>
        await Assert.ThrowsAsync<InvalidInputException>(() => Contacts().ImportAsync(_userId, Vcf("BEGIN:VCALENDAR\r\nEND:VCALENDAR\r\n")));

    [Fact]
    public async Task AnotherUsersAddressBook_CanNotBeUsed()
    {
        var theirs = await Contacts().CreateAddressBookAsync(_otherUserId, new SaveAddressBookRequest { Name = "Theirs" });

        await Assert.ThrowsAsync<InvalidInputException>(() =>
            Contacts().CreateAsync(_userId, new SaveContactRequest { FullName = "X", AddressBookId = theirs.Id }));
        await Assert.ThrowsAsync<InvalidInputException>(() =>
            Contacts().ImportAsync(_userId, Vcf("BEGIN:VCARD\r\nFN:X\r\nEND:VCARD\r\n"), theirs.Id));
        Assert.False(await Contacts().DeleteAddressBookAsync(_userId, theirs.Id));
    }

    [Fact]
    public async Task DeletingAnAddressBook_TakesItsContacts()
    {
        var book = await Contacts().CreateAddressBookAsync(_userId, new SaveAddressBookRequest { Name = "Old", Color = "#AABBCC" });
        await Contacts().CreateAsync(_userId, new SaveContactRequest { FullName = "Gone", AddressBookId = book.Id });

        Assert.Equal("#aabbcc", book.Color);
        Assert.True(await Contacts().DeleteAddressBookAsync(_userId, book.Id));
        Assert.Empty(_db.Contacts.AsNoTracking());
    }
}
