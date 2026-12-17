namespace Control.Data.Context;

public static class DatabaseConfiguration
{
    public static ControlDatabase Create(string? mysql)
    {
        if (string.IsNullOrWhiteSpace(mysql))
        {
            throw new InvalidOperationException("ConnectionStrings:MySql is required.");
        }

        return new ControlDatabase(mysql);
    }
}
