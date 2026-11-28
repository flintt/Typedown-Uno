namespace Typedown.Uno.Services;

// The app's Log needs the app around it (version, data folder); what the files compiled here write goes to the console.
public static class Log
{
    public static void Write(string message) => System.Console.WriteLine($"  log: {message}");
    public static void Error(string what, System.Exception ex) => Write($"{what}: {ex.GetType().Name}: {ex.Message}");
}
