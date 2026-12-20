using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace S7CommPlus;

/// <summary>Where the library writes its diagnostics.</summary>
public static class S7CommPlusLogging
{
    private static ILoggerFactory _factory = NullLoggerFactory.Instance;

    /// <summary>
    /// The logger factory the library's loggers come from; <see cref="NullLoggerFactory"/> until set.
    /// Set it once, before connecting.
    /// </summary>
    public static ILoggerFactory LoggerFactory
    {
        get => _factory;
        set => _factory = value ?? NullLoggerFactory.Instance;
    }
}

/// <summary>A category logger that looks up the factory on each call, so a late <see cref="S7CommPlusLogging.LoggerFactory"/> applies.</summary>
internal sealed class Logger
{
    private readonly string _category;
    private ILoggerFactory? _factory;
    private ILogger? _logger;

    private Logger(string category) => _category = category;

    public static Logger GetLogger(Type type) => new(type.FullName ?? type.Name);

    private ILogger Current
    {
        get
        {
            ILoggerFactory factory = S7CommPlusLogging.LoggerFactory;
            if (_logger == null || !ReferenceEquals(factory, _factory))
            {
                _factory = factory;
                _logger = factory.CreateLogger(_category);
            }
            return _logger;
        }
    }

    public bool IsLoggable(LogLevel level) => Current.IsEnabled(level);

    public void Finer(string message) => Current.Log(LogLevel.Trace, "{Message}", message);

    public void Fine(string message) => Current.Log(LogLevel.Debug, "{Message}", message);

    public void Info(string message) => Current.Log(LogLevel.Information, "{Message}", message);

    public void Warning(string message) => Current.Log(LogLevel.Warning, "{Message}", message);

    public void Severe(string message) => Current.Log(LogLevel.Error, "{Message}", message);

    public void Finer(Func<string> message)
    {
        if (Current.IsEnabled(LogLevel.Trace))
        {
            Finer(message());
        }
    }

    public void Fine(Func<string> message)
    {
        if (Current.IsEnabled(LogLevel.Debug))
        {
            Fine(message());
        }
    }

    public void Warning(string message, Exception cause) => Current.Log(LogLevel.Warning, cause, "{Message}", message);
}
