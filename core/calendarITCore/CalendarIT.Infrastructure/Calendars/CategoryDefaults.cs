using CalendarIT.Application;
using CalendarIT.Domain;
using CalendarIT.Infrastructure.Persistence;

namespace CalendarIT.Infrastructure.Calendars;

/// <summary>
/// The starter category set every new account gets at registration. Colors are exact
/// CSS3-named colors so they round-trip losslessly through the iCalendar COLOR property.
/// </summary>
public static class CategoryDefaults
{
    public static readonly IReadOnlyList<(string Key, string Color)> Defaults =
    [
        ("starter.work", "#6495ED"),      // cornflowerblue
        ("starter.personal", "#3CB371"),  // mediumseagreen
        ("starter.family", "#DAA520"),    // goldenrod
        ("starter.important", "#FF6347"), // tomato
    ];

    /// <summary>Stages the default categories for a user, named in the language that is set; the caller saves.</summary>
    public static void Seed(AppDbContext db, Guid userId, DateTime now)
    {
        foreach (var (key, color) in Defaults)
        {
            db.Categories.Add(new Category
            {
                Id = Guid.NewGuid(),
                OwnerUserId = userId,
                Name = Texts.Get(key),
                Color = color,
                CreatedAt = now,
                UpdatedAt = now,
            });
        }
    }
}
