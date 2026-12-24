namespace Backend.Helpers;

public static class DatabaseQuota
{
    // True when the database refused a call because the project is over its monthly limit
    public static bool IsExceeded(Exception exception)
    {
        for (var current = exception; current != null; current = current.InnerException)
        {
            var message = current.Message;
            if (message.Contains("exceeded", StringComparison.OrdinalIgnoreCase) &&
                message.Contains("quota", StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }
}
