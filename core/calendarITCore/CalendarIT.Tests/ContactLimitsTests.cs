using CalendarIT.Application.Contacts;
using CalendarIT.Infrastructure.Calendars;
using CalendarIT.Infrastructure.Contacts;
using Microsoft.EntityFrameworkCore;

namespace CalendarIT.Tests;

public sealed class ContactLimitsTests : UserFixture
{
    private static string Card(string uid, string name, string extra = "") =>
        $"BEGIN:VCARD\r\nVERSION:3.0\r\nUID:{uid}\r\nN:{name};;;;\r\nFN:{name}\r\n{extra}END:VCARD\r\n";

    private static string Photo(int kilobytes) =>
        "PHOTO;ENCODING=b;TYPE=JPEG:" + Convert.ToBase64String([0xFF, 0xD8, 0xFF, .. new byte[kilobytes * 1024]]) + "\r\n";

    [Fact]
    public async Task AGroup_IsKept_ButNobodysContact()
    {
        var contacts = new ContactService(Db(), Time);
        await contacts.CreateFromVCardAsync(Me, null, null, Card("p", "Person"));
        await contacts.CreateFromVCardAsync(Me, null, null, Card("g", "Family", "X-ADDRESSBOOKSERVER-KIND:group\r\nX-ADDRESSBOOKSERVER-MEMBER:urn:uuid:p\r\n"));

        Assert.Equal("Person", Assert.Single(await contacts.ListAsync(Me, null)).FullName);
        Assert.Equal(1, Assert.Single(await contacts.ListAddressBooksAsync(Me)).ContactCount);
        Assert.Contains("X-ADDRESSBOOKSERVER-MEMBER", await contacts.ExportAsync(Me, null));
        Assert.Equal(2, await Db().Contacts.CountAsync());
    }

    [Fact]
    public async Task Pictures_CountTowardsAStorageLimit()
    {
        Quota = new QuotaOptions { ContactMegabytes = 1 };
        ContactService Contacts() => new(Db(), Time, Quota);
        var big = await Contacts().CreateFromVCardAsync(Me, null, null, Card("a", "A", Photo(300)));
        await Contacts().CreateFromVCardAsync(Me, null, null, Card("b", "B", Photo(300)));
        await Assert.ThrowsAsync<QuotaExceededException>(() => Contacts().CreateFromVCardAsync(Me, null, null, Card("c", "C", Photo(300))));

        // Making room is always possible, and then there is some.
        await Contacts().ReplaceVCardAsync(Me, big.Id, null, Card("a", "A"));
        await Contacts().CreateFromVCardAsync(Me, null, null, Card("c", "C", Photo(300)));
        Assert.Equal(3, await Db().Contacts.CountAsync());
    }
}
