using Microsoft.Extensions.Logging.Console;
using Planwise.Config;

namespace Planwise.Core;

/// <summary>
/// JSON-lines logging to stdout (architecture.md 9.5).
/// Never log request bodies, Markdown, cookies or tokens.
/// </summary>
public static class Logging
{
    public static void Configure(ILoggingBuilder logging, Settings settings)
    {
        logging.ClearProviders();
        logging.AddJsonConsole(options =>
        {
            options.IncludeScopes = false;
            options.TimestampFormat = "yyyy-MM-dd'T'HH:mm:ss.fff'Z' ";
            options.UseUtcTimestamp = true;
            options.JsonWriterOptions = new System.Text.Json.JsonWriterOptions { Indented = false };
        });
        var level = settings.LogLevel switch
        {
            "DEBUG" => LogLevel.Debug,
            "WARNING" => LogLevel.Warning,
            "ERROR" => LogLevel.Error,
            _ => LogLevel.Information,
        };
        logging.SetMinimumLevel(level);
        // Framework chatter stays at warning; our own loggers follow LOG_LEVEL.
        logging.AddFilter("Microsoft", LogLevel.Warning);
        logging.AddFilter("System", LogLevel.Warning);
        logging.AddFilter("Microsoft.Hosting.Lifetime", LogLevel.Information);
    }

    public static ILoggerFactory CreateFactory(Settings settings) =>
        LoggerFactory.Create(builder => Configure(builder, settings));
}
