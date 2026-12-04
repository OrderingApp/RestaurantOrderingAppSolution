namespace Domain;

/// <summary>
/// Single source of "now" for the whole backend.
/// The restaurant works in Polish local time and the frontend sends local
/// date-times without an offset, so every server-generated timestamp and every
/// "today" boundary uses the same clock.
/// </summary>
public static class RestaurantTime
{
    private static readonly TimeZoneInfo Zone = ResolveZone();

    public static DateTime Now =>
        DateTime.SpecifyKind(TimeZoneInfo.ConvertTime(DateTime.UtcNow, Zone), DateTimeKind.Unspecified);

    public static DateTime Today => Now.Date;

    private static TimeZoneInfo ResolveZone()
    {
        // IANA id works on Linux and on Windows with ICU; fall back to the Windows id.
        foreach (var id in new[] { "Europe/Warsaw", "Central European Standard Time" })
        {
            try
            {
                return TimeZoneInfo.FindSystemTimeZoneById(id);
            }
            catch (TimeZoneNotFoundException) { }
        }

        return TimeZoneInfo.Local;
    }
}
