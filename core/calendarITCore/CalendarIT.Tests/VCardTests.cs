using System.Text;
using CalendarIT.Application.Contacts;
using CalendarIT.Infrastructure.Contacts;

namespace CalendarIT.Tests;

/// <summary>Reading and writing vCards: the formats exports really come in, and edits that keep
/// what the server doesn't model.</summary>
public sealed class VCardTests
{
    private const string AppleCard =
        "BEGIN:VCARD\r\n" +
        "VERSION:3.0\r\n" +
        "PRODID:-//Apple Inc.//iPhone OS 18.1//EN\r\n" +
        "N:Müller;Anna;Maria;Dr.;\r\n" +
        "FN:Dr. Anna Müller\r\n" +
        "ORG:Acme\\, Inc.;Research;Lab 3\r\n" +
        "TITLE:Chief\r\n" +
        "EMAIL;type=INTERNET;type=WORK;type=pref:anna@acme.example\r\n" +
        "EMAIL;type=INTERNET;type=HOME:anna@home.example\r\n" +
        "item1.TEL:+43 1 234\r\n" +
        "item1.X-ABLabel:Werkstatt\r\n" +
        "TEL;type=CELL;type=VOICE:+43 660 1\r\n" +
        "item2.ADR;type=HOME:;;Hauptstr. 1;Wien;;1010;Austria\r\n" +
        "item2.X-ABADR:at\r\n" +
        "BDAY;X-APPLE-OMIT-YEAR=1604:1604-03-15\r\n" +
        "NOTE:line one\\nline two\r\n" +
        "X-SOCIALPROFILE;type=mastodon:https://social.example/@anna\r\n" +
        "PHOTO;ENCODING=b;TYPE=JPEG:/9j/4AAQSkZJRgABAQ==\r\n" +
        "UID:apple-1\r\n" +
        "END:VCARD\r\n";

    [Fact]
    public void AnAppleCard_ReadsItsFields()
    {
        var card = Assert.Single(VCardReader.Parse(AppleCard));
        var fields = ContactCard.Read(card);

        Assert.Equal("Dr. Anna Müller", fields.FullName);
        Assert.Equal(("Anna", "Maria", "Müller", "Dr."), (fields.GivenName, fields.MiddleName, fields.FamilyName, fields.Prefix));
        Assert.Equal(("Acme, Inc.", "Research"), (fields.Organization, fields.Department));
        Assert.Equal("--03-15", fields.Birthday);
        Assert.Equal("line one\nline two", fields.Note);
        Assert.Equal(["anna@acme.example:work", "anna@home.example:home"], fields.Emails.Select(e => $"{e.Value}:{e.Label}"));
        Assert.Equal(["+43 1 234:Werkstatt", "+43 660 1:mobile"], fields.Phones.Select(e => $"{e.Value}:{e.Label}"));
        var address = Assert.Single(fields.Addresses);
        Assert.Equal(("home", "Hauptstr. 1", "Wien", "1010", "Austria"), (address.Label, address.Street, address.City, address.PostalCode, address.Country));
        Assert.Equal("image/jpeg", ContactCard.ReadPhoto(card)?.ContentType);
        Assert.Equal("apple-1", card.Uid);
    }

    [Fact]
    public void AVersion21Card_IsDecodedAndBecomes30()
    {
        // Outlook-style: bare types, quoted-printable with a soft break, Windows-1252 bytes.
        var text = "BEGIN:VCARD\r\nVERSION:2.1\r\n" +
                   "N;CHARSET=Windows-1252;ENCODING=QUOTED-PRINTABLE:J=FCrgen;Stefan\r\n" +
                   "FN;ENCODING=QUOTED-PRINTABLE;CHARSET=Windows-1252:Stefan J=FCr=\r\ngen\r\n" +
                   "TEL;HOME;VOICE:+49 30 1\r\n" +
                   "NOTE;ENCODING=QUOTED-PRINTABLE:a, b=0D=0Ac; d\r\n" +
                   "PHOTO;JPEG;ENCODING=BASE64:\r\n /9j/4AAQ\r\n SkZJRgABAQ==\r\n\r\n" +
                   "END:VCARD\r\n";

        var card = Assert.Single(VCardReader.Parse(text));
        var fields = ContactCard.Read(card);

        Assert.Equal("3.0", card.Version);
        Assert.Equal("Stefan Jürgen", fields.FullName);
        Assert.Equal("Jürgen", fields.FamilyName);
        Assert.Equal("a, b\nc; d", fields.Note);
        Assert.Equal("home", Assert.Single(fields.Phones).Label);
        Assert.NotNull(ContactCard.ReadPhoto(card));
        var written = VCardWriter.Write(card);
        Assert.DoesNotContain("QUOTED-PRINTABLE", written);
        Assert.DoesNotContain("CHARSET", written);
        Assert.Contains("NOTE:a\\, b\\nc\\; d", written);
    }

    [Fact]
    public void AVersion40Card_ReadsUriPhonesDateWithoutYearAndDataPhotos()
    {
        var text = "BEGIN:VCARD\nVERSION:4.0\nFN:Bo\nTEL;VALUE=uri;TYPE=\"voice,cell\":tel:+1-555-0100\n" +
                   "BDAY:--0412\nPHOTO:data:image/png;base64,iVBORw0KGgoAAAA=\nEND:VCARD\n";

        var card = Assert.Single(VCardReader.Parse(text));
        var fields = ContactCard.Read(card);

        var phone = Assert.Single(fields.Phones);
        Assert.Equal(("+1-555-0100", "mobile"), (phone.Value, phone.Label));
        Assert.Equal("--04-12", fields.Birthday);
        Assert.Equal("image/png", ContactCard.ReadPhoto(card)?.ContentType);
    }

    [Fact]
    public void Windows1252Files_AreDecoded()
    {
        var bytes = Encoding.GetEncoding(1252).GetBytes("BEGIN:VCARD\r\nVERSION:3.0\r\nFN:Zoë\r\nEND:VCARD\r\n");

        var card = Assert.Single(VCardReader.Parse(VCardReader.Decode(bytes)));

        Assert.Equal("Zoë", ContactCard.Read(card).FullName);
    }

    [Fact]
    public void LongLines_FoldAt75Octets_WithoutSplittingACharacter()
    {
        var card = new VCardDocument();
        card.Properties.Add(new VCardProperty("NOTE", VCardValue.Escape(string.Concat(Enumerable.Repeat("ü€😀a", 60)))));

        var written = VCardWriter.Write(card);

        Assert.All(written.Split("\r\n"), line => Assert.True(Encoding.UTF8.GetByteCount(line) <= 75));
        Assert.Equal(card.Properties[0].Value, Assert.Single(VCardReader.Parse(written)).First("NOTE")!.Value);
    }

    [Fact]
    public void ValuesCanNotAddLines()
    {
        var card = new VCardDocument();
        card.Properties.Add(new VCardProperty("X-EVIL", "a\r\nUID:taken\u001b[31m"));

        var parsed = Assert.Single(VCardReader.Parse(VCardWriter.Write(card)));

        Assert.Null(parsed.Uid);
        Assert.DoesNotContain('\u001b', VCardWriter.Write(parsed));
    }

    [Fact]
    public void NestedCards_AreDropped_AndTheOuterOneKept()
    {
        var text = "BEGIN:VCARD\r\nVERSION:2.1\r\nFN:Outer\r\nAGENT:\r\nBEGIN:VCARD\r\nFN:Inner\r\nEND:VCARD\r\nTEL:1\r\nEND:VCARD\r\n";

        var card = Assert.Single(VCardReader.Parse(text));

        Assert.Equal("Outer", ContactCard.Read(card).FullName);
        Assert.Equal("1", Assert.Single(ContactCard.Read(card).Phones).Value);
    }

    [Fact]
    public void AnEdit_ChangesOnlyWhatChanged()
    {
        var card = Assert.Single(VCardReader.Parse(AppleCard));
        var fields = ContactCard.Read(card);

        ContactCard.Apply(card, new ContactFields
        {
            FullName = fields.FullName, Prefix = fields.Prefix, GivenName = fields.GivenName, MiddleName = fields.MiddleName,
            FamilyName = fields.FamilyName, Organization = fields.Organization, Department = fields.Department,
            JobTitle = fields.JobTitle, Birthday = fields.Birthday, Note = fields.Note,
            Emails = fields.Emails, Urls = fields.Urls, Addresses = fields.Addresses,
            // The mobile number changes and a custom-labelled one is added; the Werkstatt one stays.
            Phones = [fields.Phones[0], new ContactValue { Value = "+43 660 2", Label = "mobile" }, new ContactValue { Value = "9", Label = "Boat" }],
        });
        var written = VCardWriter.Write(card);

        Assert.Contains("ORG:Acme\\, Inc.;Research;Lab 3", written); // the unit below the department survived
        Assert.Contains("EMAIL;TYPE=INTERNET,WORK,pref:anna@acme.example", written);
        Assert.Contains("item1.TEL:+43 1 234\r\nitem1.X-ABLabel:Werkstatt", written.Replace("X-ABLABEL", "X-ABLabel"));
        Assert.Contains("TEL;TYPE=CELL:+43 660 2", written);
        Assert.DoesNotContain("+43 660 1", written);
        Assert.Contains("item2.X-ABADR:at", written.Replace("X-ABADR", "X-ABADR"));
        Assert.Contains("X-SOCIALPROFILE;TYPE=mastodon:https://social.example/@anna", written);
        Assert.Contains("PHOTO;ENCODING=b;TYPE=JPEG:", written);
        Assert.Contains("BDAY;X-APPLE-OMIT-YEAR=1604:1604-03-15", written);
        var boat = ContactCard.Read(Assert.Single(VCardReader.Parse(written))).Phones.Single(p => p.Value == "9");
        Assert.Equal("Boat", boat.Label);
    }

    [Fact]
    public void BirthdaysAreWrittenForTheCardsVersion()
    {
        var v3 = new VCardDocument { Version = "3.0" };
        var v4 = new VCardDocument { Version = "4.0" };

        ContactCard.Apply(v3, new ContactFields { FullName = "A", Birthday = "--02-29" });
        ContactCard.Apply(v4, new ContactFields { FullName = "A", Birthday = "1990-02-03" });

        Assert.Equal("--02-29", ContactCard.Read(v3).Birthday);
        Assert.Contains("BDAY;X-APPLE-OMIT-YEAR=1604:1604-02-29", VCardWriter.Write(v3));
        Assert.Equal("1990-02-03", ContactCard.Read(v4).Birthday);
        Assert.Contains("BDAY:19900203", VCardWriter.Write(v4));
    }
}
