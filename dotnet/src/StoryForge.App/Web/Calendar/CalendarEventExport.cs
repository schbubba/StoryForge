using System.Text;
using Microsoft.AspNetCore.Http;
using StoryForge.Calendar;

namespace StoryForge.App.Web.Calendar;

/// <summary>
/// Authenticated single-event iCalendar export. Uses the shared deterministic
/// renderer, includes cancelled EXDATEs and modified RECURRENCE-ID overrides,
/// and never includes attendee addresses or feed tokens.
/// </summary>
internal static class CalendarEventExport
{
    public static IResult Build(
        HttpContext context,
        CalendarRecord calendar,
        CalendarEventRecord calendarEvent)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(calendar);
        ArgumentNullException.ThrowIfNull(calendarEvent);
        var components = new List<string>
        {
            ICalendarRenderer.RenderVEvent(calendar, calendarEvent),
        };
        foreach (var exception in calendarEvent.Exceptions.Where(item =>
                     item.Action == CalendarOccurrenceExceptionAction.Modified))
        {
            components.Add(ICalendarRenderer.RenderVEventOverride(
                calendar,
                calendarEvent,
                exception));
        }

        var ics = ICalendarRenderer.RenderVCalendar(components);
        context.Response.Headers.ContentDisposition =
            $"attachment; filename=\"storyforge-{calendarEvent.EventId}.ics\"";
        context.Response.Headers.CacheControl = "private, no-store";
        context.Response.Headers["X-Content-Type-Options"] = "nosniff";
        return Results.Text(ics, "text/calendar; charset=utf-8", Encoding.UTF8);
    }
}
