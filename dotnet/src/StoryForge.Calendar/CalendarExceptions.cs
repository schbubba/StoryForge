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

public sealed class CalendarNotFoundException : Exception
{
    public string Code { get; }

    public CalendarNotFoundException(
        string message,
        string code = "calendar.not-found")
        : base(message)
    {
        Code = code;
    }
}

public sealed class CalendarConflictException : Exception
{
    public string Code { get; }

    public CalendarConflictException(
        string message,
        string code = "calendar.conflict")
        : base(message)
    {
        Code = code;
    }
}
