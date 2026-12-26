namespace StoryForge.Calendar;

public sealed class CalendarValidationException : Exception
{
    public string Code { get; }

    public CalendarValidationException(
        string message,
        string code = "calendar.validation-failed")
        : base(message)
    {
        Code = code;
    }
}
